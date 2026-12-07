using CsCheck;
using Docket.Core;
using FluentAssertions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using static Docket.Core.Protobuf;

namespace Docket.Tests;

/// <summary>The protobuf wire format and the rotary patch, over a small graph of the export's shape.</summary>
public sealed class RotaryPatchTests
{
    private static readonly Gen<Field> AField = Gen.OneOf(
        Gen.Select(Gen.Int[1, 1000], Gen.ULong).Select((n, v) => new Field(n, Wire.Varint, v, default)),
        Gen.Select(Gen.Int[1, 1000], Gen.ULong).Select((n, v) => new Field(n, Wire.Fixed64, v, default)),
        Gen.Select(Gen.Int[1, 1000], Gen.UInt).Select((n, v) => new Field(n, Wire.Fixed32, v, default)),
        Gen.Select(Gen.Int[1, 1000], Gen.Byte.Array[0, 300]).Select((n, b) => new Field(n, Wire.Bytes, 0, b)));

    [Fact]
    public void Fields_read_back_as_they_were_written() =>
        AField.List[0, 20].Sample(fields =>
        {
            var back = Read(Write(fields));
            return back.Count == fields.Count && back.Zip(fields).All(p =>
                p.First.Number == p.Second.Number && p.First.Wire == p.Second.Wire && p.First.Value == p.Second.Value
                && p.First.Bytes.Span.SequenceEqual(p.Second.Bytes.Span));
        });

    [Fact]
    public void A_packed_repeated_varint_reads_like_separate_fields()
    {
        byte[] packed = [0xAC, 0x02, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01];

        Varints([new Field(1, Wire.Bytes, 0, packed)], 1).Should().Equal(300, -1);
        Varints([Field.Of(1, 300L), Field.Of(1, -1L)], 1).Should().Equal(300, -1);
    }

    [Fact]
    public void Each_rotary_node_gets_its_head_count_and_explicit_positions()
    {
        var patched = RotaryPatch.Apply(Model(offset: 0))!;

        var nodes = Graph(patched).Where(f => f.Number == 1).Select(f => Read(f.Bytes)).ToList();
        var rotary = nodes.Where(n => n.Any(f => f.Number == 4 && f.Text == "RotaryEmbedding")).ToList();
        rotary.Select(n => n.Where(f => f.Number == 1).ElementAt(1).Text).Should().AllBe("docket/rotary/positions");
        rotary.Select(Heads).Should().Equal(2, 1);
        nodes[0].Single(f => f.Number == 4).Text.Should().Be("Shape");
    }

    [Fact]
    public void A_cache_cast_to_half_precision_is_read_through() =>
        RotaryPatch.Apply(Model(offset: 0, castCache: true)).Should().NotBeNull();

    [Fact]
    public void A_node_that_rotates_part_of_each_head_is_left_alone() =>
        RotaryPatch.Apply(Model(offset: 0, rotaryDim: 2)).Should().BeNull();

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void A_node_that_names_its_whole_head_as_rotated_is_patched(long rotaryDim) =>
        RotaryPatch.Apply(Model(offset: 0, rotaryDim: rotaryDim, rotaryDimSet: true)).Should().NotBeNull();

    [Fact]
    public void A_patched_model_is_left_alone() =>
        RotaryPatch.Apply(RotaryPatch.Apply(Model(offset: 0))!).Should().BeNull();

    [Fact]
    public void A_nonzero_position_offset_is_left_alone() =>
        RotaryPatch.Apply(Model(offset: 3)).Should().BeNull();

    [Fact]
    public void The_patched_graph_computes_what_the_export_does()
    {
        var model = Model(offset: 0);
        var patched = RotaryPatch.Apply(model)!;

        var x = new DenseTensor<float>([2, 5, 12]);
        for (var i = 0; i < x.Length; i++)
            x.SetValue(i, MathF.Sin(i * 0.37f));
        var ids = new DenseTensor<long>([2, 5]);

        var expected = Run(model, ids, x);
        var actual = Run(patched, ids, x);

        actual.Should().HaveCount(2);
        for (var o = 0; o < 2; o++)
            actual[o].Should().Equal(expected[o], (a, e) => MathF.Abs(a - e) < 1e-6f);
        // The rotation moved the second token's values, so the comparison is not of two copies of the input.
        expected[0].Skip(8).Take(8).Should().NotEqual(x.Skip(12).Take(8));
    }

    private static float[][] Run(byte[] model, DenseTensor<long> ids, DenseTensor<float> x)
    {
        using var session = new InferenceSession(model);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor("input_ids", ids), NamedOnnxValue.CreateFromTensor("x", x)]);
        return [.. results.Select(r => r.AsTensor<float>().ToArray())];
    }

    private static long Heads(List<Field> node) =>
        node.Where(f => f.Number == 5).Select(a => Read(a.Bytes)).Single(a => a.Any(f => f.Number == 1 && f.Text == "num_heads"))
            .Single(f => f.Number == 3).Int64;

    private static List<Field> Graph(byte[] model) => Read(Read(model).Single(f => f.Number == 7).Bytes);

    /// <summary>
    /// x [b, s, 12] split into q (two heads of 4) and k (one head of 4), each rotated against a cos and sin cache built
    /// for the sequence from two inverse frequencies, with a position offset, as the EmbeddingGemma 2 export does.
    /// </summary>
    private static byte[] Model(long offset, bool castCache = false, long rotaryDim = 0, bool rotaryDimSet = false)
    {
        List<Field> Node(string op, string[] inputs, string[] outputs, string domain = "", params List<Field>[] attributes) =>
        [
            .. inputs.Select(i => Field.Of(1, i)), .. outputs.Select(o => Field.Of(2, o)), Field.Of(3, outputs[0]), Field.Of(4, op),
            .. attributes.Select(a => Field.Of(5, a)), .. domain.Length > 0 ? [Field.Of(7, domain)] : Array.Empty<Field>(),
        ];
        List<Field> Int(string name, long value) => [Field.Of(1, name), Field.Of(3, value), Field.Of(20, 2)];
        List<Field>[] Rotary() => rotaryDim > 0 || rotaryDimSet ? [Int("interleaved", 0), Int("rotary_embedding_dim", rotaryDim)] : [Int("interleaved", 0)];
        List<Field> Tensor(string name, long[] dims, int type, byte[] raw) =>
            [.. dims.Select(d => Field.Of(1, d)), Field.Of(2, type), Field.Of(8, name), new Field(9, Wire.Bytes, 0, raw)];
        List<Field> Int64s(string name, long[] dims, params long[] values) =>
            Tensor(name, dims, 7, [.. values.SelectMany(BitConverter.GetBytes)]);
        List<Field> Value(string name, int type, params object[] dims) =>
        [
            Field.Of(1, name),
            Field.Of(2, [Field.Of(1, [Field.Of(1, type), Field.Of(2, dims.Select(d => Field.Of(1,
                d is string p ? [Field.Of(2, p)] : (List<Field>)[Field.Of(1, (long)(int)d)])))])]),
        ];

        List<Field>[] nodes =
        [
            Node("Shape", ["input_ids"], ["shape"]),
            Node("Gather", ["shape", "one"], ["length"]),
            Node("Cast", ["length"], ["length_f"], "", Int("to", 1)),
            Node("Range", ["zero_f", "length_f", "one_f"], ["positions"]),
            Node("Unsqueeze", ["positions", "axis1"], ["column"]),
            Node("Mul", ["column", "inv_freq"], ["angles"]),
            Node("Cos", ["angles"], [castCache ? "cos_f" : "cos"]),
            .. castCache ? [Node("Cast", ["cos_f"], ["cos"], "", Int("to", 1))] : Array.Empty<List<Field>>(),
            Node("Sin", ["angles"], ["sin"]),
            Node("Split", ["x", "sizes"], ["q", "k"], "", Int("axis", -1)),
            Node("RotaryEmbedding", ["q", "offset", "cos", "sin"], ["q_rot"], "com.microsoft", Rotary()),
            Node("RotaryEmbedding", ["k", "offset", "cos", "sin"], ["k_rot"], "com.microsoft", Rotary()),
        ];
        List<Field>[] initializers =
        [
            Int64s("one", [], 1), Int64s("axis1", [1], 1), Int64s("sizes", [2], 8, 4), Int64s("offset", [1], offset),
            Tensor("zero_f", [], 1, BitConverter.GetBytes(0f)), Tensor("one_f", [], 1, BitConverter.GetBytes(1f)),
            Tensor("inv_freq", [1, 2], 1, [.. BitConverter.GetBytes(1f), .. BitConverter.GetBytes(0.1f)]),
        ];
        List<Field> graph =
        [
            .. nodes.Select(n => Field.Of(1, n)), Field.Of(2, "rotary"), .. initializers.Select(i => Field.Of(5, i)),
            Field.Of(11, Value("input_ids", 7, "b", "s")), Field.Of(11, Value("x", 1, "b", "s", 12)),
            Field.Of(12, Value("q_rot", 1, "b", "s", 8)), Field.Of(12, Value("k_rot", 1, "b", "s", 4)),
        ];
        return Write(
        [
            Field.Of(1, 8L), Field.Of(7, graph),
            Field.Of(8, [Field.Of(2, 21L)]), Field.Of(8, [Field.Of(1, "com.microsoft"), Field.Of(2, 1L)]),
        ]);
    }
}
