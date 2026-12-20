using System.Text;

namespace Cis.Generators.OpenType;

/// <summary>
/// Big-endian bytes as font tables hold them, each value checked against the range of its field (as Python's
/// <c>struct.pack</c> refuses a value that doesn't fit), so a test font can't come out with a field wrapped around.
/// </summary>
internal sealed class ByteWriter
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public ByteWriter U8(int value) => Put(value, 0, byte.MaxValue, 1);

    public ByteWriter I8(int value) => Put(value, sbyte.MinValue, sbyte.MaxValue, 1);

    public ByteWriter U16(int value) => Put(value, 0, ushort.MaxValue, 2);

    public ByteWriter I16(int value) => Put(value, short.MinValue, short.MaxValue, 2);

    public ByteWriter U32(long value) => Put(value, 0, uint.MaxValue, 4);

    public ByteWriter I32(long value) => Put(value, int.MinValue, int.MaxValue, 4);

    public ByteWriter U64(ulong value)
    {
        for (var shift = 56; shift >= 0; shift -= 8) _bytes.Add((byte)(value >> shift));
        return this;
    }

    /// <summary>A 16.16 fixed-point number, as fontTools packs one (rounded to the nearest 1/65536).</summary>
    public ByteWriter Fixed(double value) => I32((long)Math.Floor(value * 65536 + 0.5));

    /// <summary>A four-character tag.</summary>
    public ByteWriter Tag(string tag)
    {
        if (tag.Length != 4) throw new GeneratorException($"tag '{tag}' is not four characters");
        _bytes.AddRange(Encoding.Latin1.GetBytes(tag));
        return this;
    }

    public ByteWriter Bytes(ReadOnlySpan<byte> bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public ByteWriter Zeros(int count)
    {
        for (var i = 0; i < count; i++) _bytes.Add(0);
        return this;
    }

    /// <summary>Writes a 16-bit value over two bytes already written, at <paramref name="at"/>.</summary>
    public void SetU16(int at, int value)
    {
        if (value is < 0 or > ushort.MaxValue) throw new GeneratorException($"{value} doesn't fit an unsigned 16-bit field");
        _bytes[at] = (byte)(value >> 8);
        _bytes[at + 1] = (byte)value;
    }

    /// <summary>Writes a 32-bit value over four bytes already written, at <paramref name="at"/>.</summary>
    public void SetU32(int at, long value)
    {
        if (value is < 0 or > uint.MaxValue) throw new GeneratorException($"{value} doesn't fit an unsigned 32-bit field");
        for (var i = 0; i < 4; i++) _bytes[at + i] = (byte)(value >> (24 - 8 * i));
    }

    public byte[] ToArray() => [.. _bytes];

    private ByteWriter Put(long value, long minimum, long maximum, int size)
    {
        if (value < minimum || value > maximum) throw new GeneratorException($"{value} doesn't fit a {size * 8}-bit field of {minimum} to {maximum}");
        for (var shift = (size - 1) * 8; shift >= 0; shift -= 8) _bytes.Add((byte)(value >> shift));
        return this;
    }
}
