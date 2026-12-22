using Cis.Graphics;
using Cis.Pdf;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A document's pages, laid out and drawn (<see cref="Make"/>) on the UI thread, then written as a PDF
/// (<see cref="Write"/>) on any thread.
/// </summary>
/// <remarks>
/// A document built from a block is built into an off-screen <see cref="Window"/> of its own (the printing window's
/// fonts, the document's theme), laid out at the width inside the margins, broken into pages between the block's
/// elements, and each page drawn into a scene of its own by that window's own composer: the printing window's frames,
/// its damage and the scenes its renderer reads are never touched. Once drawn, the elements are disposed, there and
/// then: the pages show the state as it was when they were made, and nothing the app changes after (a binding running,
/// a row removed) reaches what is being written. The scenes keep what the elements drew: an element's display list and
/// glyph runs change only as it is drawn again into a window's next frame, which a disposed element never is.
/// </remarks>
internal sealed class PrintPages
{
    /// <summary>The most pages a document drawn by the app may have: a painter that never says it is done stops here.</summary>
    internal const int MaxPages = 10_000;

    private readonly List<Scene> _scenes = [];
    private readonly Size _paper;
    private readonly PdfDocumentInfo _info;

    private PrintPages(Size paper, PdfDocumentInfo info)
    {
        _paper = paper;
        _info = info;
    }

    /// <summary>The pages, drawn.</summary>
    public IReadOnlyList<Scene> Scenes => _scenes;

    /// <summary>
    /// Lays out and draws the pages of <paramref name="document"/>, for <paramref name="window"/>, on
    /// <paramref name="paper"/> (the document's own when null).
    /// </summary>
    /// <exception cref="ArgumentException">The document has no room on its paper.</exception>
    /// <exception cref="InvalidOperationException">The window isn't open, or a painter drew more than <see cref="MaxPages"/> pages.</exception>
    public static PrintPages Make(Window window, PrintDocument document, Size? paper = null)
    {
        var size = paper ?? document.PaperSize;
        document.Validate(size);
        var pages = new PrintPages(size, new PdfDocumentInfo
        {
            Title = document.Title ?? (window.Title.Length > 0 ? window.Title : null),
            Author = document.Author,
            Language = document.Language,
        });
        if (document.Painter is { } painter) pages.Paint(painter);
        else pages.Flow(window, document);
        return pages;
    }

    /// <summary>Writes the pages as a PDF to <paramref name="stream"/>, from any thread.</summary>
    public void Write(Stream stream)
    {
        var writer = new PdfWriter(stream, _info);
        foreach (var scene in _scenes) writer.AddPage(scene, _paper);
        writer.Finish();
    }

    private void Paint(PagePainter painter)
    {
        var more = true;
        for (var page = 0; more; page++)
        {
            if (page == MaxPages) throw new InvalidOperationException($"A document's painter drew {MaxPages} pages and still said another follows.");
            var context = new DrawingContext();
            more = painter(page, context, _paper);
            var scene = new Scene();
            context.FinishScene(scene, Colors.White);
            _scenes.Add(scene);
        }
    }

    private void Flow(Window window, PrintDocument document)
    {
        var theme = document.Theme ?? (window.Theme.ColorScheme == ColorScheme.Light ? window.Theme : Theme.Light);
        var host = new Window(window.Fonts, theme, window.Dispatcher);
        var owner = new Owner();
        var flow = new StackPanel { Spacing = document.Spacing };
        var footers = new StackPanel();
        var root = new StackPanel();
        root.Add(flow);
        root.Add(footers);
        host.Content = root;
        try
        {
            using (owner.Enter()) Builder.FillRoot(flow, document.Content!, host.ThemeSource, host);
            Compose(host, owner, flow, footers, document);
        }
        finally
        {
            // What the block made, and what it started (bindings, effects, timers), ends here.
            host.Content = null;
            root.Dispose();
            owner.Dispose();
        }
    }

    private void Compose(Window host, Owner owner, StackPanel flow, StackPanel footers, PrintDocument document)
    {
        var margins = document.Margins;
        var width = _paper.Width - margins.Left - margins.Right;
        var height = _paper.Height - margins.Top - margins.Bottom;
        host.LayOutOffScreen(width);

        var pages = Paginate(flow, height);
        if (document.Footer is { } footer)
        {
            for (var i = 0; i < pages.Count; i++)
            {
                var holder = new StackPanel();
                footers.Add(holder);
                using (owner.Enter()) Builder.FillRoot(holder, footer(new PageNumber(i + 1, pages.Count)), host.ThemeSource, host);
            }
            host.LayOutOffScreen(width);
        }

        var content = new Rect(margins.Left, margins.Top, width, height);
        var pieces = new List<PagePiece>();
        for (var i = 0; i < pages.Count; i++)
        {
            pieces.Clear();
            foreach (var (element, top, cut) in pages[i])
            {
                // The element's parent (the flow, which its bounds are in) placed so that the page's top in it is at the top margin.
                pieces.Add(new PagePiece(element, margins.Left, margins.Top - top, cut ? content : null));
            }
            if (document.Footer is not null)
            {
                // Centred in the bottom margin.
                var holder = footers.Children[i];
                var y = _paper.Height - margins.Bottom + ((margins.Bottom - holder.Bounds.Height) / 2);
                pieces.Add(new PagePiece(holder, margins.Left, y - holder.Bounds.Y, null));
            }
            var scene = new Scene();
            host.ComposeOffScreen(scene, _paper, [.. pieces]);
            _scenes.Add(scene);
        }
    }

    /// <summary>
    /// Breaks the flow's elements into pages <paramref name="height"/> tall: each page holds the elements that fit from
    /// its first one's top (in the flow), with where that top is; one taller than a page is cut across pages of its own.
    /// One empty page when there is nothing to show.
    /// </summary>
    private static List<List<(Element Element, float Top, bool Cut)>> Paginate(StackPanel flow, float height)
    {
        var pages = new List<List<(Element, float, bool)>> { new() };
        var top = 0f;
        foreach (var child in flow.Children)
        {
            if (!child.IsVisible) continue;
            var y = child.Bounds.Y;
            var bottom = child.Bounds.Bottom;
            var page = pages[^1];
            // An element that doesn't fit what is left of the page starts the next; the first on a page sets its top.
            if (page.Count > 0 && bottom - top > height)
            {
                page = new();
                pages.Add(page);
            }
            if (page.Count == 0) top = y;
            if (bottom - y <= height)
            {
                page.Add((child, top, false));
                continue;
            }
            // Taller than a page: a slice of it on this page and each after, the last of which the next element follows on.
            for (var slice = y; slice < bottom; slice += height)
            {
                if (slice > y)
                {
                    page = new();
                    pages.Add(page);
                }
                top = slice;
                page.Add((child, slice, true));
            }
        }
        return pages;
    }
}
