using System.Text;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.OpenType;

/// <summary>
/// Builds a TrueType font from glyphs, a character map, metrics and names, table for table as fontTools 4.63's
/// <c>FontBuilder</c> builds one and <c>TTFont.save</c> compiles it, with the values each table recalculates on saving
/// (bounds, maxima, averages, first and last characters, the hmtx run length, the loca format). Tables made elsewhere
/// (layout, Apple tables) are added as bytes.
/// </summary>
/// <remarks>
/// The test fonts were first built with fontTools, so building them the same way keeps their files unchanged; each
/// default and recalculation here is fontTools' (<c>fontBuilder.py</c> and the table modules of <c>ttLib/tables</c>).
/// Only what the test fonts use is here: simple glyphs, format 4 and 12 character maps, Windows and Macintosh English
/// names, post format 2 and OS/2 version 3.
/// </remarks>
internal sealed class FontBuilder
{
    private readonly Dictionary<string, int> _ids;
    private readonly Dictionary<string, byte[]> _tables = new(StringComparer.Ordinal);
    private readonly List<NameRecord> _names = [];

    public FontBuilder(IReadOnlyList<string> glyphOrder)
    {
        GlyphOrder = glyphOrder;
        _ids = glyphOrder.Select((name, id) => (name, id)).ToDictionary(p => p.name, p => p.id, StringComparer.Ordinal);
        if (_ids.Count != glyphOrder.Count) throw new GeneratorException("a glyph name twice in the glyph order");
    }

    public IReadOnlyList<string> GlyphOrder { get; }

    public int UnitsPerEm { get; init; } = 1000;

    /// <summary>head's created and modified time, in seconds since 1904 (fixed, so files don't change between builds).</summary>
    public required ulong Timestamp { get; init; }

    /// <summary>Character to glyph name.</summary>
    public required IReadOnlyDictionary<int, string> CharacterMap { get; init; }

    /// <summary>Each glyph's outline.</summary>
    public required IReadOnlyDictionary<string, TrueTypeGlyph> Glyphs { get; init; }

    /// <summary>Each glyph's advance and left side bearing.</summary>
    public required IReadOnlyDictionary<string, (int Advance, int LeftSideBearing)> Metrics { get; init; }

    public int Ascender { get; init; }
    public int Descender { get; init; }
    public int TypoAscender { get; init; }
    public int TypoDescender { get; init; }
    public int WinAscent { get; init; }
    public int WinDescent { get; init; }

    /// <summary>OS/2's usMaxContext, which fontTools' feature compiler sets from the layout it compiled.</summary>
    public int MaxContext { get; set; }

    /// <summary>The glyph id of a name in the glyph order.</summary>
    public int Gid(string name) => _ids.TryGetValue(name, out var id) ? id : throw new GeneratorException($"no glyph '{name}'");

    /// <summary>
    /// Adds an English name on Windows and, when <paramref name="mac"/>, on the Mac, as fontTools'
    /// <c>addMultilingualName</c> does; with no <paramref name="nameId"/>, the first unused one from 256 up.
    /// </summary>
    public int AddName(string text, int? nameId = null, bool mac = true)
    {
        var id = nameId ?? Math.Max(256, _names.Count == 0 ? 0 : _names.Max(n => n.NameId) + 1);
        _names.Add(new(3, 1, 0x409, id, Encoding.BigEndianUnicode.GetBytes(text)));
        if (mac)
        {
            if (text.Any(c => c > 0x7F)) throw new GeneratorException($"a Macintosh name beyond ASCII: {text}");
            _names.Add(new(1, 0, 0, id, Encoding.ASCII.GetBytes(text)));
        }
        return id;
    }

    /// <summary>Adds a table compiled elsewhere, or replaces one.</summary>
    public void SetTable(string tag, byte[] data) => _tables[tag] = data;

    public void RemoveTable(string tag) => _tables.Remove(tag);

    public bool HasTable(string tag) => _tables.ContainsKey(tag);

    public byte[]? Table(string tag) => _tables.GetValueOrDefault(tag);

    /// <summary>
    /// Compiles a feature file into the font, as fontTools' <c>addOpenTypeFeaturesFromString</c> does: each of
    /// <paramref name="tables"/> (of GSUB, GPOS and GDEF) is the one compiled, or is removed when the file makes nothing
    /// for it; usMaxContext is then that of the font's GSUB and GPOS, when it has either. Returns the tables compiled.
    /// </summary>
    public Dictionary<string, LayoutTable?> AddFeatures(string featureFile, IReadOnlyCollection<string> tables, bool writeGpos7 = false)
    {
        var glyphs = new GlyphMap(GlyphOrder);
        var compiled = FeatureCompiler.Compile(featureFile, glyphs, tables, writeGpos7);
        foreach (var (tag, table) in compiled)
        {
            if (table is not null) _tables[tag] = table.Compile(glyphs);
            else _tables.Remove(tag);
        }
        if (HasTable("GSUB") || HasTable("GPOS")) MaxContext = Layout.MaxContext.Of(Table("GSUB"), Table("GPOS"));
        return compiled;
    }

    /// <summary>The font file.</summary>
    public byte[] Build()
    {
        var tables = new Dictionary<string, byte[]>(_tables, StringComparer.Ordinal);
        var (glyf, loca, longOffsets) = CompileGlyphs();
        tables["glyf"] = glyf;
        tables["loca"] = loca;
        var (hmtx, hmetrics) = CompileHorizontalMetrics();
        tables["hmtx"] = hmtx;
        tables["head"] = CompileHead(longOffsets);
        tables["hhea"] = CompileHorizontalHeader(hmetrics);
        tables["maxp"] = CompileMaximumProfile();
        tables["OS/2"] = CompileOs2();
        tables["cmap"] = CompileCharacterMap();
        tables["name"] = CompileNames();
        tables["post"] = CompilePost();
        return SfntWriter.Write(tables.Select(t => (t.Key, t.Value)));
    }

    private TrueTypeGlyph GlyphOf(string name) =>
        Glyphs.TryGetValue(name, out var glyph) ? glyph : throw new GeneratorException($"no outline for glyph '{name}'");

    private (int Advance, int LeftSideBearing) MetricsOf(string name) =>
        Metrics.TryGetValue(name, out var metrics) ? metrics : throw new GeneratorException($"no metrics for glyph '{name}'");

    /// <summary>glyf and loca: each glyph's data, odd lengths padded to even when short offsets then fit.</summary>
    private (byte[] Glyf, byte[] Loca, bool LongOffsets) CompileGlyphs()
    {
        var data = GlyphOrder.Select(name => GlyphOf(name).Compile()).ToList();
        var total = data.Sum(d => d.Length);
        var odd = data.Count(d => d.Length % 2 == 1);
        if (total < 0x20000 && odd > 0 && total + odd < 0x20000)
            data = [.. data.Select(d => d.Length % 2 == 1 ? [.. d, 0] : d)];
        var locations = new List<int> { 0 };
        foreach (var d in data) locations.Add(locations[^1] + d.Length);
        var glyf = data.SelectMany(d => d).ToArray();
        // A glyf table of empty glyphs only gets one zero byte, as fontTools gives it.
        if (glyf.Length == 0) glyf = [0];
        var loca = new ByteWriter();
        var longOffsets = !(locations[^1] < 0x20000 && locations.All(l => l % 2 == 0));
        foreach (var location in locations)
        {
            if (longOffsets) loca.U32(location);
            else loca.U16(location / 2);
        }
        return (glyf, loca.ToArray(), longOffsets);
    }

    /// <summary>hmtx: the advances up to the last change of advance, then left side bearings alone.</summary>
    private (byte[] Data, int LongMetrics) CompileHorizontalMetrics()
    {
        var metrics = GlyphOrder.Select(MetricsOf).ToList();
        var last = metrics[^1].Advance;
        var count = metrics.Count;
        while (metrics[count - 2].Advance == last)
        {
            count--;
            if (count <= 1)
            {
                count = 1;
                break;
            }
        }
        var data = new ByteWriter();
        for (var i = 0; i < metrics.Count; i++)
        {
            if (i < count) data.U16(metrics[i].Advance);
            data.I16(metrics[i].LeftSideBearing);
        }
        return (data.ToArray(), count);
    }

    private IEnumerable<(string Name, TrueTypeGlyph Glyph)> Outlined() =>
        GlyphOrder.Select(name => (name, GlyphOf(name))).Where(g => !g.Item2.IsEmpty);

    private byte[] CompileHead(bool longOffsets)
    {
        var outlined = Outlined().ToList();
        var bounds = outlined.Select(g => g.Glyph.Bounds).ToList();
        var (xMin, yMin, xMax, yMax) = bounds.Count == 0
            ? (0, 0, 0, 0)
            : (bounds.Min(b => b.XMin), bounds.Min(b => b.YMin), bounds.Max(b => b.XMax), bounds.Max(b => b.YMax));
        // Bit 1, left side bearing at x = 0, is set when every outlined glyph's bearing is its xMin.
        var flags = outlined.All(g => MetricsOf(g.Name).LeftSideBearing == g.Glyph.Bounds.XMin) ? 0x0003 : 0x0001;
        return new ByteWriter()
            .Fixed(1.0).Fixed(1.0).U32(0).U32(0x5F0F3CF5).U16(flags).U16(UnitsPerEm)
            .U64(Timestamp).U64(Timestamp)
            .I16(xMin).I16(yMin).I16(xMax).I16(yMax)
            .U16(0).U16(3).I16(2).I16(longOffsets ? 1 : 0).I16(0)
            .ToArray();
    }

    private byte[] CompileHorizontalHeader(int longMetrics)
    {
        var advanceMax = GlyphOrder.Max(name => MetricsOf(name).Advance);
        int minLeft = 0, minRight = 0, maxExtent = 0;
        var outlined = Outlined().ToList();
        if (outlined.Count > 0)
        {
            minLeft = int.MaxValue;
            minRight = int.MaxValue;
            maxExtent = int.MinValue;
            foreach (var (name, glyph) in outlined)
            {
                var (advance, left) = MetricsOf(name);
                var width = glyph.Bounds.XMax - glyph.Bounds.XMin;
                minLeft = Math.Min(minLeft, left);
                minRight = Math.Min(minRight, advance - left - width);
                maxExtent = Math.Max(maxExtent, left + width);
            }
        }
        return new ByteWriter()
            .U32(0x00010000).I16(Ascender).I16(Descender).I16(0)
            .U16(advanceMax).I16(minLeft).I16(minRight).I16(maxExtent)
            .I16(1).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0)
            .U16(longMetrics)
            .ToArray();
    }

    private byte[] CompileMaximumProfile()
    {
        var outlined = Outlined().Select(g => g.Glyph).ToList();
        return new ByteWriter()
            .I32(0x00010000).U16(GlyphOrder.Count)
            .U16(outlined.Count == 0 ? 0 : outlined.Max(g => g.PointCount))
            .U16(outlined.Count == 0 ? 0 : outlined.Max(g => g.Contours.Count))
            .U16(0).U16(0).U16(2).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0)
            .ToArray();
    }

    private byte[] CompileOs2()
    {
        var widths = GlyphOrder.Select(name => MetricsOf(name).Advance).Where(w => w > 0).ToList();
        var average = widths.Count == 0 ? 0 : (int)Math.Floor((double)widths.Sum() / widths.Count + 0.5);
        var ranges = new long[4];
        foreach (var bit in UnicodeRanges.Of(CharacterMap.Keys)) ranges[bit / 32] |= 1L << (bit % 32);
        var first = CharacterMap.Count == 0 ? 0 : Math.Min(0xFFFF, CharacterMap.Keys.Min());
        var last = CharacterMap.Count == 0 ? 0 : Math.Min(0xFFFF, CharacterMap.Keys.Max());
        var os2 = new ByteWriter()
            .U16(3).I16(average).U16(400).U16(5).U16(0x0004)
            .Zeros(2 * 11) // subscript, superscript and strikeout sizes and positions; sFamilyClass
            .Zeros(10) // panose
            .U32(ranges[0]).U32(ranges[1]).U32(ranges[2]).U32(ranges[3])
            .Tag("????").U16(0).U16(first).U16(last)
            .I16(TypoAscender).I16(TypoDescender).I16(0).U16(WinAscent).U16(WinDescent)
            .U32(0).U32(0).I16(0).I16(0).U16(0).U16(32).U16(MaxContext);
        return os2.ToArray();
    }

    /// <summary>
    /// cmap: format 4 for the Basic Multilingual Plane under (0, 3) and (3, 1), which share their data, and format 12
    /// under (3, 10) when there are characters beyond it.
    /// </summary>
    private byte[] CompileCharacterMap()
    {
        var map = CharacterMap.ToDictionary(p => p.Key, p => Gid(p.Value));
        var bmp = map.Where(p => p.Key <= 0xFFFF).ToDictionary(p => p.Key, p => p.Value);
        var subtables = new List<(int Platform, int Encoding, byte[] Data)>
        {
            (0, 3, CmapFormat4(bmp)),
            (3, 1, CmapFormat4(bmp)),
        };
        if (map.Count > 0 && map.Keys.Max() > 0xFFFF) subtables.Add((3, 10, CmapFormat12(map)));
        return CmapTable(subtables);
    }

    /// <summary>
    /// The cmap of <paramref name="subtables"/>, in their order, as fontTools lays it out: the subtables after the
    /// records, in order, a subtable with the same bytes as one before it written once and shared.
    /// </summary>
    public static byte[] CmapTable(IReadOnlyList<(int Platform, int Encoding, byte[] Data)> subtables)
    {
        var head = new ByteWriter().U16(0).U16(subtables.Count);
        var body = new ByteWriter();
        var placed = new List<(byte[] Data, int Offset)>();
        foreach (var (platform, encoding, data) in subtables)
        {
            var offset = placed.FirstOrDefault(p => p.Data.AsSpan().SequenceEqual(data)).Offset;
            if (offset == 0)
            {
                offset = 4 + 8 * subtables.Count + body.Length;
                body.Bytes(data);
                placed.Add((data, offset));
            }
            head.U16(platform).U16(encoding).I32(offset);
        }
        return [.. head.ToArray(), .. body.ToArray()];
    }

    /// <summary>A format 4 subtable, its segments split where glyph ids run on as fontTools' <c>splitRange</c> splits them.</summary>
    public static byte[] CmapFormat4(IReadOnlyDictionary<int, int> map)
    {
        List<int> starts, ends;
        if (map.Count == 0)
        {
            starts = [0xFFFF];
            ends = [0xFFFF];
        }
        else
        {
            var codes = map.Keys.Order().ToList();
            var lastCode = codes[0];
            starts = [lastCode];
            ends = [];
            foreach (var code in codes.Skip(1))
            {
                if (code == lastCode + 1)
                {
                    lastCode = code;
                    continue;
                }
                var (s, e) = SplitRange(starts[^1], lastCode, map);
                starts.AddRange(s);
                ends.AddRange(e);
                starts.Add(code);
                lastCode = code;
            }
            var (rs, re) = SplitRange(starts[^1], lastCode, map);
            starts.AddRange(rs);
            ends.AddRange(re);
            starts.Add(0xFFFF);
            ends.Add(0xFFFF);
        }

        var deltas = new List<int>();
        var rangeOffsets = new List<int>();
        var glyphIds = new List<int>();
        for (var i = 0; i < ends.Count - 1; i++)
        {
            var ids = Enumerable.Range(starts[i], ends[i] - starts[i] + 1).Select(c => map[c]).ToList();
            if (ids.Select((id, k) => id - k).All(d => d == ids[0]))
            {
                deltas.Add(((ids[0] - starts[i]) % 0x10000 + 0x10000) % 0x10000);
                rangeOffsets.Add(0);
            }
            else
            {
                deltas.Add(0);
                rangeOffsets.Add(2 * (ends.Count + glyphIds.Count - i));
                glyphIds.AddRange(ids);
            }
        }
        deltas.Add(1);
        rangeOffsets.Add(0);

        var segments = ends.Count;
        var exponent = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)segments);
        var searchRange = (1 << exponent) * 2;
        var body = new ByteWriter();
        foreach (var e in ends) body.U16(e);
        body.U16(0);
        foreach (var s in starts) body.U16(s);
        foreach (var d in deltas) body.U16(d);
        foreach (var r in rangeOffsets) body.U16(r);
        foreach (var g in glyphIds) body.U16(g);
        var data = body.ToArray();
        return [.. new ByteWriter().U16(4).U16(14 + data.Length).U16(0).U16(segments * 2).U16(searchRange)
            .U16(exponent).U16(Math.Max(0, segments * 2 - searchRange)).ToArray(), .. data];
    }

    /// <summary>
    /// Splits a run of consecutive characters into segments where their glyph ids run on long enough to pay for a
    /// segment (more than 4 glyphs at an end of the run, 8 inside it): the start codes after the first, and the end codes.
    /// </summary>
    private static (List<int> Starts, List<int> Ends) SplitRange(int startCode, int endCode, IReadOnlyDictionary<int, int> map)
    {
        if (startCode == endCode) return ([], [endCode]);
        var lastId = map[startCode];
        var lastCode = startCode;
        bool? inOrder = null;
        var orderedBegin = 0;
        var subRanges = new List<(int Begin, int End)>();
        for (var code = startCode + 1; code <= endCode; code++)
        {
            var id = map[code];
            if (id - 1 == lastId)
            {
                if (inOrder != true)
                {
                    inOrder = true;
                    orderedBegin = lastCode;
                }
            }
            else if (inOrder == true)
            {
                inOrder = false;
                subRanges.Add((orderedBegin, lastCode));
            }
            lastId = id;
            lastCode = code;
        }
        if (inOrder == true) subRanges.Add((orderedBegin, lastCode));

        var kept = new List<(int Begin, int End)>();
        foreach (var (b, e) in subRanges)
        {
            if (b == startCode && e == endCode) break;
            var threshold = b == startCode || e == endCode ? 4 : 8;
            if (e - b + 1 > threshold) kept.Add((b, e));
        }
        if (kept.Count == 0) return ([], [endCode]);
        if (kept[0].Begin != startCode) kept.Insert(0, (startCode, kept[0].Begin - 1));
        if (kept[^1].End != endCode) kept.Add((kept[^1].End + 1, endCode));
        for (var i = 1; i < kept.Count; i++)
        {
            if (kept[i - 1].End + 1 != kept[i].Begin)
            {
                kept.Insert(i, (kept[i - 1].End + 1, kept[i].Begin - 1));
                i++;
            }
        }
        return ([.. kept.Skip(1).Select(r => r.Begin)], [.. kept.Select(r => r.End)]);
    }

    /// <summary>A format 12 subtable: groups of consecutive characters with consecutive glyph ids.</summary>
    public static byte[] CmapFormat12(IReadOnlyDictionary<int, int> map)
    {
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach (var code in map.Keys.Order())
        {
            if (groups.Count > 0 && groups[^1].End + 1 == code && groups[^1].Glyph + (code - groups[^1].Start) == map[code])
                groups[^1] = (groups[^1].Start, code, groups[^1].Glyph);
            else
                groups.Add((code, code, map[code]));
        }
        var data = new ByteWriter().U16(12).U16(0).U32(16 + 12 * groups.Count).U32(0).U32(groups.Count);
        foreach (var (start, end, glyph) in groups) data.U32(start).U32(end).U32(glyph);
        return data.ToArray();
    }

    /// <summary>name, format 0: the records sorted by platform, encoding, language and id, equal strings stored once.</summary>
    private byte[] CompileNames()
    {
        var records = _names.OrderBy(n => n.Platform).ThenBy(n => n.Encoding).ThenBy(n => n.Language).ThenBy(n => n.NameId).ToList();
        var head = new ByteWriter().U16(0).U16(records.Count).U16(6 + 12 * records.Count);
        var strings = new ByteWriter();
        var placed = new List<(byte[] Data, int Offset)>();
        foreach (var record in records)
        {
            var index = placed.FindIndex(p => p.Data.AsSpan().SequenceEqual(record.Text));
            int offset;
            if (index >= 0)
            {
                offset = placed[index].Offset;
            }
            else
            {
                offset = strings.Length;
                strings.Bytes(record.Text);
                placed.Add((record.Text, offset));
            }
            head.U16(record.Platform).U16(record.Encoding).U16(record.Language).U16(record.NameId).U16(record.Text.Length).U16(offset);
        }
        return [.. head.ToArray(), .. strings.ToArray()];
    }

    /// <summary>post, format 2: each glyph's index in the standard Macintosh names, or among the font's own after them.</summary>
    private byte[] CompilePost()
    {
        var post = new ByteWriter().Fixed(2.0).Fixed(0).I16(0).I16(0).U32(0).U32(0).U32(0).U32(0).U32(0);
        post.U16(GlyphOrder.Count);
        var extra = new List<string>();
        foreach (var name in GlyphOrder)
        {
            var standard = Array.IndexOf(MacGlyphNames.Standard, name);
            if (standard >= 0)
            {
                post.U16(standard);
                continue;
            }
            var index = extra.IndexOf(name);
            if (index < 0)
            {
                index = extra.Count;
                extra.Add(name);
            }
            post.U16(258 + index);
        }
        foreach (var name in extra)
        {
            var bytes = Encoding.Latin1.GetBytes(name);
            post.U8(bytes.Length).Bytes(bytes);
        }
        return post.ToArray();
    }

    private sealed record NameRecord(int Platform, int Encoding, int Language, int NameId, byte[] Text);
}
