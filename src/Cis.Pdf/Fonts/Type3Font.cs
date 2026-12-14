using System.Globalization;
using System.Numerics;
using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// A Type 3 font whose glyph procedures fill the glyphs' outlines with the nonzero winding rule: the font for glyphs
/// whose contours overlap, which CoreGraphics (Preview, macOS printing) fills with the even-odd rule when they come in
/// a CFF font program, leaving holes where they cross (see <see cref="OverlapTest"/>).
/// </summary>
/// <remarks>
/// Each glyph is a path in thousandths of an em, as in the CFF fonts, with the same outline the renderers fill, filled
/// as an uncolored glyph (<c>d1</c>): in the text's color, gradient or pattern, as the CFF fonts' glyphs are. Its
/// text reads through the same ToUnicode CMap. Codes are single bytes, so a font holds 255 glyphs and the typeface's
/// next Type 3 font takes over after that.
/// </remarks>
internal sealed class Type3Font(IGlyphTypeface typeface, int objectNumber, string resourceName)
    : PdfFont(typeface, objectNumber, resourceName, MaxCodes)
{
    public const int MaxCodes = 255;

    public override void WriteCode(PdfBytes content, ushort code) => content.HexByte((byte)code);

    public override void Write(PdfFile file)
    {
        var scale = 1000 / Typeface.UnitsPerEm;
        var emitter = new PathEmitter();
        var procedures = new int[Codes.Count];
        float left = 0, bottom = 0, right = 0, top = 0;
        var path = new PdfBytes();
        var content = new PdfBytes();
        for (var i = 0; i < Codes.Count; i++)
        {
            path.Clear();
            emitter.Begin(path, Matrix3x2.CreateScale(scale));
            Typeface.TryGetGlyphOutline(Codes[i].Glyph, emitter);
            var bounds = emitter.Bounds;
            content.Clear();
            content.Real(Width((ushort)(i + 1))).Int(0);
            if (bounds.IsEmpty)
            {
                content.Int(0).Int(0).Int(0).Int(0).Op("d1");
            }
            else
            {
                content.Reals(MathF.Floor(bounds.Left), MathF.Floor(bounds.Top), MathF.Ceiling(bounds.Right), MathF.Ceiling(bounds.Bottom)).Op("d1");
                content.Bytes(path.Span).Op("f");
                left = MathF.Min(left, bounds.Left);
                bottom = MathF.Min(bottom, bounds.Top);
                right = MathF.Max(right, bounds.Right);
                top = MathF.Max(top, bounds.Bottom);
            }
            procedures[i] = file.Allocate();
            file.WriteStream(procedures[i], new PdfBytes(), content.Span);
        }

        var name = SubsetTag() + "+" + PostScriptName();
        var box = ((int)MathF.Floor(left), (int)MathF.Floor(bottom), (int)MathF.Ceiling(right), (int)MathF.Ceiling(top));
        int descriptor = file.Allocate(), toUnicode = file.Allocate();
        var d = new PdfBytes();
        d.Open().Key("Type").Name("Font").Key("Subtype").Name("Type3").Key("Name").Name(ResourceName)
            .Key("FontBBox").OpenArray().Int(box.Item1).Int(box.Item2).Int(box.Item3).Int(box.Item4).CloseArray()
            .Key("FontMatrix").OpenArray().Reals(0.001f, 0, 0, 0.001f, 0, 0).CloseArray()
            .Key("CharProcs").Open();
        for (var i = 0; i < procedures.Length; i++) d.Line().Name(GlyphName(i + 1)).Ref(procedures[i]);
        d.Close().Key("Encoding").Open().Key("Type").Name("Encoding").Key("Differences").OpenArray().Int(1);
        for (var i = 0; i < procedures.Length; i++) d.Name(GlyphName(i + 1));
        d.CloseArray().Close()
            .Key("FirstChar").Int(1).Key("LastChar").Int(Codes.Count).Key("Widths").OpenArray();
        for (var code = 1; code <= Codes.Count; code++) d.Real(Width((ushort)code));
        d.CloseArray()
            .Key("FontDescriptor").Ref(descriptor)
            .Key("Resources").Open().Close()
            .Key("ToUnicode").Ref(toUnicode).Close();
        file.WriteObject(ObjectNumber, d);
        WriteDescriptor(file, descriptor, name, box, program: null);
        file.WriteStream(toUnicode, new PdfBytes(), ToUnicode(codeBytes: 1));

        static string GlyphName(int code) => "g" + code.ToString(CultureInfo.InvariantCulture);
    }
}
