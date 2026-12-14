using System.Buffers.Binary;

namespace Cis.Generators.OpenType;

/// <summary>
/// The tables of an sfnt font file (a TrueType or OpenType font, not a collection), in the order of its table
/// directory. The generators read fonts with this, not with Cis.Text, so that the data they write about a font is no
/// reading of Cis.Text's own.
/// </summary>
internal sealed class Sfnt
{
    private Sfnt(uint version, List<(string Tag, uint Checksum, byte[] Data)> tables)
    {
        Version = version;
        Tables = tables;
    }

    /// <summary>The sfnt version: 0x00010000 for TrueType outlines, 'OTTO' for CFF.</summary>
    public uint Version { get; }

    /// <summary>The tables, as the directory lists them, with the checksums it gives.</summary>
    public IReadOnlyList<(string Tag, uint Checksum, byte[] Data)> Tables { get; }

    public static Sfnt Read(string path) => Read(File.ReadAllBytes(path));

    public static Sfnt Read(byte[] file)
    {
        var version = BinaryPrimitives.ReadUInt32BigEndian(file);
        if (version == 0x74746366) throw new GeneratorException("a font collection, not a font");
        int count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        var tables = new List<(string, uint, byte[])>(count);
        for (var i = 0; i < count; i++)
        {
            var record = file.AsSpan(12 + 16 * i, 16);
            var tag = System.Text.Encoding.Latin1.GetString(record[..4]);
            var checksum = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables.Add((tag, checksum, file.AsSpan(offset, length).ToArray()));
        }
        return new Sfnt(version, tables);
    }

    /// <summary>The table with <paramref name="tag"/>, or null.</summary>
    public byte[]? Table(string tag) => Tables.FirstOrDefault(t => t.Tag == tag).Data;

    /// <summary>
    /// The file without the tables of <paramref name="drop"/>: every other table's bytes and directory entry unchanged
    /// (checksums too), in the same order, each table padded to four bytes. ShapingReferenceTests drops tables the same
    /// way in memory, so that both shape the same font.
    /// </summary>
    public static byte[] WithoutTables(byte[] file, IEnumerable<string> drop)
    {
        var font = Read(file);
        var kept = font.Tables.Where(t => !drop.Contains(t.Tag)).ToList();
        var n = kept.Count;
        var power = 1 << (31 - System.Numerics.BitOperations.LeadingZeroCount((uint)n));
        var output = new List<byte>();
        Append(output, font.Version);
        Append16(output, n);
        Append16(output, power * 16);
        Append16(output, System.Numerics.BitOperations.Log2((uint)power));
        Append16(output, n * 16 - power * 16);
        var offset = 12 + 16 * n;
        var body = new List<byte>();
        foreach (var (tag, checksum, data) in kept)
        {
            output.AddRange(System.Text.Encoding.Latin1.GetBytes(tag));
            Append(output, checksum);
            Append(output, (uint)(offset + body.Count));
            Append(output, (uint)data.Length);
            body.AddRange(data);
            body.AddRange(new byte[(4 - data.Length % 4) % 4]);
        }
        output.AddRange(body);
        return [.. output];
    }

    /// <summary>
    /// The glyph names of a post table of format 2: the standard Macintosh names by index, the font's own after them.
    /// </summary>
    public string[] GlyphNames()
    {
        var post = Table("post") ?? throw new GeneratorException("a font without a post table");
        var format = BinaryPrimitives.ReadUInt32BigEndian(post);
        if (format != 0x00020000) throw new GeneratorException($"a post table of format {format >> 16}.{(format & 0xFFFF) >> 12}; only 2.0 names glyphs");
        int count = BinaryPrimitives.ReadUInt16BigEndian(post.AsSpan(32));
        var indices = new int[count];
        for (var i = 0; i < count; i++) indices[i] = BinaryPrimitives.ReadUInt16BigEndian(post.AsSpan(34 + 2 * i));
        var own = new List<string>();
        for (var at = 34 + 2 * count; at < post.Length; at += 1 + post[at])
            own.Add(System.Text.Encoding.Latin1.GetString(post, at + 1, post[at]));
        return [.. indices.Select(i => i < 258 ? MacGlyphNames.Standard[i] : own[i - 258])];
    }

    /// <summary>
    /// The font's glyph names, by id, as fontTools names them: from a post table of format 2 its own
    /// (<see cref="GlyphNames"/>); with one of format 3, which names nothing, made up from the cmap
    /// (<c>_getGlyphNamesFromCmap</c> of <c>ttFont.py</c>). There glyph 0 is .notdef and every glyph a Unicode subtable
    /// maps a character to is named after the least such character: its AGLFN name (<see cref="AdobeGlyphNames"/>), else
    /// <c>uniXXXX</c>, else <c>uXXXXX</c>, with <c>.alt1</c>, <c>.alt2</c>, … on the names taken by glyphs before it; the
    /// rest are <c>glyph00042</c>.
    /// </summary>
    public string[] GlyphOrder()
    {
        var post = Table("post") ?? throw new GeneratorException("a font without a post table");
        var format = BinaryPrimitives.ReadUInt32BigEndian(post);
        if (format == 0x00020000) return GlyphNames();
        if (format != 0x00030000) throw new GeneratorException($"a post table of format {format >> 16}.{(format & 0xFFFF) >> 12}; glyph names are read from 2.0 and made up for 3.0");
        var maxp = Table("maxp") ?? throw new GeneratorException("a font without a maxp table");
        int count = BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4));
        var least = new Dictionary<int, int>();
        foreach (var (platform, encoding, offset) in CmapSubtables())
        {
            if (platform != 0 && !(platform == 3 && encoding is 0 or 1 or 10)) continue;
            foreach (var (character, glyph) in CmapSubtable(offset))
                least[glyph] = least.TryGetValue(glyph, out var other) ? Math.Min(other, character) : character;
        }
        var names = new string[count];
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var glyph = 0; glyph < count; glyph++)
        {
            if (!least.TryGetValue(glyph, out var character))
            {
                names[glyph] = glyph == 0 ? ".notdef" : $"glyph{glyph:D5}";
                continue;
            }
            var name = AdobeGlyphNames.Of(character) ?? (character <= 0xFFFF ? $"uni{character:X4}" : $"u{character:X}");
            var used = uses[name] = uses.GetValueOrDefault(name) + 1;
            names[glyph] = used > 1 ? $"{name}.alt{used - 1}" : name;
        }
        return names;
    }

    /// <summary>
    /// The characters the font maps to a glyph other than .notdef, in order, by the first of the Unicode subtables in
    /// fontTools' order of preference (its <c>getBestCmap</c>): (3, 10), (0, 6), (0, 4), (3, 1), (0, 3), (0, 2), (0, 1),
    /// (0, 0).
    /// </summary>
    public int[] BestCmap() => [.. BestCmapGlyphs().Keys];

    /// <summary>The characters of <see cref="BestCmap"/> and their glyphs, in order of the characters.</summary>
    public SortedDictionary<int, int> BestCmapGlyphs()
    {
        var subtables = CmapSubtables();
        foreach (var (platform, encoding) in new[] { (3, 10), (0, 6), (0, 4), (3, 1), (0, 3), (0, 2), (0, 1), (0, 0) })
        {
            var subtable = subtables.FindIndex(s => s.Platform == platform && s.Encoding == encoding);
            if (subtable >= 0) return Mapped(Table("cmap").AsSpan(subtables[subtable].Offset));
        }
        throw new GeneratorException("a font without a Unicode cmap subtable");
    }

    /// <summary>The cmap's subtables: platform, encoding and offset, in the order of its records.</summary>
    public List<(int Platform, int Encoding, int Offset)> CmapSubtables()
    {
        var cmap = Table("cmap") ?? throw new GeneratorException("a font without a cmap table");
        int count = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(2));
        var subtables = new List<(int Platform, int Encoding, int Offset)>();
        for (var i = 0; i < count; i++)
        {
            var record = cmap.AsSpan(4 + 8 * i);
            subtables.Add((BinaryPrimitives.ReadUInt16BigEndian(record), BinaryPrimitives.ReadUInt16BigEndian(record[2..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(record[4..])));
        }
        return subtables;
    }

    /// <summary>The characters a cmap subtable of format 4 or 12 maps to a glyph other than .notdef, and their glyphs.</summary>
    public SortedDictionary<int, int> CmapSubtable(int offset) => Mapped(Table("cmap").AsSpan(offset));

    private static SortedDictionary<int, int> Mapped(ReadOnlySpan<byte> subtable)
    {
        var mapped = new SortedDictionary<int, int>();
        int format = BinaryPrimitives.ReadUInt16BigEndian(subtable);
        switch (format)
        {
            case 4:
                {
                    var segments = BinaryPrimitives.ReadUInt16BigEndian(subtable[6..]) / 2;
                    var ends = subtable[14..];
                    var starts = ends[(2 * segments + 2)..];
                    var deltas = starts[(2 * segments)..];
                    var rangeOffsets = deltas[(2 * segments)..];
                    // As fontTools reads it, the last segment (the one that ends at U+FFFF) maps nothing.
                    for (var i = 0; i < segments - 1; i++)
                    {
                        int start = BinaryPrimitives.ReadUInt16BigEndian(starts[(2 * i)..]);
                        int end = BinaryPrimitives.ReadUInt16BigEndian(ends[(2 * i)..]);
                        int delta = BinaryPrimitives.ReadUInt16BigEndian(deltas[(2 * i)..]);
                        int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(rangeOffsets[(2 * i)..]);
                        for (var c = start; c <= end; c++)
                        {
                            int glyph;
                            if (rangeOffset == 0)
                            {
                                glyph = (c + delta) & 0xFFFF;
                            }
                            else
                            {
                                glyph = BinaryPrimitives.ReadUInt16BigEndian(rangeOffsets[(2 * i + rangeOffset + 2 * (c - start))..]);
                                if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                            }
                            if (glyph != 0) mapped[c] = glyph;
                        }
                    }
                    break;
                }
            case 12:
                {
                    var groups = (int)BinaryPrimitives.ReadUInt32BigEndian(subtable[12..]);
                    for (var i = 0; i < groups; i++)
                    {
                        var group = subtable[(16 + 12 * i)..];
                        var start = (int)BinaryPrimitives.ReadUInt32BigEndian(group);
                        var end = (int)BinaryPrimitives.ReadUInt32BigEndian(group[4..]);
                        var glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(group[8..]);
                        for (var c = start; c <= end; c++)
                        {
                            if (glyph + (c - start) != 0) mapped[c] = glyph + (c - start);
                        }
                    }
                    break;
                }
            default:
                throw new GeneratorException($"a best cmap subtable of format {format}; only formats 4 and 12 are read");
        }
        return mapped;
    }

    private static void Append(List<byte> output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        output.AddRange(bytes);
    }

    private static void Append16(List<byte> output, int value)
    {
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }
}
