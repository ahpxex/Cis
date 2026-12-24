using System.Globalization;
using System.Text.RegularExpressions;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A window's documents, exported as PDF and printed through the panel the headless platform plays.</summary>
public sealed partial class PrintingTests
{
    [Fact]
    public void A_blocks_elements_flow_down_pages_of_its_paper_breaking_between_them()
    {
        using var ui = new UIHarness(new Window { Title = "Groceries", InitialSize = new Size(200, 150) });
        var document = new PrintDocument(() =>
        {
            for (var i = 0; i < 12; i++)
            {
                var item = i;
                Box(height: 100, content: () => Label($"Item {item}"));
            }
        })
        {
            PaperSize = PaperSizes.A5,
            Margins = new Thickness(36),
            Footer = page => () => Label($"Page {page.Number} of {page.Count}", horizontalAlignment: Alignment.Center),
        };

        var pdf = PdfStructure.Read(Export(ui, document));

        // Five rows of 100 points fit in the 523 points between the margins of A5.
        var pages = pdf.Pages();
        Assert.Equal(3, pages.Count);
        foreach (var page in pages) Assert.Equal((419.53f, 595.28f), MediaBox(pdf, page));
        Assert.Equal(
        [
            "Item 0\nItem 1\nItem 2\nItem 3\nItem 4\nPage 1 of 3",
            "Item 5\nItem 6\nItem 7\nItem 8\nItem 9\nPage 2 of 3",
            "Item 10\nItem 11\nPage 3 of 3",
        ], pdf.PageTexts());
        // The window's title is the document's.
        Assert.Contains(pdf.Objects.Values, o => o.Contains("/Title (Groceries)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_document_prints_on_the_printer_chosen_without_a_panel()
    {
        using var ui = new UIHarness(new Window { Title = "Labels", InitialSize = new Size(200, 150) });
        var document = new PrintDocument(() => Label("Emma")) { PaperSize = PaperSizes.A5 };
        var options = new PrintJobOptions { PrinterId = "labels", Copies = 2 };
        Assert.True(ui.Window.SupportsPrintingDirectly);
        ui.Platform.Printers!.Install(new Printer("labels", "Label printer", IsDefault: false, CanPrintBothSides: false));

        var printed = ui.Platform.RunAsApp(() => ui.Window.PrintAsync(document, options));
        ui.Platform.RunUntil(printed);
        Assert.Equal(PrintResult.Printed, await printed);
        Assert.Null(ui.View.PrintRequest);
        var job = Assert.Single(ui.Platform.Printers.Jobs);
        Assert.Equal(("labels", "Labels", PrintOrientation.Portrait), (job.Printer.Id, job.Request.Title, job.Request.Orientation));
        Assert.Same(options, job.Options);
        Assert.Equal(["Emma"], PdfStructure.Read(job.Request.Document.ToArray()).PageTexts());
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = ui.Window.PrintAsync(document, options with { Copies = 0 }); });

        using var dialogOnly = new UIHarness(new Window { InitialSize = new Size(200, 150) }, new HeadlessOptions { HasPrinters = false });
        Assert.False(dialogOnly.Window.SupportsPrintingDirectly);
        Assert.Equal(PrintOutcome.Failed, (await dialogOnly.Window.PrintAsync(document, options)).Outcome);
    }

    [Fact]
    public void An_element_taller_than_a_page_is_cut_across_pages_and_what_follows_goes_on_after_it()
    {
        using var ui = new UIHarness();
        var document = new PrintDocument(() =>
        {
            Label("Before");
            StackPanel(content: () =>
            {
                Label("Start");
                Box(height: 1200);
                Label("End");
            });
            Label("After");
        })
        {
            PaperSize = PaperSizes.A5,
            Margins = new Thickness(36),
            Title = "Long",
        };

        var pdf = PdfStructure.Read(Export(ui, document));

        // The tall element starts a page of its own, and each page shows only the part of it in its margins.
        Assert.Equal(["Before", "Start", "", "End\nAfter"], pdf.PageTexts());
        Assert.Contains(pdf.Objects.Values, o => o.Contains("/Title (Long)", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_to_show_is_one_blank_page_and_the_block_is_let_go_of_once_written()
    {
        using var ui = new UIHarness();
        var cleaned = false;
        var document = new PrintDocument(() => OnCleanup(() => cleaned = true)) { PaperSize = PaperSizes.Letter };

        var pdf = PdfStructure.Read(Export(ui, document));

        var page = Assert.Single(pdf.Pages());
        Assert.Equal((612f, 792f), MediaBox(pdf, page));
        Assert.Equal([""], pdf.PageTexts());
        Assert.True(cleaned);
    }

    [Fact]
    public void The_pages_show_the_state_when_they_were_asked_for_whatever_changes_while_they_are_written()
    {
        using var ui = new UIHarness();
        var title = new Signal<string>("Groceries");
        var items = new ReactiveList<string>(["Milk", "Eggs"]);
        var document = new PrintDocument(() =>
        {
            Label(title);
            For(items, item => Label(item));
        });

        using var stream = new MemoryStream();
        Task? export = null;
        ui.Window.Dispatcher.Post(() =>
        {
            export = ui.Window.ExportPdfAsync(stream, document);
            // The app goes on while the PDF is written.
            title.Value = "Errands";
            items.RemoveAt(0);
            items.Add("Bread");
        });
        ui.Platform.RunUntil(() => export is { IsCompleted: true });
        Assert.True(export!.IsCompletedSuccessfully);

        Assert.Equal(["Groceries\nMilk\nEggs"], PdfStructure.Read(stream.ToArray()).PageTexts());
        ui.Frames();
    }

    [Fact]
    public void Pages_the_app_draws_come_one_after_another_while_it_says_another_follows()
    {
        using var ui = new UIHarness();
        var asked = new List<(int Page, Size Size)>();
        var document = new PrintDocument((page, context, size) =>
        {
            asked.Add((page, size));
            context.FillRectangle(new Rect(72, 72, size.Width - 144, 100), Colors.Blue);
            return page < 2;
        })
        { PaperSize = new Size(792, 612) };

        var pdf = PdfStructure.Read(Export(ui, document));

        Assert.Equal([(0, new Size(792, 612)), (1, new Size(792, 612)), (2, new Size(792, 612))], asked);
        Assert.Equal(3, pdf.Pages().Count);
        Assert.All(pdf.Pages(), page => Assert.Equal((792f, 612f), MediaBox(pdf, page)));
        Assert.Equal(PrintOrientation.Landscape, document.Orientation);

        // One that never says it is done stops.
        var endless = new PrintDocument((_, _, _) => true);
        Assert.Throws<InvalidOperationException>(() => { _ = ui.Window.ExportPdfAsync(new MemoryStream(), endless); });
    }

    [Fact]
    public void Printing_shows_the_panel_with_the_documents_pdf_and_tells_what_the_user_did()
    {
        using var ui = new UIHarness(new Window { Title = "Groceries", InitialSize = new Size(200, 150) });
        var document = new PrintDocument(() => Label("Milk")) { PaperSize = PaperSizes.A4 };
        Assert.True(ui.Window.SupportsPrinting);

        var printed = Print(ui, document);
        var request = ui.View.PrintRequest!;
        Assert.Equal("Groceries", request.Title);
        Assert.Equal(PrintOrientation.Portrait, request.Orientation);
        var pdf = PdfStructure.Read(request.Document.ToArray());
        Assert.Equal(["Milk"], pdf.PageTexts());
        Assert.True(ui.Window.IsDialogUp);
        Assert.False(ui.Window.HasFocus);
        // One dialog at a time.
        Assert.Throws<InvalidOperationException>(() => { _ = ui.Window.PrintAsync(document); });
        ui.View.AnswerPrint();
        ui.Platform.RunUntil(() => printed.Result is not null);
        Assert.Equal(PrintResult.Printed, printed.Result);
        Assert.False(ui.Window.IsDialogUp);
        Assert.True(ui.Window.HasFocus);

        var cancelled = Print(ui, new PrintDocument(() => Label("Eggs")) { Title = "Eggs", PaperSize = new Size(842, 595) });
        Assert.Equal("Eggs", ui.View.PrintRequest!.Title);
        Assert.Equal(PrintOrientation.Landscape, ui.View.PrintRequest.Orientation);
        ui.View.CancelPrint();
        ui.Platform.RunUntil(() => cancelled.Result is not null);
        Assert.Equal(PrintResult.Cancelled, cancelled.Result);
    }

    [Fact]
    public void A_printed_document_is_made_again_for_other_paper_and_kept_for_its_own()
    {
        using var ui = new UIHarness();
        // Each row half of A4's height inside the margins: two a page upright, one on its side.
        var document = new PrintDocument(() =>
        {
            for (var i = 0; i < 4; i++) Label("Milk", height: 360);
        })
        {
            PaperSize = PaperSizes.A4,
        };
        var printed = Print(ui, document);
        var request = ui.View.PrintRequest!;
        Assert.Equal(2, PdfStructure.Read(request.Document.ToArray()).Pages().Count);

        // The same paper, said in millimeters: what the panel showed.
        var same = Make(new Size(595.2f, 841.9f));
        Assert.Equal(request.Document, same);
        var turned = Make(new Size(842, 595));
        var pdf = PdfStructure.Read(turned.ToArray());
        Assert.Equal(4, pdf.Pages().Count);
        Assert.All(pdf.Pages(), page => Assert.Equal((842f, 595f), MediaBox(pdf, page)));

        Assert.IsType<ArgumentException>(request.DocumentFor!(new Size(100, 100)).Exception!.InnerException);
        ui.View.AnswerPrint();
        ui.Platform.RunUntil(() => printed.Result is not null);

        ReadOnlyMemory<byte> Make(Size paper)
        {
            ReadOnlyMemory<byte> made = default;
            ui.Platform.RunAsApp(() => ui.Platform.Dispatcher.Observe(MakeAsync()));
            ui.Platform.RunUntil(() => !made.IsEmpty);
            return made;

            async Task MakeAsync() => made = await request!.DocumentFor!(paper);
        }
    }

    [Fact]
    public void A_print_whose_pdf_is_being_written_refuses_another()
    {
        using var ui = new UIHarness();
        var document = new PrintDocument(() => Label("Milk"));
        Exception? second = null;
        var first = new Printing();
        ui.Window.Dispatcher.Post(() =>
        {
            _ = first.Run(ui.Window, document);
            second = Record.Exception(() => { _ = ui.Window.PrintAsync(document); });
        });
        ui.Platform.RunUntil(() => ui.View.PrintRequest is not null);
        Assert.IsType<InvalidOperationException>(second);
        ui.View.CancelPrint();
        ui.Platform.RunUntil(() => first.Result is not null);
        Assert.Equal(PrintResult.Cancelled, first.Result);
    }

    [Fact]
    public void Closing_the_window_with_the_panel_up_cancels_the_print()
    {
        using var ui = new UIHarness();
        var printed = Print(ui, new PrintDocument(() => Label("Milk")));
        ui.Window.Close();
        ui.Platform.RunUntil(() => printed.Result is not null);
        Assert.Equal(PrintResult.Cancelled, printed.Result);
    }

    [Fact]
    public void Where_the_system_cant_print_printing_fails_without_a_panel_and_exporting_still_works()
    {
        using var ui = new UIHarness(options: new HeadlessOptions { SupportsPrinting = false });
        var document = new PrintDocument(() => Label("Milk"));
        Assert.False(ui.Window.SupportsPrinting);
        var printed = new Printing();
        ui.Window.Dispatcher.Post(() => _ = printed.Run(ui.Window, document));
        ui.Platform.RunUntil(() => printed.Result is not null);
        Assert.Equal(PrintOutcome.Failed, printed.Result!.Value.Outcome);
        Assert.NotNull(printed.Result.Value.Reason);
        Assert.Null(ui.View.PrintRequest);
        Assert.Equal(["Milk"], PdfStructure.Read(Export(ui, document)).PageTexts());
    }

    [Fact]
    public void A_window_that_isnt_open_has_nothing_to_set_pages_in_and_a_document_needs_room_on_its_paper()
    {
        var document = new PrintDocument(() => Label("Milk"));
        var closed = new Window();
        Assert.False(closed.SupportsPrinting);
        Assert.Throws<InvalidOperationException>(() => { _ = closed.PrintAsync(document); });
        Assert.Throws<InvalidOperationException>(() => { _ = closed.ExportPdfAsync(new MemoryStream(), document); });

        using var ui = new UIHarness();
        Assert.Throws<ArgumentException>(() => { _ = ui.Window.ExportPdfAsync(new MemoryStream(), new PrintDocument(() => { }) { Margins = new Thickness(400) }); });
        Assert.Throws<ArgumentException>(() => { _ = ui.Window.ExportPdfAsync(new MemoryStream(), new PrintDocument(() => { }) { PaperSize = new Size(0, 100) }); });
        Assert.Throws<ArgumentException>(() => { _ = ui.Window.ExportPdfAsync(new MemoryStream([], writable: false), document); });
        Assert.Null(ui.View.PrintRequest);
    }

    /// <summary>Exports <paramref name="document"/> from the window, as the app would, and waits for the PDF.</summary>
    private static byte[] Export(UIHarness ui, PrintDocument document)
    {
        using var stream = new MemoryStream();
        Task? export = null;
        ui.Window.Dispatcher.Post(() => export = ui.Window.ExportPdfAsync(stream, document));
        ui.Platform.RunUntil(() => export is { IsCompleted: true });
        if (export!.Exception is { } failed) throw failed.InnerException!;
        return stream.ToArray();
    }

    /// <summary>Prints <paramref name="document"/> from the window, as the app would, and waits for the panel.</summary>
    private static Printing Print(UIHarness ui, PrintDocument document)
    {
        var printing = new Printing();
        ui.Window.Dispatcher.Post(() => _ = printing.Run(ui.Window, document));
        ui.Platform.RunUntil(() => ui.View.PrintRequest is not null);
        return printing;
    }

    /// <summary>A print the app started, and what came of it once it has.</summary>
    private sealed class Printing
    {
        public PrintResult? Result { get; private set; }

        public async Task Run(Window window, PrintDocument document) => Result = await window.PrintAsync(document);
    }

    private static (float Width, float Height) MediaBox(PdfStructure pdf, int page)
    {
        var box = MediaBoxPattern().Match(pdf.Objects[page]);
        Assert.True(box.Success, $"Page {page} has a media box: {pdf.Objects[page]}");
        // Written to two decimals.
        return (Round(box.Groups[1].Value), Round(box.Groups[2].Value));

        static float Round(string value) => MathF.Round(float.Parse(value, CultureInfo.InvariantCulture), 2);
    }

    [GeneratedRegex(@"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]")]
    private static partial Regex MediaBoxPattern();
}
