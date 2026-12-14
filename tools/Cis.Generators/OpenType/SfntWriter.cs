using System.Buffers.Binary;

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
        var byTag = ByTag(tables);
        var file = new List<byte>();
        WriteFont(file, byTag, version, Order(byTag.Keys), cache: null);
        return [.. file];
    }

    /// <summary>
    /// A font collection of <paramref name="fonts"/>, as fontTools' <c>TTCollection.save(shareTables=True)</c> writes
    /// it: the TTC header, then each font's directory and tables in turn. Unlike a single font, which fontTools lays out
    /// again in the recommended order after writing, a collection keeps the order the tables were written in: each table
    /// after the ones it depends on (<c>_writeTable</c>), so glyf comes first. A table with the same tag and bytes as
    /// one written for an earlier font is not written again; its directory entry points to that one.
    /// </summary>
    public static byte[] WriteCollection(IReadOnlyList<(IEnumerable<(string Tag, byte[] Data)> Tables, uint Version)> fonts)
    {
        var file = new List<byte>();
        Append(file, U32(0x74746366), U32(0x00010000), U32((uint)fonts.Count));
        var offsetsAt = file.Count;
        file.AddRange(new byte[4 * fonts.Count]);
        var cache = new List<(string Tag, byte[] Data, Entry Entry)>();
        for (var i = 0; i < fonts.Count; i++)
        {
            Patch(file, offsetsAt + 4 * i, (uint)file.Count);
            var byTag = ByTag(fonts[i].Tables);
            WriteFont(file, byTag, fonts[i].Version, DependencyOrder(Order(byTag.Keys)), cache);
        }
        return [.. file];
    }

    private readonly record struct Entry(uint Checksum, int Offset, int Length);

    private static Dictionary<string, byte[]> ByTag(IEnumerable<(string Tag, byte[] Data)> tables)
    {
        var byTag = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (tag, data) in tables)
        {
            if (tag.Length != 4) throw new GeneratorException($"table tag '{tag}' is not four characters");
            if (!byTag.TryAdd(tag, data)) throw new GeneratorException($"two '{tag}' tables");
        }
        return byTag;
    }

    /// <summary>
    /// Writes a font's directory at the end of <paramref name="file"/> and its tables after it in
    /// <paramref name="order"/>, each padded with zeros to four bytes; then head's checkSumAdjustment over the
    /// directory and the tables' checksums (<c>SFNTWriter</c>).
    /// </summary>
    private static void WriteFont(List<byte> file, Dictionary<string, byte[]> byTag, uint version, IReadOnlyList<string> order,
        List<(string Tag, byte[] Data, Entry Entry)>? cache)
    {
        var count = byTag.Count;
        var directoryAt = file.Count;
        file.AddRange(new byte[12 + 16 * count]);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var tag in order)
        {
            var data = byTag[tag];
            var shared = cache?.FirstOrDefault(c => c.Tag == tag && c.Data.AsSpan().SequenceEqual(data));
            if (shared is { Data: not null } found)
            {
                entries[tag] = found.Entry;
                continue;
            }
            var entry = new Entry(tag == "head" ? HeadChecksum(data) : Checksum(data), file.Count, data.Length);
            entries[tag] = entry;
            cache?.Add((tag, data, entry));
            file.AddRange(data);
            file.AddRange(new byte[(4 - data.Length % 4) % 4]);
        }

        var exponent = count == 0 ? 0 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)count);
        var searchRange = (1 << exponent) * 16;
        var directory = new ByteWriter().U32(version).U16(count).U16(searchRange).U16(exponent).U16(Math.Max(0, count * 16 - searchRange));
        foreach (var tag in byTag.Keys.Order(StringComparer.Ordinal))
        {
            var entry = entries[tag];
            directory.Tag(tag).U32(entry.Checksum).U32(entry.Offset).U32(entry.Length);
        }
        var bytes = directory.ToArray();
        for (var i = 0; i < bytes.Length; i++) file[directoryAt + i] = bytes[i];

        if (entries.TryGetValue("head", out var head))
        {
            if (head.Length < 12) throw new GeneratorException("a head table too short for its checkSumAdjustment");
            var sum = Checksum(bytes);
            foreach (var entry in entries.Values) sum += entry.Checksum;
            Patch(file, head.Offset + 8, 0xB1B0AFBA - sum);
        }
    }

    /// <summary>
    /// The order fontTools writes tables in: through <paramref name="tags"/>, each after the tables its class depends on
    /// (<c>dependencies</c> in <c>ttLib/tables</c>) that the font has.
    /// </summary>
    private static List<string> DependencyOrder(IReadOnlyList<string> tags)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        void Visit(string tag)
        {
            if (done.Contains(tag)) return;
            foreach (var master in s_dependencies.GetValueOrDefault(tag, []))
            {
                if (done.Contains(master)) continue;
                if (tags.Contains(master)) Visit(master);
                else done.Add(master);
            }
            done.Add(tag);
            order.Add(tag);
        }
        foreach (var tag in tags) Visit(tag);
        return order;
    }

    private static readonly Dictionary<string, string[]> s_dependencies = new(StringComparer.Ordinal)
    {
        ["avar"] = ["fvar"],
        ["cvar"] = ["cvt ", "fvar"],
        ["gvar"] = ["fvar", "glyf"],
        ["head"] = ["maxp", "loca", "CFF ", "CFF2"],
        ["maxp"] = ["glyf"],
        ["hhea"] = ["hmtx", "glyf", "CFF ", "CFF2"],
        ["loca"] = ["glyf"],
        ["vhea"] = ["vmtx", "glyf", "CFF ", "CFF2"],
        ["name"] = ["ltag"],
        ["CBLC"] = ["CBDT"],
        ["EBLC"] = ["EBDT"],
        ["Gloc"] = ["Glat"],
        ["OS/2"] = ["head"],
        ["TSI0"] = ["TSI1"],
        ["TSI2"] = ["TSI3"],
    };

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static void Append(List<byte> file, params byte[][] parts)
    {
        foreach (var part in parts) file.AddRange(part);
    }

    private static void Patch(List<byte> file, int at, uint value)
    {
        var bytes = U32(value);
        for (var i = 0; i < 4; i++) file[at + i] = bytes[i];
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
