using System.Buffers.Binary;

namespace Cis.Text;

/// <summary>
/// A read-only range of font data with big-endian reads. Every read is bounds-checked with 64-bit arithmetic, so
/// offsets and lengths taken from the font itself can never reach outside the range: a bad one throws
/// <see cref="InvalidFontException"/>.
/// </summary>
internal readonly struct FontBytes(ReadOnlyMemory<byte> memory)
{
    private readonly ReadOnlyMemory<byte> _memory = memory;

    public int Length => _memory.Length;

    public bool IsEmpty => _memory.IsEmpty;

    public ReadOnlySpan<byte> Span => _memory.Span;

    /// <summary>Whether <paramref name="length"/> bytes at <paramref name="offset"/> lie inside the range.</summary>
    public bool Contains(long offset, long length) => offset >= 0 && length >= 0 && offset <= Length - length;

    public FontBytes Slice(long offset, long length)
    {
        Check(offset, length);
        return new FontBytes(_memory.Slice((int)offset, (int)length));
    }

    public FontBytes Slice(long offset)
    {
        Check(offset, 0);
        return new FontBytes(_memory[(int)offset..]);
    }

    public byte U8(long offset)
    {
        Check(offset, 1);
        return Span[(int)offset];
    }

    public sbyte I8(long offset) => (sbyte)U8(offset);

    public ushort U16(long offset)
    {
        Check(offset, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(Span[(int)offset..]);
    }

    public short I16(long offset) => (short)U16(offset);

    public uint U24(long offset)
    {
        Check(offset, 3);
        var s = Span[(int)offset..];
        return (uint)((s[0] << 16) | (s[1] << 8) | s[2]);
    }

    public uint U32(long offset)
    {
        Check(offset, 4);
        return BinaryPrimitives.ReadUInt32BigEndian(Span[(int)offset..]);
    }

    public int I32(long offset) => (int)U32(offset);

    /// <summary>A 16.16 fixed-point number.</summary>
    public float Fixed(long offset) => I32(offset) / 65536f;

    /// <summary>A 2.14 fixed-point number.</summary>
    public float F2Dot14(long offset) => I16(offset) / 16384f;

    /// <summary>
    /// Checks that a table of <paramref name="count"/> records of <paramref name="size"/> bytes fits at
    /// <paramref name="offset"/>, before anything is allocated for them.
    /// </summary>
    public void CheckArray(long offset, long count, long size, string what)
    {
        if (count < 0 || !Contains(offset, count * size)) InvalidFontException.Throw($"The {what} runs past the end of its data.");
    }

    private void Check(long offset, long length)
    {
        if (!Contains(offset, length)) InvalidFontException.Throw($"A read at offset {offset} of {length} bytes runs outside the {Length} bytes of its table.");
    }
}

/// <summary>Four-character table and feature tags.</summary>
internal static class Tags
{
    public static uint Make(string tag) => ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];

    public static string ToString(uint tag) =>
        new([(char)(tag >> 24), (char)((tag >> 16) & 0xFF), (char)((tag >> 8) & 0xFF), (char)(tag & 0xFF)]);
}
