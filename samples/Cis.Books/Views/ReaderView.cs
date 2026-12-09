using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Books.Reading;
using Cis.Graphics;
using Cis.Platform;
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
        var windowTheme = UseTheme();
        var preferences = state.Preferences;
        var page = Bind(() => Palette.Page(windowTheme.Value, preferences.Look.Value));
        var contentsOpen = new Signal<bool>(false);
        var settingsOpen = new Signal<bool>(false);
        // The page shown, as a stretch of the part's text, once the page is made (after the toolbar that marks it).
        var shownReader = new Signal<FlowDocumentReader?>(null);
        var pageShown = Bind(() => shownReader.Value is { } shown ? PageShown(session, shown) : null);
        // The book is set as the reader chose, and set again when they choose otherwise (after the change, not inside it).
        _ = new Effect(() =>
        {
            var settings = preferences.Settings();
            window.Dispatcher.Post(() => session.Restyle(settings));
        });
        // The keyboard stays with the page: a press on the chrome around it, or on one of its buttons, leaves focus be,
        // as the Mac's toolbars do. Tab still reaches the buttons.
        Grid(rows: [Auto, Auto, Fill()], theme: Bind(() => Palette.PaperTheme(windowTheme.Value, page.Value)), background: Bind(() => page.Value.Ground),
            focusOnPress: false,
            // Command+D (Control+D elsewhere) marks the page shown, as in Apple Books.
            onKeyDown: e =>
            {
                if (!e.IsShortcut(Key.D) || pageShown.Peek() is not { } shown) return;
                _ = session.ToggleBookmark(shown.Start, shown.End);
                e.Handled = true;
            }, content: () =>
            {
                // The title bar: the book's title, centered, kept clear of the window's buttons at its left (some 70 points
                // on macOS, which the platform doesn't report) by as much at each side.
                Label(session.Book.Title, row: 0, fontSize: 13, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                    horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center,
                    height: Bind(() => MathF.Max(window.SafeArea.Top, 12)), padding: new Thickness(80, 0));
                Toolbar(state, session, page, contentsOpen, settingsOpen, pageShown);
                FlowDocumentReader? reader = null;
                // The contents down the side, the whole height; the page, and below it the footer, centered under it.
                Grid(row: 2, columns: [Auto, Fill()], rows: [Fill(), Auto], content: () =>
                {
                    Show(() => contentsOpen.Value, () => Contents(session, page, contentsOpen));
                    reader = Page(state, session, page);
                    shownReader.Value = reader;
                    Footer(session, reader, page);
                });
                Show(() => settingsOpen.Value, () => Settings(preferences, windowTheme, page, settingsOpen));
            });
    }

    /// <summary>The stretch of the part's text on the page or pages shown, from the first's start up to the next's; null while none is.</summary>
    private static (int Start, int End)? PageShown(ReadingSession session, FlowDocumentReader reader)
    {
        if (session.Shown.Value is not { } shown) return null;
        var first = reader.Page.Value;
        var next = first + reader.PagesShown.Value;
        _ = reader.PageCount.Value; // Laid out again (another size, another setting): the pages are others.
        var pages = shown.Layout.Pages;
        if (first >= pages.Length) return null;
        return (pages[first].Start, next < pages.Length ? pages[next].Start : shown.Chapter.Document.Text.Length + 1);
    }

    private static void Toolbar(AppState state, ReadingSession session, Computed<Palette.PageColors> page, Signal<bool> contentsOpen,
        Signal<bool> settingsOpen, Computed<(int Start, int End)?> pageShown)
    {
        var chrome = Bind(() => page.Value.Chrome);
        var marked = Bind(() => pageShown.Value is { } shown && session.BookmarksIn(shown.Start, shown.End).Any());
        Grid(row: 1, columns: [Auto, Auto, Fill(), Auto, Auto, Auto, Auto], columnSpacing: 4, padding: new Thickness(12, 0, 12, 4), content: () =>
        {
            Button("‹ Library", style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onClick: state.CloseBook);
            Button("Contents", column: 1, style: Bind(() => contentsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless),
                foreground: chrome, enabled: Bind(() => !session.Toc.IsEmpty || !session.Bookmarks.Value.IsEmpty), focusOnPress: false,
                onClick: () => contentsOpen.Value = !contentsOpen.Peek());
            // Where in the book the reader is: the contents' entry they are in.
            Label(() => session.Shown.Value is { } shown ? session.TitleAt(shown, session.Offset.Value) ?? "" : "", column: 2,
                fontSize: 13, foreground: chrome, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            ModeButton(state, "Pages", ReadingMode.Paged, column: 3, chrome);
            ModeButton(state, "Scroll", ReadingMode.Scroll, column: 4, chrome);
            // Marks the page shown, or unmarks it: the ribbon filled while it is marked.
            Button(column: 5, style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, padding: new Thickness(8, 4),
                enabled: Bind(() => pageShown.Value is not null),
                accessibilityLabel: Bind(() => marked.Value ? "Remove Bookmark" : "Add Bookmark"),
                onClick: () =>
                {
                    if (pageShown.Peek() is { } shown) _ = session.ToggleBookmark(shown.Start, shown.End);
                },
                content: () => Switch(() => marked.Value, isMarked => Icons.Draw(isMarked ? Icon.Bookmarked : Icon.Bookmark, 15,
                    color: isMarked ? Palette.Bookmark : null)));
            Button("Aa", column: 6, style: Bind(() => settingsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless), foreground: chrome,
                focusOnPress: false, accessibilityLabel: "Reading Settings", onClick: () => settingsOpen.Value = !settingsOpen.Peek());
        });
    }

    private static void ModeButton(AppState state, string text, ReadingMode mode, int column, Computed<Color> chrome) =>
        Button(text, column: column, style: Bind(() => state.Mode.Value == mode ? ButtonStyle.Standard : ButtonStyle.Borderless),
            foreground: chrome, focusOnPress: false, onClick: () => state.Mode.Value = mode);

    private const float SettingsWidth = 300;

    /// <summary>
    /// The reading settings, on a panel under the toolbar: the text's size, the page's look, the face, and justified
    /// lines; each takes effect at once. A click outside, Escape or the button again puts it away.
    /// </summary>
    private static void Settings(ReadingPreferences preferences, IReadOnlySignal<Theme> windowTheme, Computed<Palette.PageColors> page, Signal<bool> open)
    {
        // Around the panel: a click there puts it away.
        Box(rowSpan: 3, background: Colors.Transparent, accessibilityHidden: true, onPointerDown: e =>
        {
            open.Value = false;
            e.Handled = true;
        });
        StackPanel(row: 2, width: SettingsWidth, spacing: 14, padding: 16, margin: new Thickness(0, 0, 12, 0), cornerRadius: 12,
            horizontalAlignment: Alignment.End, verticalAlignment: Alignment.Start, background: Bind(() => page.Value.Panel),
            borderBrush: Bind(() => page.Value.Border), borderWidth: 1, shadow: new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 8, 24),
            modal: true, accessibilityLabel: "Reading Settings", onPointerDown: e => e.Handled = true,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                open.Value = false;
                e.Handled = true;
            }, content: () =>
            {
                Grid(columns: [Auto, Fill(), Auto], columnSpacing: 10, content: () =>
                {
                    Label("A", fontSize: 13, verticalAlignment: Alignment.Center, accessibilityHidden: true);
                    Slider(preferences.TextSize, minimum: ReadingPreferences.MinTextSize, maximum: ReadingPreferences.MaxTextSize, step: 1,
                        valueText: v => $"{v:0} points", column: 1, autoFocus: true, accessibilityLabel: "Text size");
                    Label("A", column: 2, fontSize: 22, verticalAlignment: Alignment.Center, accessibilityHidden: true);
                });
                Grid(columns: [Fill(), Fill(), Fill()], columnSpacing: 10, content: () =>
                {
                    LookButton(preferences, windowTheme, PageLook.Paper, "Paper", 0);
                    LookButton(preferences, windowTheme, PageLook.Sepia, "Sepia", 1);
                    LookButton(preferences, windowTheme, PageLook.Night, "Night", 2);
                });
                Grid(columns: [Fill(), Fill()], columnSpacing: 6, content: () =>
                {
                    FaceButton(preferences, BookFace.Serif, "Serif", 0);
                    FaceButton(preferences, BookFace.Sans, "Sans Serif", 1);
                });
                CheckBox(preferences.Justify, text: "Justify Lines");
            });
    }

    /// <summary>A page's look to pick: a swatch of its paper with "Aa" in its ink, ringed when it is the one.</summary>
    private static void LookButton(ReadingPreferences preferences, IReadOnlySignal<Theme> windowTheme, PageLook look, string name, int column)
    {
        var theme = UseTheme();
        var colors = Bind(() => Palette.Page(windowTheme.Value, look));
        var chosen = Bind(() => preferences.Look.Value == look);
        Button(style: ButtonStyle.Plain, column: column, accessibilityLabel: name, onClick: () => preferences.Look.Value = look,
            content: () => StackPanel(spacing: 4, content: () =>
            {
                Box(height: 40, cornerRadius: 8, background: Bind(() => colors.Value.Ground), borderWidth: Bind(() => chosen.Value ? 2f : 1f),
                    borderBrush: Bind(() => chosen.Value ? Palette.Accent : colors.Value.Border),
                    content: () => Label("Aa", fontSize: 15, fontWeight: 600, foreground: Bind(() => colors.Value.Ink),
                        horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
                Label(name, fontSize: 11, horizontalAlignment: Alignment.Center,
                    foreground: Bind(() => chosen.Value ? Palette.Accent : theme.Value.SecondaryForeground));
            }));
    }

    private static void FaceButton(ReadingPreferences preferences, BookFace face, string name, int column) =>
        Button(name, column: column, horizontalAlignment: Alignment.Stretch,
            style: Bind(() => preferences.Face.Value == face ? ButtonStyle.Standard : ButtonStyle.Borderless),
            onClick: () => preferences.Face.Value = face);

    /// <summary>The contents, every level of it, to go to with a click.</summary>
    private static void Contents(ReadingSession session, Computed<Palette.PageColors> page, Signal<bool> contentsOpen)
    {
        ScrollView(width: ContentsWidth, rowSpan: 2, background: Bind(() => page.Value.Panel), accessibilityLabel: "Contents", content: () =>
            StackPanel(spacing: 0, padding: new Thickness(8, 8, 8, 16), content: () =>
            {
                For(Flatten(session.Toc, 0), entry =>
                    Button(onClick: () =>
                    {
                        session.GoTo(entry.Entry);
                        contentsOpen.Value = false;
                    }, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false, accessibilityLabel: entry.Entry.Title,
                    content: () => Label(entry.Entry.Title, wrapping: TextWrapping.Wrap, horizontalAlignment: Alignment.Start,
                        margin: new Thickness(entry.Depth * 14, 0, 0, 0), fontWeight: entry.Depth == 0 ? 500 : 400)));
                Show(() => !session.Bookmarks.Value.IsEmpty, () =>
                {
                    Label("Bookmarks", fontSize: 11, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        margin: new Thickness(10, session.Toc.IsEmpty ? 4 : 18, 0, 4));
                    For(() => session.Bookmarks.Value, mark => BookmarkRow(session, mark, page, contentsOpen), key: mark => mark.Id);
                });
            }));
    }

    /// <summary>A bookmark in the contents: where it is and the words there, going there with a click; and a button that takes it away.</summary>
    private static void BookmarkRow(ReadingSession session, Bookmark mark, Computed<Palette.PageColors> page, Signal<bool> contentsOpen)
    {
        var where = session.TitleOfPart(mark.Position.Part);
        Grid(columns: [Fill(), Auto], content: () =>
        {
            Button(style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false,
                accessibilityLabel: where is null ? mark.Excerpt : $"{where}: {mark.Excerpt}",
                onClick: () =>
                {
                    session.GoTo(mark.Position);
                    contentsOpen.Value = false;
                },
                content: () => StackPanel(spacing: 2, horizontalAlignment: Alignment.Stretch, content: () =>
                {
                    if (where is not null) Label(where, fontSize: 11, maxLines: 1, foreground: Bind(() => page.Value.Chrome));
                    Label(mark.Excerpt, fontSize: 12, maxLines: 2, wrapping: TextWrapping.Wrap);
                }));
            Button(column: 1, style: ButtonStyle.Borderless, focusOnPress: false, verticalAlignment: Alignment.Center, padding: new Thickness(6, 4),
                accessibilityLabel: $"Remove Bookmark: {mark.Excerpt}", onClick: () => _ = session.RemoveBookmark(mark),
                content: () => Label("×", fontSize: 15, foreground: Bind(() => page.Value.Chrome)));
        });
    }

    private static FlowDocumentReader Page(AppState state, ReadingSession session, Computed<Palette.PageColors> page)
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
            palette: Bind(() => (IReadOnlyList<Brush>)[page.Value.Ink, page.Value.Link]),
            onTurnPast: session.TurnPast,
            onTextClicked: offset => session.FollowLinkAt(offset),
            column: 1,
            foreground: Bind(() => page.Value.Ink),
            autoFocus: true,
            accessibilityLabel: session.Book.Title);
        // While the first part is made ready, or if none can be: a word where the page will be.
        Show(() => session.Shown.Value is null, () =>
            Label(() => session.Problem.Value ?? "Opening…", column: 1, wrapping: TextWrapping.Wrap, foreground: Bind(() => page.Value.Chrome),
                horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
        return reader;
    }

    /// <summary>How far through the chapter the reader is, below the page.</summary>
    private static void Footer(ReadingSession session, FlowDocumentReader reader, Computed<Palette.PageColors> page)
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
        }, row: 1, column: 1, fontSize: 12, foreground: Bind(() => page.Value.Chrome), horizontalAlignment: Alignment.Center,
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
