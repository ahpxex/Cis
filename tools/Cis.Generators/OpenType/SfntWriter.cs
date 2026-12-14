using System.Buffers.Binary;
using System.Text;

namespace Cis.Generators.OpenType;

/// <summary>
/// Writes an sfnt font file from its tables, byte for byte as fontTools 4.63 saves one: the tables laid out in the order
/// the OpenType specification recommends for TrueType fonts (then the rest by tag), each padded with zeros to four
/// bytes, the directory sorted by tag, and head's checkSumAdjustment set over the whole file.
/// </summary>
/// <remarks>
/// The test fonts were first written by fontTools, so writing them in its layout keeps the files unchanged when the
/// tables are; its order is <c>sortedTagList</c> of <c>ttFont.py</c>, its directory and checksums
/// <c>SFNTWriter</c> of <c>sfnt.py</c>.
/// </remarks>
internal static class SfntWriter
{
    public const uint TrueType = 0x00010000;
    public const uint Cff = 0x4F54544F;

    private static readonly string[] s_trueTypeOrder =
        ["head", "hhea", "maxp", "OS/2", "hmtx", "LTSH", "VDMX", "hdmx", "cmap", "fpgm", "prep", "cvt ", "loca", "glyf", "kern", "name", "post", "gasp", "PCLT"];

    private static readonly string[] s_cffOrder = ["head", "hhea", "maxp", "OS/2", "name", "cmap", "post", "CFF "];

    /// <summary>The font file of <paramref name="tables"/> (each tag once), with the sfnt <paramref name="version"/>.</summary>
    public static byte[] Write(IEnumerable<(string Tag, byte[] Data)> tables, uint version = TrueType)
    {
        var byTag = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (tag, data) in tables)
        {
            if (tag.Length != 4) throw new GeneratorException($"table tag '{tag}' is not four characters");
            if (!byTag.TryAdd(tag, data)) throw new GeneratorException($"two '{tag}' tables");
        }
        var order = Order(byTag.Keys);
        var count = order.Count;
        var file = new List<byte>();
        file.AddRange(new byte[12 + 16 * count]);
        var entries = new Dictionary<string, (uint Checksum, int Offset, int Length)>(StringComparer.Ordinal);
        foreach (var tag in order)
        {
            var data = byTag[tag];
            var checksum = tag == "head" ? HeadChecksum(data) : Checksum(data);
            entries[tag] = (checksum, file.Count, data.Length);
            file.AddRange(data);
            file.AddRange(new byte[(4 - data.Length % 4) % 4]);
        }

        var bytes = file.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes, version);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)count);
        var exponent = count == 0 ? 0 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)count);
        var searchRange = (1 << exponent) * 16;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), (ushort)exponent);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), (ushort)Math.Max(0, count * 16 - searchRange));
        var at = 12;
        foreach (var tag in byTag.Keys.Order(StringComparer.Ordinal))
        {
            var (checksum, offset, length) = entries[tag];
            Encoding.Latin1.GetBytes(tag, bytes.AsSpan(at));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 4), checksum);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 12), (uint)length);
            at += 16;
        }

        if (entries.TryGetValue("head", out var head))
        {
            if (head.Length < 12) throw new GeneratorException("a head table too short for its checkSumAdjustment");
            var sum = Checksum(bytes.AsSpan(0, 12 + 16 * count));
            foreach (var entry in entries.Values) sum += entry.Checksum;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(head.Offset + 8), 0xB1B0AFBA - sum);
        }
        return bytes;
    }

    /// <summary>The tags in fontTools' order: the recommended ones first, then the others by tag (DSIG last).</summary>
    private static List<string> Order(IEnumerable<string> tags)
    {
        var rest = tags.Order(StringComparer.Ordinal).ToList();
        if (rest.Remove("DSIG")) rest.Add("DSIG");
        var order = new List<string>();
        foreach (var tag in rest.Contains("CFF ") ? s_cffOrder : s_trueTypeOrder)
        {
            if (rest.Remove(tag)) order.Add(tag);
        }
        order.AddRange(rest);
        return order;
    }

    /// <summary>The sum of the data as big-endian 32-bit numbers, the last padded with zeros.</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        var sum = 0u;
        var i = 0;
        for (; i + 4 <= data.Length; i += 4) sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        if (i < data.Length)
        {
            Span<byte> last = stackalloc byte[4];
            data[i..].CopyTo(last);
            sum += BinaryPrimitives.ReadUInt32BigEndian(last);
        }
        return sum;
    }

    /// <summary>head's checksum, which leaves out its checkSumAdjustment.</summary>
    private static uint HeadChecksum(byte[] head)
    {
        var copy = (byte[])head.Clone();
        if (copy.Length >= 12) copy.AsSpan(8, 4).Clear();
        return Checksum(copy);
    }
}
