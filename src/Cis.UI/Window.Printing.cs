using Cis.Graphics;
using Cis.Platform;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

public partial class Window
{
    /// <summary>
    /// A window on no view, which lays out and draws pages (<see cref="PrintPages"/>): its elements set their text in
    /// <paramref name="fonts"/>, the window's that prints, and draw in <paramref name="theme"/>, at a scale of 1. It never
    /// opens: nothing about it reaches a platform, and it has no frames or input. Its dispatcher is the printing window's
    /// <paramref name="dispatcher"/>, so what its elements time (a calendar's midnight) runs on the UI thread, until the
    /// pages are drawn and its elements disposed.
    /// </summary>
    internal Window(FontLibrary fonts, Theme theme, Dispatcher dispatcher)
        : this()
    {
        _fonts = fonts;
        _dispatcher = dispatcher;
        _themeFollowsSystem = false;
        _theme.Value = theme;
        _metrics = new ViewMetrics(Size.Zero, 1, Thickness.Zero, Thickness.Zero);
        IsOffScreen = true;
    }

    /// <summary>Whether the window lays out and draws pages, on no view (see <see cref="PrintPages"/>).</summary>
    internal bool IsOffScreen { get; }

    // Whether a print's PDF is being written, before its panel comes up: another print waits for that one to be answered.
    private bool _preparingPrint;

    /// <summary>
    /// Whether the window can print (<see cref="PrintAsync(PrintDocument)"/>): it is open, on a system that prints. Exporting a PDF
    /// (<see cref="ExportPdfAsync"/>) needs no printing.
    /// </summary>
    public bool SupportsPrinting => _view?.SupportsPrinting ?? false;

    /// <summary>
    /// Writes <paramref name="document"/> as a PDF to <paramref name="stream"/>: its pages are laid out and drawn here, on
    /// the UI thread, and written (fonts embedded, compressed) on another, into the stream; the task completes on the UI
    /// thread once it is written. The stream is written from that other thread and left open.
    /// </summary>
    /// <exception cref="ArgumentException">The stream can't be written, or the document has no room on its paper.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open: its fonts set the text.</exception>
    public Task ExportPdfAsync(Stream stream, PrintDocument document)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(document);
        if (!stream.CanWrite) throw new ArgumentException("A PDF is written to a stream that can be written.", nameof(stream));
        var dispatcher = OpenDispatcher();
        return WriteAsync(dispatcher, PrintPages.Make(this, document), stream);

        static async Task WriteAsync(Dispatcher dispatcher, PrintPages pages, Stream stream)
        {
            await dispatcher.Complete(Task.Run(() => pages.Write(stream)));
        }
    }

    /// <summary>
    /// Prints <paramref name="document"/> with the system's print panel, attached to the window: its pages are made into
    /// a PDF (as <see cref="ExportPdfAsync"/> makes them), which the panel shows and prints, each page scaled to the
    /// paper the user picks, or the document made again for it (<see cref="PrintDocument.PaperSize"/>). Nothing is printed unless the user prints in the panel. Call it in answer to the user.
    /// </summary>
    /// <returns>
    /// What came of it, on the UI thread: printed, cancelled (the user cancelled, or the window closed before the panel
    /// was up or while it was), or failed (the system can't print, <see cref="SupportsPrinting"/>, or the panel failed).
    /// The task fails if another of the window's dialogs came up while the PDF was being written.
    /// </returns>
    /// <exception cref="ArgumentException">The document has no room on its paper.</exception>
    /// <exception cref="InvalidOperationException">
    /// The window isn't open, one of its dialogs is up (<see cref="IsDialogUp"/>), or another print's PDF is being written.
    /// </exception>
    public Task<PrintResult> PrintAsync(PrintDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var dispatcher = OpenDispatcher();
        if (IsDialogUp) throw new InvalidOperationException("A dialog of the window (a file dialog, an alert or the print panel) is up already.");
        if (_preparingPrint) throw new InvalidOperationException("The window is printing already: its panel is about to come up.");
        if (!SupportsPrinting) return Task.FromResult(PrintResult.Failed("This system can't print."));
        var title = document.Title ?? Title;
        return PrintPagesAsync(dispatcher, document, PrintPages.Make(this, document), title.Length > 0 ? title : null);
    }

    /// <summary>Whether the window can print without the system's dialog (<see cref="PrintAsync(PrintDocument, PrintJobOptions)"/>): it is open, and the system lets an app.</summary>
    public bool SupportsPrintingDirectly => _view is not null && _platform?.Printers is not null;

    /// <summary>
    /// Prints <paramref name="document"/> on a printer without asking the user: for labels, receipts and tickets, whose
    /// printer they chose in the app once (<see cref="Application.GetPrintersAsync"/>). What a user prints now and then goes
    /// through the system's panel (<see cref="PrintAsync(PrintDocument)"/>), where they see where it goes and can stop it.
    /// </summary>
    /// <param name="document">What to print; its pages are scaled to the printer's paper.</param>
    /// <param name="options">On which printer, how many copies and on which sides.</param>
    /// <returns>
    /// What came of it, on the UI thread: printed once the job is in the printer's queue, or failed: there is no such
    /// printer, its queue takes no jobs, or the system leaves printing to its dialog (<see cref="SupportsPrintingDirectly"/>).
    /// The window closing meanwhile stops nothing.
    /// </returns>
    /// <exception cref="ArgumentException">The document has no room on its paper, or the options can't be printed.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open.</exception>
    public Task<PrintResult> PrintAsync(PrintDocument document, PrintJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var dispatcher = OpenDispatcher();
        if (_platform?.Printers is not { } printers) return Task.FromResult(PrintResult.Failed("This system prints only through its dialog."));
        var title = document.Title ?? Title;
        return PrintDirectlyAsync(PrintPages.Make(this, document));

        async Task<PrintResult> PrintDirectlyAsync(PrintPages pages)
        {
            var pdf = await PdfAsync(dispatcher, pages);
            return await printers.PrintAsync(new PrintRequest { Document = pdf, Title = title.Length > 0 ? title : null, Orientation = document.Orientation }, options);
        }
    }

    private async Task<PrintResult> PrintPagesAsync(Dispatcher dispatcher, PrintDocument document, PrintPages pages, string? title)
    {
        byte[] pdf;
        _preparingPrint = true;
        try
        {
            pdf = await PdfAsync(dispatcher, pages);
        }
        finally
        {
            _preparingPrint = false;
        }
        // The window closed while the PDF was written: there is no one to ask any more.
        if (_view is not { } view) return PrintResult.Cancelled;
        return await view.PrintAsync(new PrintRequest { Document = pdf, Title = title, Orientation = document.Orientation, DocumentFor = MadeForAsync });

        async Task<ReadOnlyMemory<byte>> MadeForAsync(Size paper)
        {
            // A desktop says the paper in millimeters, so the same paper is within a point; closed meanwhile, the window
            // makes no pages, and the job the user asked for goes on with those made.
            var same = MathF.Abs(paper.Width - document.PaperSize.Width) < 1 && MathF.Abs(paper.Height - document.PaperSize.Height) < 1;
            return same || _view is null ? pdf : await PdfAsync(dispatcher, PrintPages.Make(this, document, paper));
        }
    }

    private static Task<byte[]> PdfAsync(Dispatcher dispatcher, PrintPages pages) => dispatcher.Complete(Task.Run(() =>
    {
        using var memory = new MemoryStream();
        pages.Write(memory);
        return memory.ToArray();
    }));

    private Dispatcher OpenDispatcher() =>
        _view is null || _dispatcher is not { } dispatcher
            ? throw new InvalidOperationException("The window isn't open: its pages are set in its fonts.")
            : dispatcher;

    /// <summary>Lays the off-screen window's content out at <paramref name="width"/>, as tall as it wants.</summary>
    internal void LayOutOffScreen(float width)
    {
        if (_content is not { } content) return;
        for (var pass = 0; pass < MaxLayoutPasses; pass++)
        {
            content.Measure(new Size(width, float.PositiveInfinity));
            content.Arrange(new Rect(0, 0, width, content.DesiredSize.Height));
            // Layout that keeps invalidating itself is drawn as it is, as a window's frame draws it.
            if (!IsLayoutDirty) return;
        }
    }

    /// <summary>
    /// Draws a page of the off-screen window into <paramref name="target"/>: each of <paramref name="pieces"/> (an element
    /// of its content and its subtree) where the piece says, on white paper of <paramref name="paper"/>.
    /// </summary>
    internal void ComposeOffScreen(Scene target, Size paper, ReadOnlySpan<PagePiece> pieces)
    {
        var page = new Rect(0, 0, paper.Width, paper.Height);
        _main.Begin(++_frameNumber, 1, Colors.White);
        foreach (var piece in pieces)
        {
            if (piece.Clip is { } clip) _main.Context.PushClip(clip);
            _ = _main.Compose(piece.Element, piece.X, piece.Y, piece.Clip ?? page, 1);
            if (piece.Clip is not null) _main.Context.PopClip();
        }
        _ = _main.Finish(target, Colors.White);
        // Nothing here compares one page with the next, as frames are compared: what the page drew is let go.
        _main.Clear();
        Array.Clear(_animated, 0, _animatedCount);
        _animatedCount = 0;
    }
}

/// <summary>
/// An element drawn on a page (<see cref="Window.ComposeOffScreen"/>): its parent's top-left corner is at
/// (<paramref name="X"/>, <paramref name="Y"/>) on the page, and what it draws is cut to <paramref name="Clip"/>, if any.
/// </summary>
internal readonly record struct PagePiece(Element Element, float X, float Y, Rect? Clip);
