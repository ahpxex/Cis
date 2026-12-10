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
        var searchOpen = new Signal<bool>(false);
        // The page shown, as a stretch of the part's text, once the page is made (after the toolbar that marks it).
        var shownReader = new Signal<FlowDocumentReader?>(null);
        var pageShown = Bind(() => shownReader.Value is { } shown ? PageShown(session, shown) : null);
        // Whether the page has words selected, to highlight; the highlight in the panel that colors, notes or removes
        // it, if one is (by its id, as it changes); the color the last highlight was given, which the next one takes.
        var selected = new Signal<bool>(false);
        var editing = new Signal<long?>(null);
        var lastColor = new Signal<HighlightColor>(HighlightColor.Yellow);
        // The title and toolbar: shown while the pointer moves, gone once the reader settles to read or moves on, unless
        // something they opened is open.
        var bar = new ReaderChrome(window.Dispatcher,
            () => contentsOpen.Peek() || settingsOpen.Peek() || searchOpen.Peek() || editing.Peek() is not null);
        OnCleanup(bar.Dispose);
        var opened = false;
        _ = new Effect(() =>
        {
            _ = session.Offset.Value;
            if (session.Shown.Value is null) return;
            // The place the book opens at isn't a move.
            if (!opened)
            {
                opened = true;
                return;
            }
            bar.ReaderMoved();
        });
        // Highlights the words selected, and shows the new highlight in its panel, to color it or write a note on it.
        void Highlight()
        {
            if (shownReader.Peek() is not { } shown) return;
            var (start, end) = (shown.Selection.Start, shown.Selection.End);
            if (start == end) return;
            // Unselected, so the highlight shows as it is, not under the selection.
            shown.Select(new TextRange(end, end));
            _ = session.AddHighlight(start, end, lastColor.Peek()).ContinueWith(made =>
            {
                if (!made.IsCompletedSuccessfully || made.Result is not { } highlight) return;
                searchOpen.Value = false;
                settingsOpen.Value = false;
                editing.Value = highlight.Id;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        // The book is set as the reader chose, and set again when they choose otherwise (after the change, not inside it).
        _ = new Effect(() =>
        {
            var settings = preferences.Settings();
            window.Dispatcher.Post(() => session.Restyle(settings));
        });
        // The keyboard stays with the page: a press on the chrome around it, or on one of its buttons, leaves focus be,
        // as the Mac's toolbars do. Tab still reaches the buttons.
        Grid(rows: [Auto, Auto, Fill()], theme: Bind(() => Palette.PaperTheme(windowTheme.Value, page.Value)), background: Bind(() => page.Value.Ground),
            focusOnPress: false, onPointerMove: _ => bar.PointerMoved(),
            onKeyDown: e =>
            {
                if (e.IsShortcut(Key.F))
                {
                    // Command+F (Control+F elsewhere) searches the book.
                    settingsOpen.Value = false;
                    searchOpen.Value = true;
                    e.Handled = true;
                }
                else if (e.IsShortcut(Key.D) && pageShown.Peek() is { } shown)
                {
                    // Command+D (Control+D elsewhere) marks the page shown, as in Apple Books.
                    _ = session.ToggleBookmark(shown.Start, shown.End);
                    e.Handled = true;
                }
                else if (e.IsShortcut(Key.H, KeyModifiers.Shift))
                {
                    // Command+Shift+H (Control+Shift+H elsewhere) highlights the words selected.
                    Highlight();
                    e.Handled = true;
                }
            }, content: () =>
            {
                // The title bar and the toolbar, fading in and out together; their space stays, so the page doesn't move.
                TitleAndToolbar(bar, () =>
                {
                    // The title bar: the book's title, centered, kept clear of the window's buttons at its left (some 70
                    // points on macOS, which the platform doesn't report) by as much at each side.
                    Label(session.Book.Title, fontSize: 13, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center,
                        height: Bind(() => MathF.Max(window.SafeArea.Top, 12)), padding: new Thickness(80, 0));
                    Toolbar(state, session, bar, page, contentsOpen, settingsOpen, searchOpen, pageShown, selected, Highlight);
                });
                FlowDocumentReader? reader = null;
                // The contents down the side, the whole height; the page, and below it the footer, centered under it.
                Grid(row: 2, columns: [Auto, Fill()], rows: [Fill(), Auto], content: () =>
                {
                    Show(() => contentsOpen.Value, () => Contents(session, page, contentsOpen));
                    reader = Page(state, session, page, searchOpen, selected, editing);
                    shownReader.Value = reader;
                    Footer(session, reader, page);
                });
                Show(() => settingsOpen.Value, () => Settings(preferences, windowTheme, page, settingsOpen));
                Show(() => searchOpen.Value, () => SearchPanel(session, page, searchOpen));
                Show(() => editing.Value is { } id && session.FindHighlight(id) is not null, () => HighlightPanel(session, page, editing, lastColor));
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

    /// <summary>How long the title and toolbar take to fade in or out, in seconds.</summary>
    private const float ChromeFade = 0.2f;

    /// <summary>
    /// The title and toolbar <paramref name="content"/> builds, over the first two rows: at full strength while
    /// <paramref name="bar"/> shows them and faded out otherwise, easing from one to the other. The pointer over them
    /// holds them.
    /// </summary>
    private static void TitleAndToolbar(ReaderChrome bar, Content content)
    {
        // Where the fade under way starts from, and when (on the clock's time). The clock runs only while one is.
        var fade = new Signal<(float From, float Start)>((1, -ChromeFade));
        var clockTime = new Signal<IReadOnlySignal<float>?>(null);
        Clock(rowSpan: 2, running: Bind(() => clockTime.Value is { } time && FadeProgress(fade.Value, time.Value) < 1),
            onPointerEnter: () => bar.PointerOver(true), onPointerLeave: () => bar.PointerOver(false), content: time =>
            {
                clockTime.Value = time;
                var shownBefore = bar.Shown.Peek();
                _ = new Effect(() =>
                {
                    var shown = bar.Shown.Value;
                    if (shown == shownBefore) return;
                    // From where it is now, which may be part way through the last fade.
                    var now = time.Peek();
                    var from = FadeOpacity(fade.Peek(), shownBefore, now);
                    shownBefore = shown;
                    fade.Value = (from, now);
                });
                StackPanel(opacity: Bind(() => FadeOpacity(fade.Value, bar.Shown.Value, time.Value)), content: content);
            });
    }

    private static float FadeProgress((float From, float Start) fade, float now) => Math.Clamp((now - fade.Start) / ChromeFade, 0, 1);

    /// <summary>How opaque the title and toolbar are at <paramref name="now"/>, fading toward <paramref name="shown"/>: quick to start, gentle to settle.</summary>
    private static float FadeOpacity((float From, float Start) fade, bool shown, float now)
    {
        var p = FadeProgress(fade, now);
        var target = shown ? 1f : 0f;
        return fade.From + ((target - fade.From) * (1 - ((1 - p) * (1 - p))));
    }

    private static void Toolbar(AppState state, ReadingSession session, ReaderChrome bar, Computed<Palette.PageColors> page, Signal<bool> contentsOpen,
        Signal<bool> settingsOpen, Signal<bool> searchOpen, Computed<(int Start, int End)?> pageShown, Signal<bool> selected, Action highlight)
    {
        var chrome = Bind(() => page.Value.Chrome);
        var marked = Bind(() => pageShown.Value is { } shown && session.HasBookmarkIn(shown.Start, shown.End));
        // The keyboard on a button (by Tab) shows the toolbar and keeps it.
        Action gotFocus = () => bar.Focused(true), lostFocus = () => bar.Focused(false);
        Grid(columns: [Auto, Auto, Fill(), Auto, Auto, Auto, Auto, Auto, Auto], columnSpacing: 4, padding: new Thickness(12, 0, 12, 4), content: () =>
        {
            Button("‹ Library", style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, onClick: state.CloseBook);
            Button("Contents", column: 1, style: Bind(() => contentsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless),
                foreground: chrome, enabled: Bind(() => !session.Toc.IsEmpty || !session.Bookmarks.Value.IsEmpty || !session.Highlights.Value.IsEmpty),
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus,
                onClick: () => contentsOpen.Value = !contentsOpen.Peek());
            // Where in the book the reader is: the contents' entry they are in.
            Label(() => session.Current.Value?.Title ?? "", column: 2,
                fontSize: 13, foreground: chrome, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            ModeButton(state, "Pages", ReadingMode.Paged, column: 3, chrome, gotFocus, lostFocus);
            ModeButton(state, "Scroll", ReadingMode.Scroll, column: 4, chrome, gotFocus, lostFocus);
            Button(column: 5, style: Bind(() => searchOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless), foreground: chrome,
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4), accessibilityLabel: "Search Book",
                onClick: () =>
                {
                    settingsOpen.Value = false;
                    searchOpen.Value = !searchOpen.Peek();
                },
                content: () => Icons.Draw(Icon.Search, 15));
            // Highlights the words selected on the page.
            Button(column: 6, style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4),
                enabled: selected, accessibilityLabel: "Highlight", onClick: highlight, content: () => Icons.Draw(Icon.Highlight, 15));
            // Marks the page shown, or unmarks it: the ribbon filled while it is marked.
            Button(column: 7, style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4),
                enabled: Bind(() => pageShown.Value is not null),
                accessibilityLabel: Bind(() => marked.Value ? "Remove Bookmark" : "Add Bookmark"),
                onClick: () =>
                {
                    if (pageShown.Peek() is { } shown) _ = session.ToggleBookmark(shown.Start, shown.End);
                },
                content: () => Switch(() => marked.Value, isMarked => Icons.Draw(isMarked ? Icon.Bookmarked : Icon.Bookmark, 15,
                    color: isMarked ? Palette.Bookmark : null)));
            Button("Aa", column: 8, style: Bind(() => settingsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless), foreground: chrome,
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, accessibilityLabel: "Reading Settings", onClick: () =>
                {
                    searchOpen.Value = false;
                    settingsOpen.Value = !settingsOpen.Peek();
                });
        });
    }

    private static void ModeButton(AppState state, string text, ReadingMode mode, int column, Computed<Color> chrome, Action gotFocus, Action lostFocus) =>
        Button(text, column: column, style: Bind(() => state.Mode.Value == mode ? ButtonStyle.Standard : ButtonStyle.Borderless),
            accessibilitySelected: Bind(() => state.Mode.Value == mode), foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, onClick: () => state.Mode.Value = mode);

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

    private const float SearchWidth = 340;

    /// <summary>
    /// Searching the book: a box for the words, what the search found (or why not), and the places, each going there
    /// with a click while the panel stays for the next. Escape, or a click beside it, puts it away.
    /// </summary>
    private static void SearchPanel(ReadingSession session, Computed<Palette.PageColors> page, Signal<bool> open)
    {
        var search = session.Search;
        Box(rowSpan: 3, background: Colors.Transparent, accessibilityHidden: true, onPointerDown: e =>
        {
            open.Value = false;
            e.Handled = true;
        });
        Grid(row: 2, rows: [Auto, Auto, Fill()], rowSpacing: 8, width: SearchWidth, padding: new Thickness(12, 12, 4, 8),
            margin: new Thickness(0, 0, 12, 12), cornerRadius: 12, horizontalAlignment: Alignment.End,
            background: Bind(() => page.Value.Panel), borderBrush: Bind(() => page.Value.Border), borderWidth: 1,
            shadow: new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 8, 24), modal: true, accessibilityLabel: "Search Book",
            onPointerDown: e => e.Handled = true,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                open.Value = false;
                e.Handled = true;
            }, content: () =>
            {
                Grid(columns: [Auto, Fill()], columnSpacing: 6, padding: new Thickness(8, 5), margin: new Thickness(0, 0, 8, 0), cornerRadius: 7,
                    background: Bind(() => page.Value.Fill), content: () =>
                    {
                        Icons.Draw(Icon.Search, 13, color: Bind(() => page.Value.Chrome));
                        TextBox(search.Query, placeholder: "Search Book", style: TextBoxStyle.Plain, column: 1, selectAllOnFocus: true, autoFocus: true,
                            accessibilityLabel: "Search for", onSubmit: () => _ = search.Run());
                    });
                Label(() => Status(search), row: 1, fontSize: 12, wrapping: TextWrapping.Wrap, margin: new Thickness(4, 0, 8, 0),
                    foreground: Bind(() => search.Problem.Value is null ? page.Value.Chrome : Palette.Problem),
                    visible: Bind(() => Status(search).Length > 0));
                // A row holds where the match is, in one line, and two lines around it, with the button's padding.
                VirtualList(Bind(() => search.Hits.Value.Length), rowHeight: 64, row: 2, accessibilityLabel: "Matches", template: index =>
                {
                    var hit = Bind(() => index.Value < search.Hits.Value.Length ? search.Hits.Value[index.Value] : null);
                    Button(style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false, margin: new Thickness(0, 0, 8, 0),
                        accessibilityLabel: Bind(() => hit.Value is { } h ? $"{h.Where}: {h.Before}{h.Match}{h.After}" : ""),
                        onClick: () =>
                        {
                            if (hit.Peek() is not { } chosen) return;
                            search.Chosen.Value = chosen;
                            session.GoTo(chosen.Position);
                        },
                        content: () => StackPanel(spacing: 2, horizontalAlignment: Alignment.Stretch, content: () =>
                        {
                            Label(() => hit.Value?.Where ?? "", fontSize: 11, maxLines: 1, foreground: Bind(() => page.Value.Chrome));
                            // The words found in bold, among those around them.
                            Label(text =>
                            {
                                if (hit.Value is not { } h) return;
                                text.Append(h.Before);
                                text.Append(h.Match, fontWeight: 700);
                                text.Append(h.After);
                            }, fontSize: 12, maxLines: 2, wrapping: TextWrapping.Wrap);
                        }));
                });
            });
    }

    /// <summary>What the search is doing or found, in words; nothing before a search.</summary>
    private static string Status(BookSearch search)
    {
        if (search.Problem.Value is { } problem) return problem;
        if (search.Indexing.Value) return "Preparing the book for searching…";
        if (search.Searching.Value) return "Searching…";
        var searched = search.Searched.Value;
        if (searched.Length == 0) return "";
        return search.Hits.Value.Length switch
        {
            0 => $"No matches for “{searched}”",
            1 => "1 match",
            var n when search.HasMore.Value => $"The first {n} matches",
            var n => $"{n} matches",
        };
    }

    /// <summary>A page's look to pick: a swatch of its paper with "Aa" in its ink, ringed when it is the one.</summary>
    private static void LookButton(ReadingPreferences preferences, IReadOnlySignal<Theme> windowTheme, PageLook look, string name, int column)
    {
        var theme = UseTheme();
        var colors = Bind(() => Palette.Page(windowTheme.Value, look));
        var chosen = Bind(() => preferences.Look.Value == look);
        Button(style: ButtonStyle.Plain, column: column, accessibilityLabel: name, accessibilitySelected: chosen, onClick: () => preferences.Look.Value = look,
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
            accessibilitySelected: Bind(() => preferences.Face.Value == face), onClick: () => preferences.Face.Value = face);

    /// <summary>The contents, every level of it, to go to with a click.</summary>
    private static void Contents(ReadingSession session, Computed<Palette.PageColors> page, Signal<bool> contentsOpen)
    {
        ScrollView(width: ContentsWidth, rowSpan: 2, background: Bind(() => page.Value.Panel), accessibilityLabel: "Contents", content: () =>
            StackPanel(spacing: 0, padding: new Thickness(8, 8, 8, 16), content: () =>
            {
                // The entry the reader is in is marked, and the list opens scrolled to it.
                var current = session.Current.Peek();
                For(Flatten(session.Toc, 0), entry =>
                {
                    var row = Button(onClick: () =>
                    {
                        session.GoTo(entry.Entry);
                        contentsOpen.Value = false;
                    }, style: Bind(() => ReferenceEquals(session.Current.Value, entry.Entry) ? ButtonStyle.Standard : ButtonStyle.Borderless),
                    horizontalAlignment: Alignment.Stretch, focusOnPress: false, accessibilityLabel: entry.Entry.Title,
                    accessibilitySelected: Bind(() => ReferenceEquals(session.Current.Value, entry.Entry)),
                    content: () => Label(entry.Entry.Title, wrapping: TextWrapping.Wrap, horizontalAlignment: Alignment.Start,
                        margin: new Thickness(entry.Depth * 14, 0, 0, 0), fontWeight: entry.Depth == 0 ? 500 : 400));
                    if (ReferenceEquals(entry.Entry, current)) row.BringIntoView();
                });
                Show(() => !session.Bookmarks.Value.IsEmpty, () =>
                {
                    Label("Bookmarks", fontSize: 11, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        margin: new Thickness(10, session.Toc.IsEmpty ? 4 : 18, 0, 4));
                    For(() => session.Bookmarks.Value, mark => BookmarkRow(session, mark, page, contentsOpen), key: mark => mark.Id);
                });
                Show(() => !session.Highlights.Value.IsEmpty, () =>
                {
                    Label("Highlights", fontSize: 11, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        margin: new Thickness(10, session.Toc.IsEmpty && session.Bookmarks.Peek().IsEmpty ? 4 : 18, 0, 4));
                    For(() => session.Highlights.Value, highlight => HighlightRow(session, highlight, page, contentsOpen), key: highlight => highlight.Id);
                });
            }));
    }

    /// <summary>
    /// A highlight in the contents: its color, where it is, its words and the note on it, going there with a click; and
    /// a button that takes it away. Its color and note follow changes made to it.
    /// </summary>
    private static void HighlightRow(ReadingSession session, Highlight highlight, Computed<Palette.PageColors> page, Signal<bool> contentsOpen)
    {
        var id = highlight.Id;
        var current = Bind(() => session.FindHighlight(id));
        var where = session.TitleOfPart(highlight.Part);
        Grid(columns: [Auto, Fill(), Auto], content: () =>
        {
            Box(width: 3, cornerRadius: 1.5f, margin: new Thickness(8, 8, 0, 8),
                background: Bind(() => current.Value is { } shown ? Palette.Swatch(shown.Color) : Colors.Transparent));
            Button(column: 1, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false,
                accessibilityLabel: where is null ? highlight.Excerpt : $"{where}: {highlight.Excerpt}",
                onClick: () =>
                {
                    session.GoTo(highlight.Position);
                    contentsOpen.Value = false;
                },
                content: () => StackPanel(spacing: 2, horizontalAlignment: Alignment.Stretch, content: () =>
                {
                    if (where is not null) Label(where, fontSize: 11, maxLines: 1, foreground: Bind(() => page.Value.Chrome));
                    Label(highlight.Excerpt, fontSize: 12, maxLines: 3, wrapping: TextWrapping.Wrap);
                    Label(() => current.Value?.Note ?? "", fontSize: 12, maxLines: 2, wrapping: TextWrapping.Wrap,
                        foreground: Bind(() => page.Value.Chrome), visible: Bind(() => current.Value?.Note.Length > 0));
                }));
            Button(column: 2, style: ButtonStyle.Borderless, focusOnPress: false, verticalAlignment: Alignment.Center, padding: new Thickness(6, 4),
                accessibilityLabel: $"Remove Highlight: {highlight.Excerpt}", onClick: () => _ = session.RemoveHighlight(id),
                content: () => Label("×", fontSize: 15, foreground: Bind(() => page.Value.Chrome)));
        });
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

    private static FlowDocumentReader Page(AppState state, ReadingSession session, Computed<Palette.PageColors> page, Signal<bool> searchOpen,
        Signal<bool> selected, Signal<long?> editing)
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
            pageProgression: session.PageDirection == PageDirection.RightToLeft ? PageProgression.RightToLeft : PageProgression.LeftToRight,
            position: session.Offset,
            pageMargins: PageMargins,
            maxColumnWidth: MaxColumnWidth,
            palette: Bind(() => (IReadOnlyList<Brush>)[page.Value.Ink, page.Value.Link]),
            highlights: Bind<IReadOnlyList<TextHighlight>>(() => Marks(session, searchOpen.Value, page.Value)),
            // The links that lead somewhere in the book: followed by a click, or with assistive technology.
            links: Bind<IReadOnlyList<TextLink>>(() => Links(session)),
            onLinkActivated: link => session.FollowLink(link.Range.Start, link.Range.End),
            onTurnPast: session.TurnPast,
            onSelectionChanged: range => selected.Value = range.Start != range.End,
            // A click on a highlight shows it in its panel.
            onTextClicked: offset =>
            {
                if (session.HighlightAt(offset) is { } highlight) editing.Value = highlight.Id;
            },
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

    /// <summary>The links of the part shown that lead somewhere in the book, as the reader takes them. Reactive.</summary>
    private static TextLink[] Links(ReadingSession session)
    {
        if (session.Shown.Value is not { } shown) return [];
        return [.. shown.Chapter.Links.Where(session.CanFollow).Select(link => new TextLink(new TextRange(link.Start, link.End)))];
    }

    /// <summary>
    /// What is marked on the part shown: the reader's highlights, and while the search is open its places over them,
    /// the one gone to last (so it is drawn over any it touches). Made again only when one of those changes.
    /// </summary>
    private static TextHighlight[] Marks(ReadingSession session, bool searching, Palette.PageColors page)
    {
        if (session.Shown.Value is not { } shown) return [];
        var marks = new List<TextHighlight>();
        foreach (var highlight in session.Highlights.Value)
        {
            // One going on into the next part is cut at this one's end by the reader.
            if (highlight.Part == shown.Part) marks.Add(new TextHighlight(new TextRange(highlight.Start, highlight.End), Palette.HighlightMark(highlight.Color, page)));
        }
        if (searching)
        {
            var search = session.Search;
            var chosen = search.Chosen.Value;
            foreach (var hit in search.Hits.Value)
            {
                if (hit.Position.Part != shown.Part || hit == chosen) continue;
                marks.Add(new TextHighlight(Range(hit), Palette.SearchMark(page, chosen: false)));
            }
            if (chosen is not null && chosen.Position.Part == shown.Part) marks.Add(new TextHighlight(Range(chosen), Palette.SearchMark(page, chosen: true)));
        }
        return marks.Count == 0 ? [] : [.. marks];

        static TextRange Range(SearchHit hit) => new(hit.Position.Offset, hit.Position.Offset + hit.Length);
    }

    private const float HighlightWidth = 300;

    private static readonly (HighlightColor Color, string Name)[] s_colors =
        [(HighlightColor.Yellow, "Yellow"), (HighlightColor.Green, "Green"), (HighlightColor.Blue, "Blue"), (HighlightColor.Pink, "Pink"), (HighlightColor.Purple, "Purple")];

    /// <summary>
    /// A highlight looked at: its words, its color to change, a note to write on it, and a button that takes it away.
    /// Each change is kept as it is made. Escape, or a click beside it, puts it away.
    /// </summary>
    private static void HighlightPanel(ReadingSession session, Computed<Palette.PageColors> page, Signal<long?> editing, Signal<HighlightColor> lastColor)
    {
        var id = editing.Peek()!.Value;
        var highlight = Bind(() => session.FindHighlight(id));
        var note = new Signal<string>(highlight.Peek()?.Note ?? "");
        Box(rowSpan: 3, background: Colors.Transparent, accessibilityHidden: true, onPointerDown: e =>
        {
            editing.Value = null;
            e.Handled = true;
        });
        StackPanel(row: 2, width: HighlightWidth, spacing: 12, padding: 16, margin: new Thickness(0, 0, 12, 0), cornerRadius: 12,
            horizontalAlignment: Alignment.End, verticalAlignment: Alignment.Start, background: Bind(() => page.Value.Panel),
            borderBrush: Bind(() => page.Value.Border), borderWidth: 1, shadow: new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 8, 24),
            modal: true, accessibilityLabel: "Highlight", onPointerDown: e => e.Handled = true,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                editing.Value = null;
                e.Handled = true;
            }, content: () =>
            {
                Label(() => highlight.Value is { } shown ? $"“{shown.Excerpt}”" : "", fontSize: 13, maxLines: 4, wrapping: TextWrapping.Wrap);
                Grid(columns: [Fill(), Fill(), Fill(), Fill(), Fill()], content: () =>
                {
                    for (var i = 0; i < s_colors.Length; i++)
                    {
                        var (color, name) = s_colors[i];
                        var chosen = Bind(() => highlight.Value?.Color == color);
                        Button(style: ButtonStyle.Plain, column: i, horizontalAlignment: Alignment.Center, focusOnPress: false, accessibilityLabel: name,
                            onClick: () =>
                            {
                                lastColor.Value = color;
                                _ = session.Recolor(id, color);
                            },
                            content: () => Box(width: 28, height: 28, cornerRadius: 14, background: Palette.Swatch(color),
                                borderWidth: Bind(() => chosen.Value ? 2.5f : 0f), borderBrush: Bind(() => page.Value.Ink)));
                    }
                });
                TextBox(note, placeholder: "Add a note", multiline: true, wrapping: TextWrapping.Wrap, height: 88, autoFocus: true,
                    accessibilityLabel: "Note", onTextChanged: text => _ = session.Annotate(id, text));
                Button("Remove Highlight", style: ButtonStyle.Borderless, foreground: Palette.Problem, horizontalAlignment: Alignment.Start,
                    focusOnPress: false, onClick: () =>
                    {
                        editing.Value = null;
                        _ = session.RemoveHighlight(id);
                    });
            });
    }

    /// <summary>How far through the chapter the reader is, below the page.</summary>
    private static void Footer(ReadingSession session, FlowDocumentReader reader, Computed<Palette.PageColors> page)
    {
        // Written into the label's builder: it changes with every page turned, and allocates nothing doing so.
        Label(text =>
        {
            if (session.Shown.Value is null) return;
            var page = reader.Page.Value;
            var count = reader.PageCount.Value;
            var left = count - page - reader.PagesShown.Value;
            text.Append($"Page {page + 1} of {count} · ");
            switch (left)
            {
                case <= 0:
                    text.Append("Last page in this chapter");
                    break;
                case 1:
                    text.Append("1 page left in this chapter");
                    break;
                default:
                    text.Append($"{left} pages left in this chapter");
                    break;
            }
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
