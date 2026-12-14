using System.Numerics;
using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// The one resource dictionary every page and form of the document shares: fonts, images and forms, graphics states,
/// patterns and shadings, each named by its first use (<c>F1</c>, <c>X1</c>, <c>GS1</c>, <c>P1</c>, <c>Sh1</c>).
/// </summary>
/// <remarks>
/// Sharing one dictionary lets pages be written as they come while fonts, which gather glyphs from every page, are
/// written at the end: pages refer to the dictionary, which is written last. A content stream only names what it
/// uses, and a reader looks names up as it meets them, so the entries a page doesn't use cost it nothing. Objects that
/// are drawn the same way again (a graphics state, a gradient, an image) are written once and named once.
/// </remarks>
internal sealed class PdfResources
{
    private readonly PdfFile _file;
    private readonly List<(string Name, int Object)> _fonts = [];
    private readonly List<(string Name, int Object)> _xObjects = [];
    private readonly List<(string Name, int Object)> _states = [];
    private readonly List<(string Name, int Object)> _patterns = [];
    private readonly List<(string Name, int Object)> _shadings = [];
    private readonly Dictionary<(float Alpha, int SoftMask), string> _stateNames = [];
    private readonly Dictionary<IGlyphTypeface, FaceFonts> _faces = new(ReferenceEqualityComparer.Instance);
    private readonly List<PdfFont> _allFonts = [];
    private readonly OverlapTest _overlaps = new();
    private readonly Dictionary<(Brush Brush, bool Alpha), int> _shadingObjects = [];
    private readonly Dictionary<(Brush Brush, Matrix3x2 Matrix), string> _patternNames = [];
    private readonly Dictionary<(Brush Brush, bool Alpha), string> _shadingNames = [];

    public PdfResources(PdfFile file)
    {
        _file = file;
        ObjectNumber = file.Allocate();
    }

    /// <summary>The number of the resource dictionary object.</summary>
    public int ObjectNumber { get; }

    public PdfFile File => _file;

    /// <summary>Names an image or form XObject already written (or to be) as object <paramref name="obj"/>.</summary>
    public string AddXObject(int obj)
    {
        var name = "X" + (_xObjects.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _xObjects.Add((name, obj));
        return name;
    }

    /// <summary>
    /// The graphics state that paints with constant alpha <paramref name="alpha"/> (fills and strokes), through the soft
    /// mask object <paramref name="softMask"/> when it isn't 0.
    /// </summary>
    public string State(float alpha, int softMask = 0)
    {
        alpha = MathF.Round(Math.Clamp(alpha, 0, 1), PdfBytes.Decimals);
        if (_stateNames.TryGetValue((alpha, softMask), out var name)) return name;
        var obj = _file.Allocate();
        var d = new PdfBytes();
        d.Open().Key("Type").Name("ExtGState").Key("ca").Real(alpha).Key("CA").Real(alpha);
        if (softMask != 0) d.Key("SMask").Open().Key("Type").Name("Mask").Key("S").Name("Luminosity").Key("G").Ref(softMask).Close();
        d.Close();
        _file.WriteObject(obj, d);
        name = Name("GS", _states, obj);
        _stateNames.Add((alpha, softMask), name);
        return name;
    }

    /// <summary>
    /// The pattern that paints <paramref name="brush"/> (a gradient) whose geometry is in the space
    /// <paramref name="matrix"/> maps to the default space of the content stream it is used in.
    /// </summary>
    public string Pattern(in Brush brush, in Matrix3x2 matrix)
    {
        if (_patternNames.TryGetValue((brush, matrix), out var name)) return name;
        var obj = _file.Allocate();
        var d = new PdfBytes();
        d.Open().Key("Type").Name("Pattern").Key("PatternType").Int(2).Key("Shading").Ref(ShadingObject(brush, alpha: false))
            .Key("Matrix").OpenArray().Matrix(matrix).CloseArray().Close();
        _file.WriteObject(obj, d);
        name = Name("P", _patterns, obj);
        _patternNames.Add((brush, matrix), name);
        return name;
    }

    /// <summary>The shading of <paramref name="brush"/>'s colors, or (<paramref name="alpha"/>) of its alpha as gray.</summary>
    public string Shading(in Brush brush, bool alpha)
    {
        if (_shadingNames.TryGetValue((brush, alpha), out var name)) return name;
        name = Name("Sh", _shadings, ShadingObject(brush, alpha));
        _shadingNames.Add((brush, alpha), name);
        return name;
    }

    private int ShadingObject(in Brush brush, bool alpha)
    {
        if (_shadingObjects.TryGetValue((brush, alpha), out var obj)) return obj;
        obj = Gradients.WriteShading(_file, brush, alpha);
        _shadingObjects.Add((brush, alpha), obj);
        return obj;
    }

    /// <summary>
    /// The font that draws <paramref name="glyph"/> of <paramref name="typeface"/> reading as <paramref name="text"/>,
    /// and its code there: the typeface's CFF font, or its Type 3 font for a glyph whose contours overlap (see
    /// <see cref="OverlapTest"/>); the next one of the kind made from it once that one's codes run out.
    /// </summary>
    public PdfFont Font(IGlyphTypeface typeface, ushort glyph, string text, out ushort code)
    {
        if (!_faces.TryGetValue(typeface, out var face)) _faces.Add(typeface, face = new FaceFonts());
        if (!face.Overlaps.TryGetValue(glyph, out var overlaps))
        {
            // Color glyphs are drawn as images, their text shown invisibly: they need no outline.
            overlaps = !typeface.IsColorGlyph(glyph) && _overlaps.Overlaps(typeface, glyph);
            face.Overlaps.Add(glyph, overlaps);
        }
        var fonts = overlaps ? face.Type3 : face.Cff;
        foreach (var font in fonts)
        {
            if (font.TryGetCode(glyph, text, out code)) return font;
        }
        var obj = _file.Allocate();
        var name = Name("F", _fonts, obj);
        PdfFont added = overlaps ? new Type3Font(typeface, obj, name) : new CffFont(typeface, obj, name);
        fonts.Add(added);
        _allFonts.Add(added);
        _ = added.TryGetCode(glyph, text, out code);
        return added;
    }

    /// <summary>Writes the fonts, which have every glyph now, and the dictionary.</summary>
    public void Finish()
    {
        foreach (var font in _allFonts) font.Write(_file);
        var d = new PdfBytes();
        d.Open().Key("ProcSet").OpenArray().Name("PDF").Name("Text").Name("ImageB").Name("ImageC").CloseArray();
        Category(d, "Font", _fonts);
        Category(d, "XObject", _xObjects);
        Category(d, "ExtGState", _states);
        Category(d, "Pattern", _patterns);
        Category(d, "Shading", _shadings);
        d.Close();
        _file.WriteObject(ObjectNumber, d);
    }

    /// <summary>The fonts made from one typeface, and which of its glyphs overlap.</summary>
    private sealed class FaceFonts
    {
        public List<PdfFont> Cff { get; } = [];

        public List<PdfFont> Type3 { get; } = [];

        public Dictionary<ushort, bool> Overlaps { get; } = [];
    }

    private static void Category(PdfBytes d, string key, List<(string Name, int Object)> entries)
    {
        if (entries.Count == 0) return;
        d.Key(key).Open();
        foreach (var (name, obj) in entries) d.Line().Name(name).Ref(obj);
        d.Close();
    }

    private static string Name(string prefix, List<(string Name, int Object)> list, int obj)
    {
        var name = prefix + (list.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        list.Add((name, obj));
        return name;
    }
}
