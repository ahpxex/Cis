using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// A Type 0 font with Identity-H encoding over a CID-keyed CFF font program built from the outlines of the glyphs drawn
/// with it: the font almost every glyph is drawn with. Code n is glyph n of the font program.
/// </summary>
/// <remarks>
/// <para>
/// The font program is built from <see cref="IGlyphTypeface.TryGetGlyphOutline"/> at the typeface's instance rather
/// than cut from the font file, whatever its outlines (TrueType, CFF, CFF2): the shapes embedded are exactly those the
/// renderers fill, variations, composite glyphs and blends applied, and one writer serves every format. What that
/// leaves out is what a PDF doesn't use: hinting (a PDF is drawn at any size on any device), the font's own tables
/// for layout (the PDF places each glyph), and its character map (the ToUnicode CMap carries the text).
/// </para>
/// <para>
/// Color glyphs are drawn as images; their codes here are for the text, shown invisibly over the images, so they have
/// no outline. Glyphs whose contours overlap are not drawn with this font but with a <see cref="Type3Font"/> (see
/// <see cref="OverlapTest"/>).
/// </para>
/// </remarks>
internal sealed class CffFont(IGlyphTypeface typeface, int objectNumber, string resourceName)
    : PdfFont(typeface, objectNumber, resourceName, MaxCodes)
{
    /// <summary>The most codes one font holds: two-byte codes, less code 0 (the font program's <c>.notdef</c>).</summary>
    public const int MaxCodes = 0xFFFF;

    public override void WriteCode(PdfBytes content, ushort code) => content.HexCode(code);

    public override void Write(PdfFile file)
    {
        var cff = new CffWriter();
        foreach (var (glyph, _) in Codes)
        {
            var g = glyph;
            var drawsOutline = !Typeface.IsColorGlyph(g);
            cff.Add(Typeface.UnitsPerEm, drawsOutline ? sink => Typeface.TryGetGlyphOutline(g, sink) : null);
        }
        var name = SubsetTag() + "+" + PostScriptName();
        var program = cff.Build(name);

        int descendant = file.Allocate(), descriptor = file.Allocate(), fontFile = file.Allocate(), toUnicode = file.Allocate();
        var d = new PdfBytes();
        d.Open().Key("Type").Name("Font").Key("Subtype").Name("Type0").Key("BaseFont").Name(name)
            .Key("Encoding").Name("Identity-H")
            .Key("DescendantFonts").OpenArray().Ref(descendant).CloseArray()
            .Key("ToUnicode").Ref(toUnicode).Close();
        file.WriteObject(ObjectNumber, d);

        d = new PdfBytes();
        d.Open().Key("Type").Name("Font").Key("Subtype").Name("CIDFontType0").Key("BaseFont").Name(name)
            .Key("CIDSystemInfo").Open().Key("Registry").TextString("Adobe").Key("Ordering").TextString("Identity").Key("Supplement").Int(0).Close()
            .Key("FontDescriptor").Ref(descriptor)
            .Key("DW").Int(0)
            .Key("W").OpenArray().Int(1).OpenArray();
        for (var code = 1; code <= Codes.Count; code++) d.Real(Width((ushort)code));
        d.CloseArray().CloseArray().Close();
        file.WriteObject(descendant, d);

        WriteDescriptor(file, descriptor, name, cff.Bounds, d => d.Key("FontFile3").Ref(fontFile));

        d = new PdfBytes();
        d.Key("Subtype").Name("CIDFontType0C");
        file.WriteStream(fontFile, d, program);

        file.WriteStream(toUnicode, new PdfBytes(), ToUnicode(codeBytes: 2));
    }
}
