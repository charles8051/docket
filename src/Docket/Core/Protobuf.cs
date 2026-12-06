using System.Text;

namespace Docket.Core;

/// <summary>
/// The protobuf wire format, one message level at a time: a message is a list of fields, and a field that holds a
/// nested message keeps its bytes until it is parsed in turn. Unknown fields round-trip untouched. Pure.
/// </summary>
public static class Protobuf
{
    public enum Wire
    {
        Varint = 0,
        Fixed64 = 1,
        Bytes = 2,
        Fixed32 = 5,
    }

    /// <summary>One field: a varint or fixed value in <see cref="Value"/>, or length-delimited <see cref="Bytes"/>.</summary>
    public readonly record struct Field(int Number, Wire Wire, ulong Value, ReadOnlyMemory<byte> Bytes)
    {
        public static Field Of(int number, string text) => new(number, Wire.Bytes, 0, Encoding.UTF8.GetBytes(text));

        public static Field Of(int number, long value) => new(number, Wire.Varint, unchecked((ulong)value), default);

        public static Field Of(int number, IEnumerable<Field> message) => new(number, Wire.Bytes, 0, Write(message));

        public string Text => Encoding.UTF8.GetString(Bytes.Span);

        public long Int64 => unchecked((long)Value);
    }

    public static List<Field> Read(ReadOnlyMemory<byte> message)
    {
        var fields = new List<Field>();
        var at = 0;
        while (at < message.Length)
        {
            var key = Varint(message.Span, ref at);
            var number = checked((int)(key >> 3));
            var wire = (Wire)(key & 7);
            switch (wire)
            {
                case Wire.Varint:
                    fields.Add(new(number, wire, Varint(message.Span, ref at), default));
                    break;
                case Wire.Fixed64:
                    fields.Add(new(number, wire, BitConverter.ToUInt64(Take(message.Span, ref at, 8)), default));
                    break;
                case Wire.Fixed32:
                    fields.Add(new(number, wire, BitConverter.ToUInt32(Take(message.Span, ref at, 4)), default));
                    break;
                case Wire.Bytes:
                    var length = checked((int)Varint(message.Span, ref at));
                    _ = Take(message.Span, ref at, length);
                    fields.Add(new(number, wire, 0, message.Slice(at - length, length)));
                    break;
                default:
                    throw new InvalidDataException($"protobuf: wire type {(int)wire} at byte {at} is not supported");
            }
        }

        return fields;
    }

    public static byte[] Write(IEnumerable<Field> fields)
    {
        var output = new MemoryStream();
        foreach (var f in fields)
        {
            WriteVarint(output, ((ulong)f.Number << 3) | (ulong)f.Wire);
            switch (f.Wire)
            {
                case Wire.Varint:
                    WriteVarint(output, f.Value);
                    break;
                case Wire.Fixed64:
                    output.Write(BitConverter.GetBytes(f.Value));
                    break;
                case Wire.Fixed32:
                    output.Write(BitConverter.GetBytes((uint)f.Value));
                    break;
                default:
                    WriteVarint(output, (ulong)f.Bytes.Length);
                    output.Write(f.Bytes.Span);
                    break;
            }
        }

        return output.ToArray();
    }

    /// <summary>A repeated varint field's values, whether written packed or one field each.</summary>
    public static List<long> Varints(IEnumerable<Field> fields, int number)
    {
        var values = new List<long>();
        foreach (var f in fields.Where(f => f.Number == number))
        {
            if (f.Wire == Wire.Varint)
            {
                values.Add(f.Int64);
                continue;
            }

            var at = 0;
            while (at < f.Bytes.Length)
                values.Add(unchecked((long)Varint(f.Bytes.Span, ref at)));
        }

        return values;
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (at >= data.Length)
                throw new InvalidDataException("protobuf: a varint runs past the end of the message");
            var b = data[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80)
                return value;
        }

        throw new InvalidDataException("protobuf: a varint is longer than ten bytes");
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int at, int length)
    {
        if (length < 0 || at + length > data.Length)
            throw new InvalidDataException("protobuf: a field runs past the end of the message");
        at += length;
        return data.Slice(at - length, length);
    }

    private static void WriteVarint(Stream output, ulong value)
    {
        while (value >= 0x80)
        {
            output.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }

        output.WriteByte((byte)value);
    }
}
