using Cis.Books.Epub;
using Cis.Books.Reading;
using Cis.Graphics;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>
/// A book open to read, as Apple Books shows one: the page on paper, edge to edge; above it the book's title in the
/// title bar and a few quiet controls; beside it, when asked for, the contents; below it, how far through the chapter
/// the reader is.
/// </summary>
public static class ReaderView
{
    /// <summary>The widest a line of text gets: some 70 characters of the body text, where lines stay easy to follow.</summary>
    public const float MaxColumnWidth = 680;

    /// <summary>The space around the text on a page.</summary>
    public static readonly Thickness PageMargins = new(56, 24, 56, 16);

    private const float ContentsWidth = 280;

    public static void Create(AppState state, ReadingSession session)
    {
        var window = UseWindow();
        var contentsOpen = new Signal<bool>(false);
        // The keyboard stays with the page: a press on the chrome around it, or on one of its buttons, leaves focus be,
        // as the Mac's toolbars do. Tab still reaches the buttons.
        Grid(rows: [Auto, Auto, Fill()], theme: Themed(Palette.PaperTheme), background: Themed(Palette.Paper), focusOnPress: false, content: () =>
        {
            // The title bar: the book's title, centered, kept clear of the window's buttons at its left (some 70 points
            // on macOS, which the platform doesn't report) by as much at each side.
            Label(session.Book.Title, row: 0, fontSize: 13, fontWeight: 600, foreground: Themed(Palette.Chrome),
                horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center,
                height: Bind(() => MathF.Max(window.SafeArea.Top, 12)), padding: new Thickness(80, 0));
            Toolbar(state, session, contentsOpen);
            FlowDocumentReader? reader = null;
            // The contents down the side, the whole height; the page, and below it the footer, centered under it.
            Grid(row: 2, columns: [Auto, Fill()], rows: [Fill(), Auto], content: () =>
            {
                Show(() => contentsOpen.Value, () => Contents(session, contentsOpen));
                reader = Page(state, session);
                Footer(session, reader);
            });
        });
    }

    private static void Toolbar(AppState state, ReadingSession session, Signal<bool> contentsOpen)
    {
        Grid(row: 1, columns: [Auto, Auto, Fill(), Auto, Auto], columnSpacing: 4, padding: new Thickness(12, 0, 12, 4), content: () =>
        {
            Button("‹ Library", style: ButtonStyle.Borderless, foreground: Themed(Palette.Chrome), focusOnPress: false, onClick: state.CloseBook);
            Button("Contents", column: 1, style: Bind(() => contentsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless),
                foreground: Themed(Palette.Chrome), enabled: !session.Toc.IsEmpty, focusOnPress: false,
                onClick: () => contentsOpen.Value = !contentsOpen.Peek());
            // Where in the book the reader is: the contents' entry they are in.
            Label(() => session.Shown.Value is { } shown ? session.TitleAt(shown, session.Offset.Value) ?? "" : "", column: 2,
                fontSize: 13, foreground: Themed(Palette.Chrome), horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            ModeButton(state, "Pages", ReadingMode.Paged, column: 3);
            ModeButton(state, "Scroll", ReadingMode.Scroll, column: 4);
        });
    }

    private static void ModeButton(AppState state, string text, ReadingMode mode, int column) =>
        Button(text, column: column, style: Bind(() => state.Mode.Value == mode ? ButtonStyle.Standard : ButtonStyle.Borderless),
            foreground: Themed(Palette.Chrome), focusOnPress: false, onClick: () => state.Mode.Value = mode);

    /// <summary>The contents, every level of it, to go to with a click.</summary>
    private static void Contents(ReadingSession session, Signal<bool> contentsOpen)
    {
        ScrollView(width: ContentsWidth, rowSpan: 2, background: Themed(Palette.Panel), accessibilityLabel: "Contents", content: () =>
            StackPanel(spacing: 0, padding: new Thickness(8, 8, 8, 16), content: () =>
                For(Flatten(session.Toc, 0), entry =>
                    Button(onClick: () =>
                    {
                        session.GoTo(entry.Entry);
                        contentsOpen.Value = false;
                    }, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false, accessibilityLabel: entry.Entry.Title,
                    content: () => Label(entry.Entry.Title, wrapping: TextWrapping.Wrap, horizontalAlignment: Alignment.Start,
                        margin: new Thickness(entry.Depth * 14, 0, 0, 0), fontWeight: entry.Depth == 0 ? 500 : 400)))));
    }

    private static FlowDocumentReader Page(AppState state, ReadingSession session)
    {
        var window = UseWindow();
        var reader = FlowDocumentReader(
            layout: Bind(() => session.Shown.Value?.Layout),
            // Each image at the pixels it shows at; the page is drawn again when one is ready, or the scale changes.
            images: (image, size) =>
            {
                var scale = window.Scale;
                var (width, height) = ((int)MathF.Ceiling(size.Width * scale), (int)MathF.Ceiling(size.Height * scale));
                return width > 0 && height > 0 ? session.Images.Get(image.Source, image.Source, width, height).Bitmap : null;
            },
            mode: state.Mode,
            position: session.Offset,
            pageMargins: PageMargins,
            maxColumnWidth: MaxColumnWidth,
            palette: Themed(theme => (IReadOnlyList<Brush>)[Palette.Ink(theme), Palette.Link(theme)]),
            onTurnPast: session.TurnPast,
            onTextClicked: offset => session.FollowLinkAt(offset),
            column: 1,
            foreground: Themed(Palette.Ink),
            autoFocus: true,
            accessibilityLabel: session.Book.Title);
        // While the first part is made ready, or if none can be: a word where the page will be.
        Show(() => session.Shown.Value is null, () =>
            Label(() => session.Problem.Value ?? "Opening…", column: 1, wrapping: TextWrapping.Wrap, foreground: Themed(Palette.Chrome),
                horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
        return reader;
    }

    /// <summary>How far through the chapter the reader is, below the page.</summary>
    private static void Footer(ReadingSession session, FlowDocumentReader reader)
    {
        Label(() =>
        {
            if (session.Shown.Value is null) return "";
            var page = reader.Page.Value;
            var count = reader.PageCount.Value;
            var left = count - page - reader.PagesShown.Value;
            return left switch
            {
                <= 0 => $"Page {page + 1} of {count} · Last page in this chapter",
                1 => $"Page {page + 1} of {count} · 1 page left in this chapter",
                _ => $"Page {page + 1} of {count} · {left} pages left in this chapter",
            };
        }, row: 1, column: 1, fontSize: 12, foreground: Themed(Palette.Chrome), horizontalAlignment: Alignment.Center,
            margin: new Thickness(0, 2, 0, 12));
    }

    private static List<(TocEntry Entry, int Depth)> Flatten(IEnumerable<TocEntry> entries, int depth)
    {
        var flat = new List<(TocEntry, int)>();
        foreach (var entry in entries)
        {
            flat.Add((entry, depth));
            flat.AddRange(Flatten(entry.Children, depth + 1));
        }
        return flat;
    }
}
