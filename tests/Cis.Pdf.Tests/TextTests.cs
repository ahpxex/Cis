using System.Numerics;
using System.Runtime.Versioning;
using System.Text;
using Cis.Graphics;
using Cis.Testing;
using Cis.Text;

namespace Cis.Pdf.Tests;

/// <summary>
/// Text stays text: what a reader copies from the page and finds in it is the text that was set, in every script, and
/// its glyphs look as the renderers draw them.
/// </summary>
[SupportedOSPlatform("macos")]
public class TextTests
{
    /// <summary>Latin with ligatures and a combining accent, CJK, Arabic and Hebrew (right to left), and emoji.</summary>
    private static readonly string[] s_lines =
    [
        "Office affine fluffy.",
        "Hello world, 汉字排版测试.",
        "العربية جميلة",
        "שלום עולם",
        "Emoji 😀 and 🎉 too.",
        "Café au lait",
    ];

    private static byte[] Document() => Pdfs.Write(Layouts.Page(string.Join('\n', s_lines), new Size(400, 220)), new Size(400, 220));

    [Fact]
    public void A_page_reads_back_as_the_text_that_was_set()
    {
        Pdfs.RequireQuartz();
        var text = Assert.Single(Quartz.PageTexts(Document()));
        // PDFKit gives accented letters composed; the comparison doesn't depend on it.
        Assert.Equal(string.Join('\n', s_lines).Normalize(NormalizationForm.FormC), text.Normalize(NormalizationForm.FormC));
    }

    [Theory]
    [InlineData("Office")]
    [InlineData("affine")]
    [InlineData("fluffy")]
    [InlineData("汉字排版")]
    [InlineData("العربية")]
    [InlineData("جميلة")]
    [InlineData("שלום")]
    [InlineData("😀")]
    [InlineData("🎉")]
    [InlineData("Caf")]
    public void Each_word_is_found(string word)
    {
        Pdfs.RequireQuartz();
        Assert.Equal(1, Quartz.Find(Document(), word));
    }

    /// <summary>poppler's pdftotext, an independent reader, gets the same text, where it is installed.</summary>
    [Fact]
    public void Pdftotext_reads_the_same_text()
    {
        var pdftotext = Tools.Find("pdftotext");
        if (pdftotext is null) Assert.Skip("pdftotext isn't installed.");
        var directory = Directory.CreateTempSubdirectory("cis-pdf-text-").FullName;
        try
        {
            var path = System.IO.Path.Combine(directory, "text.pdf");
            File.WriteAllBytes(path, Document());
            var (exit, output) = Tools.Run(pdftotext, "-enc", "UTF-8", path, "-");
            Assert.Equal(0, exit);
            // It marks right-to-left lines with embedding controls, ends the page with a form feed, and leaves a blank
            // line where its own reading of the layout starts a new block of lines: the lines are the text's.
            var text = new string([.. output.Where(c => c is not ('‪' or '‫' or '‬' or '‭' or '‮' or '\f'))]);
            var lines = text.Split('\n').Where(l => l.Length > 0).Select(l => l.Normalize(NormalizationForm.FormC));
            Assert.Equal(s_lines.Select(l => l.Normalize(NormalizationForm.FormC)), lines);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Each_page_has_its_own_text()
    {
        Pdfs.RequireQuartz();
        using var stream = new MemoryStream();
        var writer = new PdfWriter(stream);
        writer.AddPage(Layouts.Page("First page", new Size(200, 60)), new Size(200, 60));
        // Characters the test's CJK font has; it is a subset.
        writer.AddPage(Layouts.Page("汉字排版", new Size(200, 60)), new Size(200, 60));
        writer.Finish();
        Assert.Equal(2, Quartz.PageCount(stream.ToArray()));
        Assert.Equal(["First page", "汉字排版"], Quartz.PageTexts(stream.ToArray()));
    }

    /// <summary>
    /// Glyphs whose contours overlap (variable fonts' heavy instances, TrueType and CFF2) look as their outlines filled
    /// with the nonzero rule, as the renderers fill them: CoreGraphics draws them as it fills the same paths, with no
    /// holes where contours cross, and not as it fills them with the even-odd rule.
    /// </summary>
    /// <remarks>
    /// No flat pixel may differ: a hole is a flat region. Edges may differ by what CoreGraphics' font scaler
    /// antialiases differently from its path fill, measured at 63 for the Latin glyphs it draws from the embedded CFF
    /// (the ones that don't overlap) and 0 for the overlapping ones, which are drawn as paths.
    /// </remarks>
    [Theory]
    [InlineData("cjk_black", "中文永国体", 8)]
    [InlineData("latin_black", "ABQ&@ÅØ$€8", 72)]
    public void Overlapping_contours_fill_as_their_outlines(string font, string text, int edge)
    {
        Pdfs.RequireQuartz();
        var face = font == "cjk_black" ? TextSamples.NotoSansCjkBlack : TextSamples.NotoSansBlack;
        var run = TextSamples.Run(face, 24, text);
        var size = new Size(260, 40);
        var asText = Pdfs.Write(TestScenes.Record(ctx => ctx.DrawGlyphRun(run, new Point(4, 30), Colors.Black), Colors.White), size);
        var glyphs = Pdfs.RenderQuartz(asText, size, 4);
        var nonZero = Pdfs.RenderQuartz(Pdfs.Write(Outlines(face, run, FillRule.NonZero), size), size, 4);
        var evenOdd = Pdfs.RenderQuartz(Pdfs.Write(Outlines(face, run, FillRule.EvenOdd), size), size, 4);
        var tolerance = new SnapshotTolerance(0, edge);
        var (flat, edges) = ImageComparison.Match(glyphs, nonZero, tolerance, withinPixel: false, Pdfs.OutputDirectory(), "overlaps_" + font);
        TestContext.Current.SendDiagnosticMessage($"{font}: flat {flat}, edge {edges}");
        // The glyphs do overlap, or the comparison shows nothing: filled even-odd, they have holes the text hasn't.
        Assert.True(ImageComparison.Compare(glyphs, evenOdd, tolerance, withinPixel: false).Mismatched > 0);
        // And it is still text.
        Assert.Equal(text, Assert.Single(Quartz.PageTexts(asText)));
    }

    /// <summary>The outlines of <paramref name="run"/>'s glyphs as paths filled with <paramref name="rule"/>.</summary>
    private static Scene Outlines(Typeface face, GlyphRun run, FillRule rule)
    {
        var scale = run.FontSize / face.UnitsPerEm;
        return TestScenes.Record(ctx =>
        {
            foreach (var glyph in run.Glyphs)
            {
                var outline = new PathBuilder().SetFillRule(rule);
                face.TryGetGlyphOutline(glyph.GlyphId, outline);
                using (ctx.PushTransform(new Matrix3x2(scale, 0, 0, -scale, 4 + glyph.X, 30))) ctx.FillPath(outline.Build(), Colors.Black);
            }
        }, Colors.White);
    }
}
