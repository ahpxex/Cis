using System.Text;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.OpenType;

/// <summary>Which post table a font gets: format 2 with the glyph names, format 3 without them, or none.</summary>
internal enum PostFormat
{
    Names,
    NoNames,
    None,
}

/// <summary>
/// Builds a TrueType or CFF font from glyphs (or a <see cref="CffTable"/>), a character map, metrics and names, table
/// for table as fontTools 4.63's <c>FontBuilder</c> builds one and <c>TTFont.save</c> compiles it, with the values each
/// table recalculates on saving (bounds, maxima, averages, first and last characters, the hmtx run length, the loca
/// format). Tables made elsewhere (layout, variations, Apple tables) are added as bytes.
/// </summary>
/// <remarks>
/// The test fonts were first built with fontTools, so building them the same way keeps their files unchanged; each
/// default and recalculation here is fontTools' (<c>fontBuilder.py</c> and the table modules of <c>ttLib/tables</c>).
/// Only what the test fonts use is here: simple and composite glyphs, or CFF and CFF2 outlines (whose bounds set head,
/// hhea and the CFF top DICT's FontBBox, with maxp at version 0.5), format 4 and 12 character maps (others are
/// compiled elsewhere and set as the cmap), names on the Windows, Macintosh and Unicode platforms, post formats 2 and
/// 3, and OS/2 versions 0 to 4.
/// </remarks>
internal sealed class FontBuilder
{
    private static readonly Encoding s_macRoman = CodePagesEncodingProvider.Instance.GetEncoding(10000)
        ?? throw new GeneratorException("no Mac OS Roman encoding");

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

    /// <summary>
    /// head's created and modified time, in seconds since 1904 (fixed, so files don't change between builds): fontBuilder
    /// stamps both when it makes the head and doesn't stamp them again on saving, so a head made again with
    /// <c>setupHead</c> has 0 for both.
    /// </summary>
    public required ulong Timestamp { get; init; }

    public int MacStyle { get; init; }

    /// <summary>Character to glyph name.</summary>
    public required IReadOnlyDictionary<int, string> CharacterMap { get; init; }

    /// <summary>Each glyph's TrueType outline, for a font with glyf.</summary>
    public IReadOnlyDictionary<string, TrueTypeGlyph> Glyphs { get; init; } = new Dictionary<string, TrueTypeGlyph>();

    /// <summary>
    /// The CFF or CFF2 table of a font with PostScript outlines, in place of glyf: the font is then an OpenType font
    /// with maxp version 0.5, head's bounds from the charstrings' (and its flags as fontBuilder sets them), and hhea's
    /// extents from each charstring's bounds rounded out.
    /// </summary>
    public CffTable? Cff { get; init; }

    /// <summary>Each glyph's advance and left side bearing.</summary>
    public required IReadOnlyDictionary<string, (int Advance, int LeftSideBearing)> Metrics { get; init; }

    public int Ascender { get; init; }
    public int Descender { get; init; }
    public int TypoAscender { get; init; }
    public int TypoDescender { get; init; }
    public int WinAscent { get; init; }
    public int WinDescent { get; init; }

    public int Os2Version { get; set; } = 3;
    public int WeightClass { get; init; } = 400;
    public int WidthClass { get; init; } = 5;

    /// <summary>OS/2's fsSelection.</summary>
    public int Selection { get; set; }

    /// <summary>OS/2's usMaxContext, which fontTools' feature compiler sets from the layout it compiled.</summary>
    public int MaxContext { get; set; }

    public PostFormat Post { get; init; } = PostFormat.Names;

    public double ItalicAngle { get; init; }

    /// <summary>
    /// Whether bounds are measured as the font is saved (fontTools' <c>recalcBBoxes</c>). Without, composites keep
    /// bounds of zero (glyphs that refer to themselves can't be measured), and head's bounds, hhea's extents and maxp's
    /// maxima keep fontBuilder's defaults.
    /// </summary>
    public bool RecalculateBounds { get; init; } = true;

    /// <summary>
    /// The characters the Unicode subtables of a cmap set with <see cref="SetTable"/> map, from which OS/2's first and
    /// last characters are taken again as the font is saved; null or empty keeps those of <see cref="CharacterMap"/>,
    /// as fontTools keeps them when the cmap it saves has none (or is bytes it doesn't read).
    /// </summary>
    public IReadOnlyCollection<int>? CmapCharacters { get; set; }

    /// <summary>The glyph id of a name in the glyph order.</summary>
    public int Gid(string name) => _ids.TryGetValue(name, out var id) ? id : throw new GeneratorException($"no glyph '{name}'");

    /// <summary>
    /// Adds an English name on Windows and, when <paramref name="mac"/>, on the Mac, as fontTools'
    /// <c>addMultilingualName</c> does. With no <paramref name="nameId"/>, the id of the lowest name that already has
    /// the same records, else the first unused one from 256 up.
    /// </summary>
    public int AddName(string text, int? nameId = null, bool mac = true)
    {
        if (nameId is null)
        {
            var wanted = mac ? 2 : 1;
            var existing = _names.Where(n => n.Text == text && ((n.Platform, n.Encoding, n.Language) == (3, 1, 0x409) || (mac && (n.Platform, n.Encoding, n.Language) == (1, 0, 0))))
                .GroupBy(n => n.NameId)
                .Where(g => g.Select(n => n.Platform).Distinct().Count() == wanted)
                .Select(g => (int?)g.Key)
                .Min();
            if (existing is { } id) return id;
        }
        var assigned = nameId ?? Math.Max(256, _names.Count == 0 ? 0 : _names.Max(n => n.NameId) + 1);
        AddRecord(3, 1, 0x409, assigned, text);
        if (mac) AddRecord(1, 0, 0, assigned, text);
        return assigned;
    }

    /// <summary>
    /// Adds one name record, as fontTools' <c>setName</c> does: UTF-16 on the Windows and Unicode platforms, Mac OS
    /// Roman on the Macintosh's.
    /// </summary>
    public void AddRecord(int platform, int encoding, int language, int nameId, string text)
    {
        if (platform == 1 && encoding != 0) throw new GeneratorException("only Macintosh names in Roman are written");
        if (platform == 1 && s_macRoman.GetString(s_macRoman.GetBytes(text)) != text) throw new GeneratorException($"a Macintosh name beyond Mac OS Roman: {text}");
        _names.RemoveAll(n => (n.Platform, n.Encoding, n.Language, n.NameId) == (platform, encoding, language, nameId));
        _names.Add(new(platform, encoding, language, nameId, text));
    }

    /// <summary>Removes every name, for a name table made again.</summary>
    public void ClearNames() => _names.Clear();

    /// <summary>The first English name with <paramref name="nameId"/>, as fontTools' <c>getDebugName</c> picks it.</summary>
    public string? DebugName(int nameId) =>
        _names.Where(n => n.NameId == nameId).OrderBy(n => (n.Platform, n.Encoding, n.Language) == (3, 1, 0x409) ? 0 : 1).Select(n => n.Text).FirstOrDefault();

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

    /// <summary>The bounds of a glyph as the font saves them.</summary>
    public (int XMin, int YMin, int XMax, int YMax) Bounds(string name) =>
        !RecalculateBounds && GlyphSet[name].IsComposite ? (0, 0, 0, 0) : GlyphSet.Bounds(name);

    private GlyphSet GlyphSet => field ??= new GlyphSet(Glyphs);

    /// <summary>The font's tables, compiled.</summary>
    public Dictionary<string, byte[]> Tables()
    {
        var tables = new Dictionary<string, byte[]>(_tables, StringComparer.Ordinal);
        var longOffsets = false;
        if (Cff is { } cff)
        {
            tables[cff.Tag] = cff.Compile(RecalculateBounds);
        }
        else
        {
            (var glyf, var loca, longOffsets) = CompileGlyphs();
            tables["glyf"] = glyf;
            tables["loca"] = loca;
        }
        var (hmtx, hmetrics) = CompileHorizontalMetrics();
        tables["hmtx"] = hmtx;
        tables["head"] = CompileHead(longOffsets);
        tables["hhea"] = CompileHorizontalHeader(hmetrics);
        tables["maxp"] = CompileMaximumProfile();
        tables["OS/2"] = CompileOs2();
        if (!_tables.ContainsKey("cmap")) tables["cmap"] = CompileCharacterMap();
        tables["name"] = CompileNames();
        if (Post != PostFormat.None) tables["post"] = CompilePost();
        return tables;
    }

    /// <summary>The font file.</summary>
    public byte[] Build() => SfntWriter.Write(Tables().Select(t => (t.Key, t.Value)), Cff is null ? SfntWriter.TrueType : SfntWriter.Cff);

    private (int Advance, int LeftSideBearing) MetricsOf(string name) =>
        Metrics.TryGetValue(name, out var metrics) ? metrics : throw new GeneratorException($"no metrics for glyph '{name}'");

    /// <summary>glyf and loca: each glyph's data, odd lengths padded to even when short offsets then fit.</summary>
    private (byte[] Glyf, byte[] Loca, bool LongOffsets) CompileGlyphs()
    {
        var data = GlyphOrder.Select(name => GlyphSet[name].Compile(Bounds(name), Gid)).ToList();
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
        while (count > 1 && metrics[count - 2].Advance == last)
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

    /// <summary>The glyphs with data in glyf (simple glyphs with contours, and composites), in order.</summary>
    private List<string> Outlined() => [.. GlyphOrder.Where(name => !GlyphSet[name].IsEmpty)];

    private byte[] CompileHead(bool longOffsets)
    {
        int xMin = 0, yMin = 0, xMax = 0, yMax = 0, flags = 0x0003;
        if (RecalculateBounds && Cff is not null)
        {
            var bounds = CffBounds();
            if (bounds.Count > 0)
            {
                (xMin, yMin) = ((int)Math.Floor(bounds.Min(b => b.Bounds.XMin)), (int)Math.Floor(bounds.Min(b => b.Bounds.YMin)));
                (xMax, yMax) = ((int)Math.Ceiling(bounds.Max(b => b.Bounds.XMax)), (int)Math.Ceiling(bounds.Max(b => b.Bounds.YMax)));
            }
        }
        else if (RecalculateBounds)
        {
            var outlined = Outlined();
            var bounds = outlined.Select(Bounds).ToList();
            if (bounds.Count > 0)
                (xMin, yMin, xMax, yMax) = (bounds.Min(b => b.XMin), bounds.Min(b => b.YMin), bounds.Max(b => b.XMax), bounds.Max(b => b.YMax));
            // Bit 1, left side bearing at x = 0, is set when every outlined glyph's bearing is its xMin.
            if (!outlined.All(name => MetricsOf(name).LeftSideBearing == Bounds(name).XMin)) flags = 0x0001;
        }
        return new ByteWriter()
            .Fixed(1.0).Fixed(1.0).U32(0).U32(0x5F0F3CF5).U16(flags).U16(UnitsPerEm)
            .U64(Timestamp).U64(Timestamp)
            .I16(xMin).I16(yMin).I16(xMax).I16(yMax)
            .U16(MacStyle).U16(3).I16(2).I16(longOffsets ? 1 : 0).I16(0)
            .ToArray();
    }

    private byte[] CompileHorizontalHeader(int longMetrics)
    {
        int advanceMax = 0, minLeft = 0, minRight = 0, maxExtent = 0;
        if (RecalculateBounds)
        {
            advanceMax = GlyphOrder.Max(name => MetricsOf(name).Advance);
            // Each outlined glyph's width: a charstring's bounds rounded out, as hhea's recalc takes them.
            var widths = Cff is null
                ? Outlined().Select(name => (Name: name, Width: Bounds(name).XMax - Bounds(name).XMin)).ToList()
                : [.. CffBounds().Select(b => (b.Name, Width: (int)(Math.Ceiling(b.Bounds.XMax) - Math.Floor(b.Bounds.XMin))))];
            if (widths.Count > 0)
            {
                minLeft = int.MaxValue;
                minRight = int.MaxValue;
                maxExtent = int.MinValue;
                foreach (var (name, width) in widths)
                {
                    var (advance, left) = MetricsOf(name);
                    minLeft = Math.Min(minLeft, left);
                    minRight = Math.Min(minRight, advance - left - width);
                    maxExtent = Math.Max(maxExtent, left + width);
                }
            }
        }
        return new ByteWriter()
            .U32(0x00010000).I16(Ascender).I16(Descender).I16(0)
            .U16(advanceMax).I16(minLeft).I16(minRight).I16(maxExtent)
            .I16(1).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0)
            .U16(longMetrics)
            .ToArray();
    }

    /// <summary>The charstrings' bounds, of the glyphs that draw something, in glyph order.</summary>
    private List<(string Name, (double XMin, double YMin, double XMax, double YMax) Bounds)> CffBounds() =>
        [.. GlyphOrder.Select(name => (name, Cff!.Bounds(name))).Where(g => g.Item2 is not null).Select(g => (g.name, g.Item2!.Value))];

    private byte[] CompileMaximumProfile()
    {
        if (Cff is not null) return new ByteWriter().I32(0x00005000).U16(GlyphOrder.Count).ToArray();
        int points = 0, contours = 0, compositePoints = 0, compositeContours = 0, elements = 0, depth = 0;
        if (RecalculateBounds)
        {
            foreach (var name in Outlined())
            {
                var glyph = GlyphSet[name];
                if (!glyph.IsComposite)
                {
                    points = Math.Max(points, glyph.PointCount);
                    contours = Math.Max(contours, glyph.Contours.Count);
                    continue;
                }
                var (p, c, d) = GlyphSet.CompositeMaxpValues(name);
                compositePoints = Math.Max(compositePoints, p);
                compositeContours = Math.Max(compositeContours, c);
                elements = Math.Max(elements, glyph.Components!.Count);
                depth = Math.Max(depth, d);
            }
        }
        return new ByteWriter()
            .I32(0x00010000).U16(GlyphOrder.Count)
            .U16(points).U16(contours).U16(compositePoints).U16(compositeContours)
            .U16(2).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0)
            .U16(elements).U16(depth)
            .ToArray();
    }

    /// <summary>
    /// OS/2 in its <see cref="Os2Version"/>'s layout: the average advance and the Unicode ranges of
    /// <see cref="CharacterMap"/> (fontBuilder's <c>setupOS2</c> works them out), the first and last characters of the
    /// cmap saved.
    /// </summary>
    private byte[] CompileOs2()
    {
        var widths = GlyphOrder.Select(name => MetricsOf(name).Advance).Where(w => w > 0).ToList();
        var average = widths.Count == 0 ? 0 : (int)Math.Floor((double)widths.Sum() / widths.Count + 0.5);
        var ranges = new long[4];
        foreach (var bit in UnicodeRanges.Of(CharacterMap.Keys)) ranges[bit / 32] |= 1L << (bit % 32);
        var characters = CmapCharacters is { Count: > 0 } ? [.. CmapCharacters] : CharacterMap.Keys.ToList();
        var first = characters.Count == 0 ? 0 : Math.Min(0xFFFF, characters.Min());
        var last = characters.Count == 0 ? 0 : Math.Min(0xFFFF, characters.Max());
        var os2 = new ByteWriter()
            .U16(Os2Version).I16(average).U16(WeightClass).U16(WidthClass).U16(0x0004)
            .Zeros(2 * 11) // subscript, superscript and strikeout sizes and positions; sFamilyClass
            .Zeros(10) // panose
            .U32(ranges[0]).U32(ranges[1]).U32(ranges[2]).U32(ranges[3])
            .Tag("????").U16(Selection).U16(first).U16(last)
            .I16(TypoAscender).I16(TypoDescender).I16(0).U16(WinAscent).U16(WinDescent);
        if (Os2Version >= 1) os2.U32(0).U32(0);
        if (Os2Version >= 2) os2.I16(0).I16(0).U16(0).U16(32).U16(MaxContext);
        if (Os2Version > 4) throw new GeneratorException($"OS/2 version {Os2Version} isn't written");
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
    /// The cmap of <paramref name="subtables"/> as fontTools lays it out: the records sorted by platform and encoding
    /// (stably), the subtables after them in that order, a subtable with the same bytes as one before it written once
    /// and shared.
    /// </summary>
    public static byte[] CmapTable(IReadOnlyList<(int Platform, int Encoding, byte[] Data)> subtables)
    {
        subtables = [.. subtables.OrderBy(s => s.Platform).ThenBy(s => s.Encoding)];
        if (subtables.Zip(subtables.Skip(1)).Any(p => (p.First.Platform, p.First.Encoding) == (p.Second.Platform, p.Second.Encoding)))
            throw new GeneratorException("cmap subtables with the same platform and encoding");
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

    /// <summary>A format 0 subtable: a glyph id byte for each of the 256 codes.</summary>
    public static byte[] CmapFormat0(IReadOnlyDictionary<int, int> map)
    {
        var data = new ByteWriter().U16(0).U16(262).U16(0);
        for (var code = 0; code < 256; code++) data.U8(map.GetValueOrDefault(code));
        if (map.Keys.Any(c => c is < 0 or > 255)) throw new GeneratorException("format 0 maps codes 0 to 255 only");
        return data.ToArray();
    }

    /// <summary>A format 6 subtable: a glyph id for every code from the first mapped to the last.</summary>
    public static byte[] CmapFormat6(IReadOnlyDictionary<int, int> map)
    {
        var first = map.Count == 0 ? 0 : map.Keys.Min();
        var count = map.Count == 0 ? 0 : map.Keys.Max() - first + 1;
        var data = new ByteWriter().U16(6).U16(10 + 2 * count).U16(0).U16(first).U16(count);
        for (var code = first; code < first + count; code++) data.U16(map.GetValueOrDefault(code));
        return data.ToArray();
    }

    /// <summary>
    /// A format 14 subtable of Unicode variation sequences, as fontTools compiles it: for each selector in order, the
    /// characters that take their default glyph (in ranges) and those that take a glyph of their own.
    /// </summary>
    /// <param name="sequences">Each selector's characters, with their own glyph or null for the default.</param>
    public static byte[] CmapFormat14(IReadOnlyDictionary<int, IReadOnlyList<(int Character, int? Glyph)>> sequences)
    {
        var selectors = sequences.Keys.Order().ToList();
        var offset = 10 + selectors.Count * 11;
        var records = new ByteWriter();
        var data = new ByteWriter();
        foreach (var selector in selectors)
        {
            var defaults = sequences[selector].Where(e => e.Glyph is null).Select(e => e.Character).Order().ToList();
            var defaultOffset = 0;
            if (defaults.Count > 0)
            {
                defaultOffset = offset;
                var ranges = new List<(int Start, int Additional)>();
                foreach (var character in defaults)
                {
                    if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Additional + 1 == character) ranges[^1] = (ranges[^1].Start, ranges[^1].Additional + 1);
                    else ranges.Add((character, 0));
                }
                data.U32(ranges.Count);
                foreach (var (start, additional) in ranges) data.U8(start >> 16).U16(start & 0xFFFF).U8(additional);
                offset += 4 + ranges.Count * 4;
            }
            var own = sequences[selector].Where(e => e.Glyph is not null).OrderBy(e => e.Character).ThenBy(e => e.Glyph).ToList();
            var ownOffset = 0;
            if (own.Count > 0)
            {
                ownOffset = offset;
                data.U32(own.Count);
                foreach (var (character, glyph) in own) data.U8(character >> 16).U16(character & 0xFFFF).U16(glyph!.Value);
                offset += 4 + own.Count * 5;
            }
            records.U8(selector >> 16).U16(selector & 0xFFFF).U32(defaultOffset).U32(ownOffset);
        }
        var body = records.ToArray().Concat(data.ToArray()).ToArray();
        return [.. new ByteWriter().U16(14).U32(10 + body.Length).U32(selectors.Count).ToArray(), .. body];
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
    public static byte[] CmapFormat12(IReadOnlyDictionary<int, int> map) => CmapGroups(12, map);

    /// <summary>A format 13 subtable: groups of consecutive characters with the same glyph.</summary>
    public static byte[] CmapFormat13(IReadOnlyDictionary<int, int> map) => CmapGroups(13, map);

    private static byte[] CmapGroups(int format, IReadOnlyDictionary<int, int> map)
    {
        var step = format == 12 ? 1 : 0;
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach (var code in map.Keys.Order())
        {
            if (groups.Count > 0 && groups[^1].End + 1 == code && groups[^1].Glyph + (step * (code - groups[^1].Start)) == map[code])
                groups[^1] = (groups[^1].Start, code, groups[^1].Glyph);
            else
                groups.Add((code, code, map[code]));
        }
        var data = new ByteWriter().U16(format).U16(0).U32(16 + 12 * groups.Count).U32(0).U32(groups.Count);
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
            var text = record.Platform == 1 ? s_macRoman.GetBytes(record.Text) : Encoding.BigEndianUnicode.GetBytes(record.Text);
            var index = placed.FindIndex(p => p.Data.AsSpan().SequenceEqual(text));
            int offset;
            if (index >= 0)
            {
                offset = placed[index].Offset;
            }
            else
            {
                offset = strings.Length;
                strings.Bytes(text);
                placed.Add((text, offset));
            }
            head.U16(record.Platform).U16(record.Encoding).U16(record.Language).U16(record.NameId).U16(text.Length).U16(offset);
        }
        return [.. head.ToArray(), .. strings.ToArray()];
    }

    /// <summary>
    /// post: format 2, each glyph's index in the standard Macintosh names or among the font's own after them; or format
    /// 3, the header alone.
    /// </summary>
    private byte[] CompilePost()
    {
        var post = new ByteWriter().Fixed(Post == PostFormat.Names ? 2.0 : 3.0).Fixed(ItalicAngle).I16(0).I16(0).U32(0).U32(0).U32(0).U32(0).U32(0);
        if (Post == PostFormat.NoNames) return post.ToArray();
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

    private sealed record NameRecord(int Platform, int Encoding, int Language, int NameId, string Text);
}
