using System.Buffers.Binary;
using static Docket.Core.Protobuf;

namespace Docket.Core;

/// <summary>
/// Rewrites an ONNX graph's <c>com.microsoft.RotaryEmbedding</c> nodes into the form TensorRT-RTX imports. An export
/// such as EmbeddingGemma 2's leaves out <c>num_heads</c> and passes a one-element position offset of zero, against a
/// cos and sin cache computed for the sequence itself; ONNX Runtime infers the rest, and TensorRT-RTX refuses the node
/// and runs the whole graph on the CPU. The patch adds each node's head count, taken from the Split that feeds it and
/// the width of its cache, and passes explicit positions <c>0..S-1</c> for each row, which address the same cache
/// rows. The vectors do not change. Pure.
/// </summary>
public static class RotaryPatch
{
    // ModelProto, GraphProto, NodeProto, AttributeProto, TensorProto, ValueInfoProto and OperatorSetIdProto field numbers.
    private const int ModelOpset = 8, ModelGraph = 7;
    private const int GraphNode = 1, GraphInitializer = 5, GraphInput = 11;
    private const int NodeInput = 1, NodeOutput = 2, NodeName = 3, NodeOpType = 4, NodeAttribute = 5, NodeDomain = 7;
    private const int AttrName = 1, AttrInt = 3, AttrType = 20, AttrTypeInt = 2;
    private const int TensorDims = 1, TensorDataType = 2, TensorInt64Data = 7, TensorName = 8, TensorRawData = 9, Int64Type = 7;
    private const int OpsetDomain = 1, OpsetVersion = 2;

    private const string Prefix = "docket/rotary/";

    private sealed record Node(List<Field> Fields)
    {
        public List<string> Inputs => [.. Fields.Where(f => f.Number == NodeInput).Select(f => f.Text)];

        public List<string> Outputs => [.. Fields.Where(f => f.Number == NodeOutput).Select(f => f.Text)];

        public string OpType => Text(NodeOpType);

        public string Domain => Text(NodeDomain);

        public bool HasAttribute(string name) => Attribute(name) is not null;

        /// <summary>The integer value of the named attribute, or null when the node does not carry it.</summary>
        public long? Int(string name) => Attribute(name)?.LastOrDefault(f => f.Number == AttrInt).Int64;

        private List<Field>? Attribute(string name) =>
            Fields.Where(f => f.Number == NodeAttribute).Select(a => Read(a.Bytes)).FirstOrDefault(a => a.Any(f => f.Number == AttrName && f.Text == name));

        private string Text(int number) => Fields.LastOrDefault(f => f.Number == number) is { Wire: Wire.Bytes } f ? f.Text : "";
    }

    private sealed record Tensor(List<long> Dims, long DataType, List<long>? Int64s);

    /// <summary>
    /// The patched model, or null when it has no rotary node to patch or one whose inputs are not of the shape the
    /// patch knows. A null leaves the model as it is: it still runs, on the providers that take it.
    /// </summary>
    public static byte[]? Apply(ReadOnlyMemory<byte> model)
    {
        var modelFields = Read(model);
        var opset = modelFields.Where(f => f.Number == ModelOpset).Select(f => Read(f.Bytes))
            .FirstOrDefault(o => !o.Any(f => f.Number == OpsetDomain && f.Text.Length > 0));
        // Unsqueeze takes its axes as an input from opset 13.
        if (opset is null || Varints(opset, OpsetVersion) is not [>= 13])
            return null;
        var graphIndex = modelFields.FindIndex(f => f.Number == ModelGraph);
        if (graphIndex < 0)
            return null;

        var graph = Read(modelFields[graphIndex].Bytes);
        var nodes = graph.Where(f => f.Number == GraphNode).Select(f => new Node(Read(f.Bytes))).ToList();
        var producers = new Dictionary<string, Node>();
        foreach (var node in nodes)
            foreach (var output in node.Outputs)
                producers[output] = node;
        var tensors = graph.Where(f => f.Number == GraphInitializer).Select(f => Read(f.Bytes))
            .GroupBy(t => t.LastOrDefault(f => f.Number == TensorName).Text ?? "").ToDictionary(g => g.Key, g => ReadTensor(g.Last()));
        var inputs = graph.Where(f => f.Number == GraphInput).Select(f => Read(f.Bytes).LastOrDefault(v => v.Number == 1).Text).ToHashSet();

        var rotary = nodes.Where(n => n.OpType == "RotaryEmbedding" && n.Domain == "com.microsoft" && !n.HasAttribute("num_heads")).ToList();
        if (rotary.Count == 0 || !inputs.Contains("input_ids"))
            return null;

        var heads = new Dictionary<Node, long>();
        foreach (var node in rotary)
        {
            if (HeadCount(node, producers, tensors) is not { } count)
                return null;
            heads[node] = count;
        }

        // The new nodes go first, so the node list stays in the topological order TensorRT's importer reads it in.
        var patched = new List<Field>();
        var next = 0;
        foreach (var field in graph)
        {
            if (field.Number != GraphNode)
            {
                patched.Add(field);
                continue;
            }

            if (next == 0)
                patched.AddRange(PositionNodes().Select(n => Field.Of(GraphNode, n)));
            var node = nodes[next++];
            patched.Add(heads.TryGetValue(node, out var count) ? Field.Of(GraphNode, Rewrite(node, count)) : field);
        }

        patched.Add(Field.Of(GraphInitializer, Int64Tensor(Prefix + "zero", [], [0])));
        patched.Add(Field.Of(GraphInitializer, Int64Tensor(Prefix + "one", [], [1])));
        patched.Add(Field.Of(GraphInitializer, Int64Tensor(Prefix + "axis0", [1], [0])));

        modelFields[graphIndex] = Field.Of(ModelGraph, patched);
        return Write(modelFields);
    }

    /// <summary>
    /// The node's head count: the width of the Split output it rotates over the head size, which is twice the width
    /// of the cos cache built from the inverse frequencies. Null when the node is not of that shape, or its position
    /// input is anything other than an offset of zero.
    /// </summary>
    /// <remarks>
    /// Twice the cache width is the head size ONNX Runtime itself takes for a node without <c>num_heads</c>, so the
    /// count states what the unpatched node already computes. A node that rotates only part of each head sets
    /// <c>rotary_embedding_dim</c> below the head size, where the cache no longer gives the head size, and is not
    /// patched. Zero, or the head size itself, rotates the whole head.
    /// </remarks>
    private static long? HeadCount(Node node, Dictionary<string, Node> producers, Dictionary<string, Tensor> tensors)
    {
        var inputs = node.Inputs;
        if (inputs.Count < 4 || !tensors.TryGetValue(inputs[1], out var offset) || offset.Int64s is not [0])
            return null;

        if (!producers.TryGetValue(inputs[0], out var split) || split.OpType != "Split" || split.Inputs.Count < 2
            || !tensors.TryGetValue(split.Inputs[1], out var sizes) || sizes.Int64s is null)
            return null;
        var part = split.Outputs.IndexOf(inputs[0]);
        if (part < 0 || part >= sizes.Int64s.Count)
            return null;

        // A half-precision export computes the cache in float and casts it.
        if (!producers.TryGetValue(inputs[2], out var cos)
            || (cos.OpType == "Cast" && !producers.TryGetValue(cos.Inputs[0], out cos)) || cos.OpType != "Cos"
            || !producers.TryGetValue(cos.Inputs[0], out var angles) || angles.OpType != "Mul")
            return null;
        var frequencies = angles.Inputs.Select(i => tensors.GetValueOrDefault(i)).FirstOrDefault(t => t is { Dims.Count: > 0 });
        if (frequencies is null || frequencies.Dims[^1] <= 0)
            return null;

        var head = 2 * frequencies.Dims[^1];
        if (node.Int("rotary_embedding_dim") is > 0 and var rotated && rotated != head)
            return null;
        var width = sizes.Int64s[part];
        return width > 0 && width % head == 0 ? width / head : null;
    }

    private static List<Field> Rewrite(Node node, long heads)
    {
        var fields = new List<Field>();
        var input = 0;
        foreach (var f in node.Fields)
            fields.Add(f.Number == NodeInput && input++ == 1 ? Field.Of(NodeInput, Prefix + "positions") : f);
        fields.Add(Field.Of(NodeAttribute, [Field.Of(AttrName, "num_heads"), Field.Of(AttrInt, heads), Field.Of(AttrType, AttrTypeInt)]));
        return fields;
    }

    /// <summary>positions[b, s] = s, shaped like <c>input_ids</c>.</summary>
    private static IEnumerable<List<Field>> PositionNodes()
    {
        static List<Field> Op(string op, string[] inputs, string output) =>
        [
            .. inputs.Select(i => Field.Of(NodeInput, i)),
            Field.Of(NodeOutput, Prefix + output),
            Field.Of(NodeName, Prefix + output),
            Field.Of(NodeOpType, op),
        ];

        yield return Op("Shape", ["input_ids"], "shape");
        yield return Op("Gather", [Prefix + "shape", Prefix + "one"], "length");
        yield return Op("Range", [Prefix + "zero", Prefix + "length", Prefix + "one"], "range");
        yield return Op("Unsqueeze", [Prefix + "range", Prefix + "axis0"], "row");
        yield return Op("Expand", [Prefix + "row", Prefix + "shape"], "positions");
    }

    private static List<Field> Int64Tensor(string name, long[] dims, long[] values) =>
    [
        .. dims.Select(d => Field.Of(TensorDims, d)),
        Field.Of(TensorDataType, Int64Type),
        .. values.Select(v => Field.Of(TensorInt64Data, v)),
        Field.Of(TensorName, name),
    ];

    private static Tensor ReadTensor(List<Field> fields)
    {
        var dims = Varints(fields, TensorDims);
        var type = fields.LastOrDefault(f => f.Number == TensorDataType).Int64;
        if (type != Int64Type)
            return new(dims, type, null);
        var raw = fields.LastOrDefault(f => f.Number == TensorRawData);
        if (raw.Bytes.Length == 0)
            return new(dims, type, Varints(fields, TensorInt64Data));
        if (raw.Bytes.Length % 8 != 0)
            return new(dims, type, null);
        var values = new List<long>();
        for (var at = 0; at < raw.Bytes.Length; at += 8)
            values.Add(BinaryPrimitives.ReadInt64LittleEndian(raw.Bytes.Span[at..]));
        return new(dims, type, values);
    }
}
