using Cis.Graphics;

namespace Cis.Text;

/// <summary>Whether a face's glyphs are upright or slanted.</summary>
public enum FontStyle
{
    Normal,
    Italic,
    Oblique,
}

/// <summary>
/// A face's vertical metrics, in font units. <see cref="Ascent"/> and <see cref="Descent"/> are both distances from
/// the baseline (descent is positive below it); positions are y-up from the baseline, and a decoration's position is
/// the top of its stroke.
/// </summary>
/// <remarks>
/// Values a font leaves out are derived: x-height and cap height from the heights of "x" and "H" (or 0.5 and 0.7 em),
/// an underline 1/20 em thick 1/10 em below the baseline, and a strikeout as thick as the underline, centered on half
/// the x-height.
/// </remarks>
public readonly record struct FontMetrics(
    float UnitsPerEm,
    float Ascent,
    float Descent,
    float LineGap,
    float CapHeight,
    float XHeight,
    float UnderlinePosition,
    float UnderlineThickness,
    float StrikeoutPosition,
    float StrikeoutThickness);

/// <summary>A design axis of a variable font, in user-space values (e.g. weight 100 to 900).</summary>
/// <param name="Tag">The four-character axis tag, such as <c>wght</c>, <c>wdth</c>, <c>opsz</c>.</param>
/// <param name="IsHidden">The font asks not to show this axis in user interfaces.</param>
public sealed record VariationAxis(string Tag, string Name, float Minimum, float Default, float Maximum, bool IsHidden);

/// <summary>A named instance of a variable font: a style the font names, such as "Bold Condensed", at fixed axis values.</summary>
public sealed class NamedInstance
{
    internal NamedInstance(string name, string? postScriptName, FontVariation[] variations)
    {
        Name = name;
        PostScriptName = postScriptName;
        Variations = variations;
    }

    /// <summary>The style's name; empty when the font's name table lacks it.</summary>
    public string Name { get; }

    /// <summary>The instance's PostScript name, or null when the font gives it none.</summary>
    public string? PostScriptName { get; }

    /// <summary>The value of every axis at this instance, in the order of <see cref="FontFace.Axes"/>.</summary>
    public IReadOnlyList<FontVariation> Variations { get; }

    public override string ToString() => PostScriptName ?? Name;
}

/// <summary>
/// One face of a font file: its names, style, metrics, character map and glyph data. Immutable and safe to use from
/// any thread. Draw it through a <see cref="Typeface"/>, which also picks the instance of a variable font.
/// </summary>
/// <remarks>
/// Every table is checked when the face loads, so a face that loads answers every later query without throwing: a
/// glyph whose own data turns out to be malformed draws as empty and maps nothing.
/// </remarks>
public sealed class FontFace
{
    private const uint TrueTypeVersion = 0x00010000;
    private const uint CffVersion = 0x4F54544F; // 'OTTO'
    private const uint AppleTrueTypeVersion = 0x74727565; // 'true'

    private readonly Dictionary<uint, FontBytes> _tables;
    private readonly CharacterMap _cmap;
    private readonly HorizontalMetrics _hmtx;
    private readonly Lazy<Typeface> _default;
    private FontLayout? _layout;

    private FontFace(Dictionary<uint, FontBytes> tables, int index)
    {
        Index = index;
        _tables = tables;

        // Apple bitmap-only fonts carry their header as bhed, so that readers without bitmap support skip them.
        if (!_tables.ContainsKey(Tags.Make("head")) && _tables.ContainsKey(Tags.Make("bhed")))
            InvalidFontException.Throw("The font has only embedded bitmaps (bhed), which are not supported.");
        var head = Required("head");
        if (head.Length < 54) InvalidFontException.Throw("The head table is too short.");
        UnitsPerEm = head.U16(18);
        if (UnitsPerEm is < 16 or > 16384) InvalidFontException.Throw($"The font has {UnitsPerEm} units per em.");
        var indexToLocFormat = head.I16(50);

        var maxp = Required("maxp");
        if (maxp.Length < 6) InvalidFontException.Throw("The maxp table is too short.");
        GlyphCount = maxp.U16(4);
        if (GlyphCount == 0) InvalidFontException.Throw("The font has no glyphs.");

        _hmtx = new HorizontalMetrics(Required("hhea"), Required("hmtx"), GlyphCount);
        _cmap = new CharacterMap(Required("cmap"), GlyphCount, Table("OS/2"));

        var names = new NameTable(Table("name"));
        FamilyName = names.Get(NameTable.TypographicFamily) ?? names.Get(NameTable.Family) ?? "";
        SubfamilyName = names.Get(NameTable.TypographicSubfamily) ?? names.Get(NameTable.Subfamily) ?? "";
        FullName = names.Get(NameTable.FullName) ?? "";
        PostScriptName = names.Get(NameTable.PostScriptName) ?? "";

        TableMetrics = ReadMetrics(head, Table("OS/2"), Required("hhea"), Table("post"), out var weight, out var width, out var style);
        Weight = weight;
        Width = width;
        Style = style;
        var post = Table("post");
        ItalicAngle = post.Length >= 8 && float.IsFinite(post.Fixed(4)) ? post.Fixed(4) : 0f;

        Axes = VariationAxes.Read(Table("fvar"), Table("avar"), names, out var variationAxes);
        Variations = variationAxes;
        NamedInstances = variationAxes is null ? [] : VariationAxes.ReadInstances(Table("fvar"), names);

        if (_tables.TryGetValue(Tags.Make("glyf"), out var glyf))
        {
            Glyf = new GlyfOutlines(glyf, Required("loca"), indexToLocFormat, GlyphCount);
            if (Variations is not null && _tables.TryGetValue(Tags.Make("gvar"), out var gvar)) Gvar = new GlyphVariations(gvar, GlyphCount, Variations.AxisCount);
        }
        else if (_tables.TryGetValue(Tags.Make("CFF "), out var cff))
        {
            Cff = CffOutlines.ReadCff(cff, GlyphCount, UnitsPerEm);
        }
        else if (_tables.TryGetValue(Tags.Make("CFF2"), out var cff2))
        {
            Cff = CffOutlines.ReadCff2(cff2, GlyphCount, Variations?.AxisCount ?? 0, UnitsPerEm);
        }

        if (Variations is not null)
        {
            if (_tables.TryGetValue(Tags.Make("HVAR"), out var hvar)) Hvar = new HorizontalVariations(hvar, Variations.AxisCount);
            if (_tables.TryGetValue(Tags.Make("MVAR"), out var mvar)) Mvar = new MetricVariations(mvar, Variations.AxisCount);
        }
        if (_tables.TryGetValue(Tags.Make("COLR"), out var colr))
        {
            var palettes = _tables.TryGetValue(Tags.Make("CPAL"), out var cpal) ? new ColorPalettes(cpal) : null;
            Colr = new ColorGlyphs(colr, GlyphCount, palettes, Variations?.AxisCount ?? 0);
        }
        if (_tables.TryGetValue(Tags.Make("sbix"), out var sbix)) Sbix = ColorBitmaps.Read(sbix, GlyphCount);
        if (_tables.TryGetValue(Tags.Make("CBLC"), out var cblc) && _tables.TryGetValue(Tags.Make("CBDT"), out var cbdt)) Cbdt = CbdtBitmaps.Read(cblc, cbdt, GlyphCount);
        // A face with no outlines that draws from embedded bitmap strikes the reader doesn't draw, monochrome ones
        // (EBDT) or color ones it can't read (CBDT without CBLC, or in another version), is rejected as Apple's
        // bitmap-only fonts are: loaded, it would map characters to glyphs that draw nothing, where layout could fall
        // back on a face that draws them.
        if (!HasOutlines && Sbix is null && Cbdt is null && FirstTable("CBDT", "EBDT") is { } bitmaps)
            InvalidFontException.Throw($"The font has only embedded bitmaps ({bitmaps}), which are not supported.");
        _default = new Lazy<Typeface>(() => new Typeface(this));
    }

    /// <summary>The face's position in its font file (0 unless the file is a collection).</summary>
    public int Index { get; }

    /// <summary>The family name, preferring the typographic family (which groups more than four styles).</summary>
    public string FamilyName { get; }

    /// <summary>The style name within the family, such as "Bold Italic".</summary>
    public string SubfamilyName { get; }

    public string FullName { get; }

    public string PostScriptName { get; }

    /// <summary>The weight class, 1 to 1000: 400 is regular, 700 bold.</summary>
    public int Weight { get; }

    /// <summary>The width class, 1 (ultra-condensed) to 9 (ultra-expanded): 5 is normal.</summary>
    public int Width { get; }

    public FontStyle Style { get; }

    /// <summary>
    /// The slant of upright strokes in degrees, counter-clockwise from vertical (<c>post</c>): negative for glyphs that
    /// lean right, as italics do; 0 when upright or not given.
    /// </summary>
    public float ItalicAngle { get; }

    /// <summary>Font design units per em.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The number of glyphs; glyph IDs run from 0 (the missing-glyph glyph) to one less than this.</summary>
    public int GlyphCount { get; }

    /// <summary>Metrics of the default instance; <see cref="Typeface.Metrics"/> has those of a variable instance.</summary>
    public FontMetrics Metrics => _default.Value.Metrics;

    /// <summary>
    /// The metrics as the tables give them at the default instance, with NaN for each value the font leaves out
    /// (<see cref="Typeface"/> derives those, at its own instance).
    /// </summary>
    internal FontMetrics TableMetrics { get; }

    /// <summary>The design axes of a variable font; empty for a static one.</summary>
    public IReadOnlyList<VariationAxis> Axes { get; }

    /// <summary>The styles a variable font names, such as its weights; empty for a static font.</summary>
    public IReadOnlyList<NamedInstance> NamedInstances { get; }

    /// <summary>Whether the face has outlines (TrueType or CFF); a face with only bitmaps or color glyphs may not.</summary>
    public bool HasOutlines => Glyf is not null || Cff is not null;

    internal GlyfOutlines? Glyf { get; }

    internal GlyphVariations? Gvar { get; }

    internal CffOutlines? Cff { get; }

    internal VariationAxes? Variations { get; }

    internal HorizontalVariations? Hvar { get; }

    internal MetricVariations? Mvar { get; }

    internal HorizontalMetrics HorizontalMetrics => _hmtx;

    /// <summary>The COLR color glyphs (with their CPAL palettes), or null.</summary>
    internal ColorGlyphs? Colr { get; }

    /// <summary>The sbix bitmap glyphs, or null.</summary>
    internal ColorBitmaps? Sbix { get; }

    /// <summary>The CBLC and CBDT bitmap glyphs, or null.</summary>
    internal CbdtBitmaps? Cbdt { get; }

    /// <summary>
    /// Whether the face has color glyphs at all (a COLR, sbix, or CBLC and CBDT table): an emoji font, or another
    /// color font.
    /// </summary>
    internal bool HasColorGlyphs => Colr is not null || Sbix is not null || Cbdt is not null;

    /// <summary>Whether the glyph has a color form: COLR layers, or a bitmap (CBDT's or sbix's).</summary>
    internal bool IsColorGlyph(ushort glyph) => Colr?.IsColorGlyph(glyph) == true || BitmapsOf(glyph) is not null;

    /// <summary>
    /// The table that has a bitmap for the glyph, or null: CBDT's before sbix's, in the order HarfBuzz paints them,
    /// when a face has both.
    /// </summary>
    internal IBitmapGlyphs? BitmapsOf(ushort glyph) =>
        Cbdt is { } cbdt && cbdt.HasBitmap(glyph) ? cbdt : Sbix is { } sbix && sbix.HasBitmap(glyph) ? sbix : null;

    /// <summary>
    /// Maps a Unicode code point to its glyph. Returns false (and glyph 0) when the face has no glyph for it.
    /// </summary>
    public bool TryGetGlyph(int codePoint, out ushort glyph)
    {
        glyph = _cmap.Map(codePoint);
        return glyph != 0;
    }

    /// <summary>
    /// Maps a code point followed by a variation selector (U+FE00–FE0F, U+E0100–E01EF), such as an emoji or text
    /// presentation selector or a CJK ideographic variant. Falls back to the plain mapping when the face has no
    /// variant for the pair but supports the base character.
    /// </summary>
    public bool TryGetGlyph(int codePoint, int variationSelector, out ushort glyph)
    {
        glyph = _cmap.Map(codePoint, variationSelector);
        return glyph != 0;
    }

    /// <summary>Maps a code point and variation selector as shaping does (see <see cref="CharacterMap.TryMapVariation"/>).</summary>
    internal bool TryGetVariationGlyph(int codePoint, int variationSelector, out ushort glyph) => _cmap.TryMapVariation(codePoint, variationSelector, out glyph);

    /// <summary>The face's GSUB, GPOS and GDEF tables and the shape plans made for it, read on first use.</summary>
    internal FontLayout Layout => Volatile.Read(ref _layout) ?? CreateLayout();

    /// <summary>The glyph's advance width in font units, for the default instance.</summary>
    public float GetAdvanceWidth(ushort glyph) => _hmtx.Advance(glyph);

    /// <summary>Parses the face whose table directory is at <paramref name="offset"/>, reading only its own tables.</summary>
    internal static FontFace Parse(FontData file, long offset, int index) => new(ReadTables(file, offset), index);

    private FontLayout CreateLayout()
    {
        Interlocked.CompareExchange(ref _layout, new FontLayout(this), null);
        return _layout!;
    }

    private FontBytes Required(string tag)
    {
        if (!_tables.TryGetValue(Tags.Make(tag), out var table)) InvalidFontException.Throw($"The font has no {tag} table.");
        return table;
    }

    /// <summary>The table with <paramref name="tag"/>, or empty bytes when the face has none.</summary>
    internal FontBytes Table(string tag) => _tables.TryGetValue(Tags.Make(tag), out var table) ? table : default;

    /// <summary>The first of <paramref name="tags"/> the face has a table with; null for none.</summary>
    private string? FirstTable(params ReadOnlySpan<string> tags)
    {
        foreach (var tag in tags)
        {
            if (_tables.ContainsKey(Tags.Make(tag))) return tag;
        }
        return null;
    }

    /// <summary>The tables of the face whose directory is at <paramref name="offset"/>, read from the file.</summary>
    internal static Dictionary<uint, FontBytes> ReadTables(FontData file, long offset)
    {
        var directory = ReadTableDirectory(file, offset);
        var tables = new Dictionary<uint, FontBytes>(directory.Count);
        foreach (var (tag, (start, length)) in directory) tables.Add(tag, file.Read(start, length));
        return tables;
    }

    /// <summary>
    /// Where each table of the face whose directory is at <paramref name="offset"/> lies in the file, without reading
    /// the tables: finding a face by name reads only the names of the others.
    /// </summary>
    internal static Dictionary<uint, (long Start, long Length)> ReadTableDirectory(FontData file, long offset)
    {
        var header = file.Read(offset, 12);
        var version = header.U32(0);
        if (version is not (TrueTypeVersion or CffVersion or AppleTrueTypeVersion))
        {
            InvalidFontException.Throw($"The data is not an OpenType font (version 0x{version:X8}).");
        }
        var count = header.U16(4);
        // Read after the header, not with it: a valid file's ranges never overlap, which FileFontData counts on.
        var records = file.Read(offset + 12, 16L * count);
        records.CheckArray(0, count, 16, "table directory");
        var tables = new Dictionary<uint, (long, long)>(count);
        for (var i = 0; i < count; i++)
        {
            var record = 16L * i;
            var tag = records.U32(record);
            var start = records.U32(record + 8);
            var length = records.U32(record + 12);
            if (start > file.Length - (long)length) InvalidFontException.Throw($"The {Tags.ToString(tag)} table runs past the end of the file.");
            // A repeated tag is malformed; the first record wins, as in other readers.
            tables.TryAdd(tag, (start, length));
        }
        return tables;
    }

    /// <summary>The tags of the face's tables, for tests that compare faces loaded different ways.</summary>
    internal IEnumerable<uint> TableTags => _tables.Keys;

    private FontMetrics ReadMetrics(FontBytes head, FontBytes os2, FontBytes hhea, FontBytes post, out int weight, out int width, out FontStyle style)
    {
        var macStyle = head.U16(44);
        weight = (macStyle & 1) != 0 ? 700 : 400;
        width = 5;
        style = (macStyle & 2) != 0 ? FontStyle.Italic : FontStyle.Normal;

        float ascent = hhea.I16(4), descent = -hhea.I16(6), lineGap = hhea.I16(8);
        float capHeight = float.NaN, xHeight = float.NaN, strikeoutThickness = float.NaN, strikeoutPosition = float.NaN;
        if (os2.Length >= 78)
        {
            var weightClass = os2.U16(4);
            if (weightClass is >= 1 and <= 1000) weight = weightClass;
            var widthClass = os2.U16(6);
            if (widthClass is >= 1 and <= 9) width = widthClass;
            var selection = os2.U16(62);
            style = (selection & 0x200) != 0 ? FontStyle.Oblique : (selection & 1) != 0 ? FontStyle.Italic : style;
            if (os2.I16(26) > 0) (strikeoutThickness, strikeoutPosition) = (os2.I16(26), os2.I16(28));
            // USE_TYPO_METRICS, or an hhea without vertical metrics, makes the typographic metrics authoritative.
            if ((selection & 0x80) != 0 || (ascent == 0 && descent == 0))
            {
                ascent = os2.I16(68);
                descent = -os2.I16(70);
                lineGap = os2.I16(72);
            }
            if (os2.U16(0) >= 2 && os2.Length >= 90)
            {
                if (os2.I16(86) > 0) xHeight = os2.I16(86);
                if (os2.I16(88) > 0) capHeight = os2.I16(88);
            }
        }

        float underlinePosition = float.NaN, underlineThickness = float.NaN;
        if (post.Length >= 12 && post.I16(10) > 0) (underlinePosition, underlineThickness) = (post.I16(8), post.I16(10));
        return new FontMetrics(UnitsPerEm, ascent, descent, lineGap, capHeight, xHeight, underlinePosition, underlineThickness, strikeoutPosition, strikeoutThickness);
    }
}
