using System.Security.Cryptography;
using System.Text;
using Cis.Graphics;
using Cis.Text;

namespace Cis.Pdf;

/// <summary>
/// A PDF font made from a typeface, holding the glyphs drawn with it: each pair of a glyph and the text it shows gets a
/// code, and a ToUnicode CMap gives each code its text, so the text can be selected, copied and searched.
/// </summary>
/// <remarks>
/// Codes are handed out on first use to pairs of a glyph and its text, not to glyphs: a ToUnicode CMap maps codes, not
/// occurrences, so a glyph that shows different text in different places (the same glyph for two characters; one
/// glyph of a cluster carrying its text and another carrying none) takes a code for each. A glyph with two codes is
/// in the font twice; it is rarely more than one or two.
/// </remarks>
internal abstract class PdfFont
{
    private readonly List<(ushort Glyph, string Text)> _codes = [];
    private readonly Dictionary<(ushort Glyph, string Text), ushort> _lookup = [];
    private readonly int _maxCodes;

    protected PdfFont(IGlyphTypeface typeface, int objectNumber, string resourceName, int maxCodes)
    {
        Typeface = typeface;
        ObjectNumber = objectNumber;
        ResourceName = resourceName;
        _maxCodes = maxCodes;
    }

    public IGlyphTypeface Typeface { get; }

    /// <summary>The number of the font object, which pages and forms refer to.</summary>
    public int ObjectNumber { get; }

    /// <summary>The font's name in the resource dictionary.</summary>
    public string ResourceName { get; }

    /// <summary>The glyphs and texts of codes 1, 2, …: code 0 is never handed out.</summary>
    protected IReadOnlyList<(ushort Glyph, string Text)> Codes => _codes;

    /// <summary>
    /// The code that draws <paramref name="glyph"/> and reads as <paramref name="text"/> (empty: as nothing); false
    /// when the font has no code left for a pair it doesn't have yet.
    /// </summary>
    public bool TryGetCode(ushort glyph, string text, out ushort code)
    {
        if (_lookup.TryGetValue((glyph, text), out code)) return true;
        if (_codes.Count == _maxCodes) return false;
        _codes.Add((glyph, text));
        code = (ushort)_codes.Count;
        _lookup.Add((glyph, text), code);
        return true;
    }

    /// <summary>The width of the glyph code <paramref name="code"/> draws, in thousandths of an em, as the PDF gives it.</summary>
    public float Width(ushort code) => Advance(_codes[code - 1].Glyph) * 1000 / Typeface.UnitsPerEm;

    /// <summary>Writes <paramref name="code"/> as the bytes of a string shown in this font, in hexadecimal.</summary>
    public abstract void WriteCode(PdfBytes content, ushort code);

    /// <summary>Writes the font and the objects it refers to, now that it has every glyph.</summary>
    public abstract void Write(PdfFile file);

    /// <summary>
    /// The glyph's advance in font units: the typeface's own at its instance, or for a typeface that doesn't give
    /// advances, the right edge of its ink. The text is placed glyph by glyph whatever it is; it only tells readers
    /// how far a glyph reaches, where they look for spaces between words.
    /// </summary>
    private float Advance(ushort glyph)
    {
        if (Typeface is Typeface typeface) return typeface.GetAdvanceWidth(glyph);
        var bounds = Typeface.GetGlyphBounds(glyph);
        return bounds.IsEmpty ? 0 : MathF.Max(0, bounds.Right);
    }

    /// <summary>The typeface's PostScript name, or a made-up one for a typeface that has none.</summary>
    protected string PostScriptName()
    {
        var name = Typeface is Typeface face ? face.Face.PostScriptName : "";
        if (Typeface is Typeface { IsVariationInstance: true }) name += "-Instance";
        var clean = new StringBuilder();
        foreach (var c in name)
        {
            if (c is > ' ' and < '\x7F' and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%')) clean.Append(c);
        }
        return clean.Length > 0 ? clean.ToString() : "CisFont";
    }

    /// <summary>
    /// Six capital letters naming the subset, as PDF requires of an embedded subset: from a hash of its glyphs, so the
    /// same subset always gets the same tag and different ones almost never share one.
    /// </summary>
    protected string SubsetTag()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(GetType().Name + PostScriptName()));
        Span<byte> pair = stackalloc byte[2];
        foreach (var (glyph, text) in _codes)
        {
            pair[0] = (byte)(glyph >> 8);
            pair[1] = (byte)glyph;
            hash.AppendData(pair);
            hash.AppendData(Encoding.UTF8.GetBytes(text));
        }
        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        var tag = new char[6];
        for (var i = 0; i < 6; i++) tag[i] = (char)('A' + (digest[i] % 26));
        return new string(tag);
    }

    /// <summary>
    /// Writes the font's descriptor: what a reader needs to know of an embedded font besides its program (which
    /// <paramref name="program"/> adds, when the font has one).
    /// </summary>
    protected void WriteDescriptor(PdfFile file, int descriptor, string name, (int Left, int Bottom, int Right, int Top) bounds, Action<PdfBytes>? program)
    {
        var scale = 1000 / Typeface.UnitsPerEm;
        float ascent = bounds.Top, descent = bounds.Bottom, capHeight = bounds.Top, italicAngle = 0;
        if (Typeface is Typeface face)
        {
            ascent = face.Metrics.Ascent * scale;
            descent = -face.Metrics.Descent * scale;
            capHeight = face.Metrics.CapHeight * scale;
            italicAngle = face.Face.ItalicAngle;
        }
        var d = new PdfBytes();
        d.Open().Key("Type").Name("FontDescriptor").Key("FontName").Name(name)
            // Symbolic: the font's glyphs are reached by code, not through a standard Latin encoding.
            .Key("Flags").Int(italicAngle != 0 ? 4 | 64 : 4)
            .Key("FontBBox").OpenArray().Int(bounds.Left).Int(bounds.Bottom).Int(bounds.Right).Int(bounds.Top).CloseArray()
            .Key("ItalicAngle").Real(italicAngle)
            .Key("Ascent").Real(ascent).Key("Descent").Real(descent).Key("CapHeight").Real(capHeight)
            // Required, and only a hint to substitutes for a font that is embedded anyway.
            .Key("StemV").Int(80);
        program?.Invoke(d);
        d.Close();
        file.WriteObject(descriptor, d);
    }

    /// <summary>
    /// The ToUnicode CMap: each code with text to that text, in UTF-16BE, in blocks of at most a hundred; codes of
    /// <paramref name="codeBytes"/> bytes.
    /// </summary>
    protected byte[] ToUnicode(int codeBytes)
    {
        var c = new PdfBytes();
        c.Raw("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        c.Raw("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        c.Raw("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        c.Raw(codeBytes == 1 ? "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" : "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        var mapped = new List<int>();
        for (var i = 0; i < _codes.Count; i++)
        {
            if (_codes[i].Text.Length > 0) mapped.Add(i + 1);
        }
        for (var start = 0; start < mapped.Count; start += 100)
        {
            var count = Math.Min(100, mapped.Count - start);
            c.Int(count).Raw(" beginbfchar\n");
            for (var i = start; i < start + count; i++)
            {
                var code = mapped[i];
                c.Raw("<");
                WriteCode(c, (ushort)code);
                c.Raw("> <");
                foreach (var unit in _codes[code - 1].Text) c.HexCode(unit);
                c.Raw(">\n");
            }
            c.Raw("endbfchar\n");
        }
        c.Raw("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return c.Span.ToArray();
    }
}
