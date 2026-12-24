using System.Globalization;
using System.Text;
using Cis.Interop.Windows;
using Cis.Testing;
using Cis.Text;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Printing without its dialog: documents sent to Microsoft Print to PDF, whose output is read back (only that printer,
/// never the default one, which may be real), where each page lands on the paper, and which pages a choice prints.
/// </summary>
public sealed class PrintingTests
{
    [Fact]
    public void A_document_prints_each_page_on_the_paper_the_job_ending_as_it_told()
    {
        var paper = PdfPrinterPaper();
        var (result, output, told) = WinPrint.PrintToMemory(new PrintRequest { Document = CisDocument() }, "Cis printing test");
        Assert.Equal(PrintResult.Printed, result);
        Assert.Equal(Printing.PrintDocumentPackageCompletion_Completed, told);
        Assert.True(output.AsSpan().StartsWith("%PDF-"u8), "Microsoft Print to PDF wrote a PDF");
        var pages = WinPrint.PageSizesOf(output);
        Assert.NotNull(pages);
        // The second page, wider than it is tall, is turned onto the same paper rather than the paper turned.
        Assert.Equal(2, pages.Count);
        foreach (var page in pages)
        {
            Assert.Equal(paper.Size.Width, page.Width, 1f);
            Assert.Equal(paper.Size.Height, page.Height, 1f);
        }
    }

    [Fact]
    public void Text_in_a_font_the_system_has_stays_text()
    {
        PdfPrinterPaper();
        var (result, output, _) = WinPrint.PrintToMemory(new PrintRequest { Document = HelveticaDocument() }, "Cis printing test");
        Assert.Equal(PrintResult.Printed, result);
        // The printer embeds the font it was drawn in, rather than drawing the glyphs' outlines.
        Assert.Contains("/FontFile2", Encoding.Latin1.GetString(output), StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_the_system_cant_read_fails_before_any_job()
    {
        var (result, output, told) = WinPrint.PrintToMemory(new PrintRequest { Document = "%PDF-1.7\nnot a document"u8.ToArray() }, "Cis printing test");
        Assert.Equal(PrintOutcome.Failed, result.Outcome);
        Assert.Equal("The document isn't a PDF this system can read.", result.Reason);
        Assert.Empty(output);
        Assert.Null(told);
    }

    [Fact]
    public void Printers_are_listed_and_settings_ask_for_copies_and_sides_as_the_driver_takes_them()
    {
        PdfPrinterPaper();
        var printer = Assert.Single(WinPrinters.List(), printer => printer.Id == WinPrint.PdfPrinter);
        Assert.Equal((WinPrint.PdfPrinter, false), (printer.Name, printer.CanPrintBothSides));

        var request = new PrintRequest { Document = CisDocument(), Orientation = PrintOrientation.Landscape };
        var (choice, failure) = WinPrinters.ChoiceOf(request, new PrintJobOptions { PrinterId = WinPrint.PdfPrinter, Copies = 1, Sides = PrintSides.LongEdge });
        Assert.Null(failure);
        Assert.Equal(WinPrint.PdfPrinter, choice!.Printer);
        Assert.Equal(Printing.DMORIENT_LANDSCAPE, BitConverter.ToInt16(choice.DevMode!, Printing.DevModeOrientationOffset));
        Assert.Equal(1, BitConverter.ToInt16(choice.DevMode!, Printing.DevModeCopiesOffset));

        // The job on the paper turned, where automatic turns the pages.
        var (result, output, _) = WinPrint.PrintToMemory(request, "Cis printing test", choice.DevMode);
        Assert.Equal(PrintResult.Printed, result);
        Assert.All(WinPrint.PageSizesOf(output)!, page => Assert.True(page.Width > page.Height));

        (choice, failure) = WinPrinters.ChoiceOf(request, new PrintJobOptions { PrinterId = "No such printer" });
        Assert.Null(choice);
        Assert.Equal("There is no printer No such printer.", failure);
    }

    [Fact]
    public void A_page_is_as_large_as_the_area_holds_and_centered()
    {
        var area = new D2D1RectF { Left = 10, Top = 20, Right = 210, Bottom = 420 };
        // 100 × 100 in 200 × 400: twice as large, centered vertically.
        var m = WinPrint.Placement(100, 100, area, mayTurn: true);
        Assert.Equal((2f, 0f, 0f, 2f), (m.M11, m.M12, m.M21, m.M22));
        Assert.Equal((10f, 120f), (m.Dx, m.Dy));
    }

    [Fact]
    public void A_wide_page_is_turned_with_its_top_to_the_left_where_it_fits_larger_so()
    {
        var area = new D2D1RectF { Left = 0, Top = 0, Right = 200, Bottom = 400 };
        // 400 × 200 upright would be half size; turned, it fills the area.
        var m = WinPrint.Placement(400, 200, area, mayTurn: true);
        static (float X, float Y) Map(D2D1Matrix3x2 m, float x, float y) => ((x * m.M11) + (y * m.M21) + m.Dx, (x * m.M12) + (y * m.M22) + m.Dy);
        Assert.Equal((0f, 400f), Map(m, 0, 0)); // The page's top-left at the area's bottom-left.
        Assert.Equal((0f, 0f), Map(m, 400, 0)); // Its top-right at the area's top-left: its top along the left.
        Assert.Equal((200f, 0f), Map(m, 400, 200));
        // Not turned where the orientation was asked for: the paper is turned instead.
        var upright = WinPrint.Placement(400, 200, area, mayTurn: false);
        Assert.Equal((0.5f, 0f, 0f, 0.5f), (upright.M11, upright.M12, upright.M21, upright.M22));
        Assert.Equal((0f, 150f), (upright.Dx, upright.Dy));
    }

    [Fact]
    public void A_page_as_large_either_way_stays_upright()
    {
        var area = new D2D1RectF { Left = 0, Top = 0, Right = 300, Bottom = 300 };
        var m = WinPrint.Placement(200, 100, area, mayTurn: true);
        Assert.Equal((1.5f, 0f), (m.M11, m.M12));
    }

    [Fact]
    public void The_pages_printed_are_those_chosen_within_the_document_in_order()
    {
        Assert.Equal([0, 1, 2, 3], WinPrint.PagesOf(null, 4));
        Assert.Equal([1, 2, 0], WinPrint.PagesOf([(1, 2), (0, 0)], 4));
        Assert.Equal([2, 3], WinPrint.PagesOf([(2, 9)], 4));
        // The dialog's range is numbered from 1, given backwards as forwards.
        Assert.Equal((0, 2), WinPrint.RangeOf(1, 3));
        Assert.Equal((4, 4), WinPrint.RangeOf(5, 5));
        Assert.Equal((5, 7), WinPrint.RangeOf(8, 6));
    }

    [Theory]
    [InlineData(PrintOrientation.Landscape)]
    [InlineData(PrintOrientation.Portrait)]
    public unsafe void The_dialog_starts_with_the_printers_settings_turned_as_asked(PrintOrientation orientation)
    {
        PdfPrinterPaper();
        var (devMode, devNames) = WinPrint.Preset(WinPrint.PdfPrinter, orientation);
        try
        {
            Assert.NotEqual(0, devMode);
            Assert.NotEqual(0, devNames);
            var settings = (byte*)Kernel32.GlobalLock(devMode);
            var fields = *(uint*)(settings + Printing.DevModeFieldsOffset);
            var turned = *(short*)(settings + Printing.DevModeOrientationOffset);
            var device = new string((char*)settings);
            _ = Kernel32.GlobalUnlock(devMode);
            Assert.NotEqual(0u, fields & Printing.DM_ORIENTATION);
            Assert.Equal(orientation == PrintOrientation.Landscape ? Printing.DMORIENT_LANDSCAPE : Printing.DMORIENT_PORTRAIT, turned);
            Assert.Equal(WinPrint.PdfPrinter, device);
            // The names the dialog starts with: the driver, then the printer.
            var names = (char*)Kernel32.GlobalLock(devNames);
            var (driver, printer) = (new string(names + names[0]), new string(names + names[1]));
            _ = Kernel32.GlobalUnlock(devNames);
            Assert.Equal(("winspool", WinPrint.PdfPrinter), (driver, printer));
        }
        finally
        {
            if (devMode != 0) _ = Kernel32.GlobalFree(devMode);
            if (devNames != 0) _ = Kernel32.GlobalFree(devNames);
        }
    }

    /// <summary>Microsoft Print to PDF's paper, or the test skipped where it was removed.</summary>
    private static WinPrint.Paper PdfPrinterPaper()
    {
        if (WinPrint.Paper.Of(WinPrint.PdfPrinter, null) is { } paper) return paper;
        Assert.Skip("Microsoft Print to PDF isn't installed: these tests print to no other printer.");
        return default;
    }

    /// <summary>A document <c>Cis.Pdf</c> writes: a page taller than it is wide, then one wider, each with text and a frame.</summary>
    private static byte[] CisDocument()
    {
        var library = new FontLibrary(new NotoSans());
        using var stream = new MemoryStream();
        var writer = new Pdf.PdfWriter(stream);
        foreach (var size in new[] { new Size(400, 500), new Size(600, 300) })
        {
            var layout = new TextLayout(library) { MaxWidth = size.Width - 32 };
            layout.SetText($"Printed by Cis: a page of {size.Width} by {size.Height}.", new TextStyle(FontDescription.Default, 18, ""));
            writer.AddPage(TestScenes.Record(ctx =>
            {
                ctx.DrawBorder(new Rect(4, 4, size.Width - 8, size.Height - 8), 2, Colors.Black);
                layout.Draw(ctx, new Point(16, 16), Colors.Black);
            }, Colors.White), size);
        }
        writer.Finish();
        return stream.ToArray();
    }

    /// <summary>A page of text in Helvetica, which the PDF names without embedding: the system draws it in its own font.</summary>
    private static byte[] HelveticaDocument()
    {
        const string Content = "BT /F1 24 Tf 72 700 Td (Printed in a font the system has) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {Content.Length} >>\nstream\n{Content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    /// <summary>The repository's Noto Sans, alone.</summary>
    private sealed class NotoSans : IFontSource
    {
        private readonly FontLocation _sans = new(TestFonts.Font("NotoSans-Subset.ttf"), FontFile.Load(TestFonts.Font("NotoSans-Subset.ttf")).Faces[0].PostScriptName, "Noto Sans");

        public IReadOnlyList<FontLocation> GetFamily(string familyName) => [_sans];

        public IReadOnlyList<string> GetFamilyNames() => ["Noto Sans"];

        public FontLocation? GetDefault() => _sans;

        public IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language) => [];
    }
}
