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

    /// <summary>The page's colors (as the reader's look and the window's appearance make them), provided by the reader for all it builds.</summary>
    private static readonly Context<Computed<Palette.PageColors>?> s_page = new(null, "Page colors");

    /// <summary>The page's colors the reader provided to the block building.</summary>
    private static Computed<Palette.PageColors> UsePage() =>
        Use(s_page) ?? throw new InvalidOperationException("A part of the reader was built outside it, where no page colors are provided.");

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
        // The place the book opens at isn't a move: moves are followed from the first page shown.
        Show(() => session.Shown.Value is not null, () =>
            Reactive.Reactive.Follow(() => (session.Shown.Value, session.Offset.Value), _ => bar.ReaderMoved(), initially: false));
        // Highlights the words selected, and shows the new highlight in its panel, to color it or write a note on it.
        void Highlight()
        {
            if (shownReader.Peek() is not { } shown) return;
            var (start, end) = (shown.Selection.Start, shown.Selection.End);
            if (start == end) return;
            // Unselected, so the highlight shows as it is, not under the selection.
            shown.Select(new TextRange(end, end));
            // The task completes on the UI thread (a failure to make it is the session's to report); a failure in showing
            // it is a bug, thrown there too.
            _ = window.Dispatcher.Observe(session.AddHighlight(start, end, lastColor.Peek()).ContinueWith(made =>
            {
                if (!made.IsCompletedSuccessfully || made.Result is not { } highlight) return;
                searchOpen.Value = false;
                settingsOpen.Value = false;
                editing.Value = highlight.Id;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        }
        // The book is set as the reader chose (again, if they chose otherwise while it opened; setting it as it is set
        // does nothing), and again whenever they choose otherwise.
        _ = Reactive.Reactive.Follow(preferences.Settings, session.Restyle);
        // The keyboard stays with the page: a press on the chrome around it, or on one of its buttons, leaves focus be,
        // as the Mac's toolbars do. Tab still reaches the buttons.
        // The page's colors reach everything built inside, however deep, without being passed down.
        Provide(s_page, page, () => Grid(rows: [Auto, Auto, Fill()], theme: Bind(() => Palette.PaperTheme(windowTheme.Value, page.Value)), background: Bind(() => page.Value.Ground),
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
                Button? searchButton = null, settingsButton = null;
                TitleAndToolbar(bar, () =>
                {
                    // The title bar: the book's title, centered, kept clear of the window's buttons at its left (some 70
                    // points on macOS, which the platform doesn't report) by as much at each side.
                    Label(session.Book.Title, fontSize: 13, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center,
                        height: Bind(() => MathF.Max(window.SafeArea.Top, 12)), padding: new Thickness(80, 0));
                    (searchButton, settingsButton) = Toolbar(state, session, bar, contentsOpen, settingsOpen, searchOpen, pageShown, selected, Highlight);
                });
                FlowDocumentReader? reader = null;
                // The contents down the side, the whole height; the page, and below it the footer, centered under it.
                Grid(row: 2, columns: [Auto, Fill()], rows: [Fill(), Auto], content: () =>
                {
                    Show(() => contentsOpen.Value, () => Contents(session, contentsOpen));
                    reader = Page(state, session, searchOpen, selected, editing);
                    shownReader.Value = reader;
                    Footer(session, reader);
                });
                // The settings and the search hang from their buttons; a highlight's panel, shown by a click on the page
                // too, from the toolbar's end, where the settings do.
                Popover(settingsOpen, settingsButton!, alignment: PopupAlignment.End, width: SettingsWidth, spacing: 14,
                    background: Bind(() => page.Value.Panel), borderBrush: Bind(() => page.Value.Border), accessibilityLabel: "Reading Settings",
                    content: () => Settings(preferences, windowTheme, window.Application));
                Popover(searchOpen, searchButton!, alignment: PopupAlignment.End, width: SearchWidth, padding: new Thickness(12, 12, 4, 8), spacing: 8,
                    background: Bind(() => page.Value.Panel), borderBrush: Bind(() => page.Value.Border), accessibilityLabel: "Search Book",
                    content: () => SearchPanel(session));
                Switch(() => editing.Value is { } id && session.FindHighlight(id) is not null ? id : (long?)null, id =>
                {
                    if (id is { } shown) HighlightPanel(session, settingsButton!, shown, editing, lastColor);
                });
            }));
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

    /// <summary>How long the title and toolbar take to fade in or out.</summary>
    private static readonly TimeSpan s_chromeFade = TimeSpan.FromSeconds(0.2);

    /// <summary>How they fade: quick to start, gentle to settle (the quadratic ease-out 2t − t², as a cubic curve).</summary>
    private static readonly Easing s_chromeEasing = Easing.CubicBezier(1 / 3f, 2 / 3f, 2 / 3f, 1);

    /// <summary>
    /// The title and toolbar <paramref name="content"/> builds, over the first two rows: at full strength while
    /// <paramref name="bar"/> shows them and faded out otherwise, quick to start and gentle to settle. The pointer over
    /// them holds them.
    /// </summary>
    private static void TitleAndToolbar(ReaderChrome bar, Content content) =>
        Box(rowSpan: 2, onPointerEnter: () => bar.PointerOver(true), onPointerLeave: () => bar.PointerOver(false), content: () =>
            StackPanel(opacity: Animate(() => bar.Shown.Value ? 1 : 0, s_chromeFade, s_chromeEasing), content: content));

    /// <summary>The toolbar; returns the buttons the search and the settings hang from.</summary>
    private static (Button Search, Button Settings) Toolbar(AppState state, ReadingSession session, ReaderChrome bar,
        Signal<bool> contentsOpen, Signal<bool> settingsOpen, Signal<bool> searchOpen,
        Computed<(int Start, int End)?> pageShown, Signal<bool> selected, Action highlight)
    {
        var page = UsePage();
        Button? search = null, settings = null;
        var chrome = Bind(() => page.Value.Chrome);
        var marked = Bind(() => pageShown.Value is { } shown && session.HasBookmarkIn(shown.Start, shown.End));
        // The keyboard on a button (by Tab) shows the toolbar and keeps it.
        Action gotFocus = () => bar.Focused(true), lostFocus = () => bar.Focused(false);
        Grid(columns: [Auto, Auto, Fill(), Auto, Auto, Auto, Auto, Auto], columnSpacing: 4, padding: new Thickness(12, 0, 12, 4), content: () =>
        {
            Button("‹ Library", style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, onClick: state.CloseBook);
            ToggleButton(contentsOpen, "Contents", column: 1, style: ButtonStyle.Borderless,
                foreground: chrome, enabled: Bind(() => !session.Toc.IsEmpty || !session.Bookmarks.Value.IsEmpty || !session.Highlights.Value.IsEmpty),
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus);
            // Where in the book the reader is: the contents' entry they are in.
            Label(() => session.Current.Value?.Title ?? "", column: 2,
                fontSize: 13, foreground: chrome, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            // Turning pages, or scrolling down one long column.
            SegmentedControl(state.Mode, [ReadingMode.Paged, ReadingMode.Scroll], itemText: static mode => mode == ReadingMode.Paged ? "Pages" : "Scroll",
                column: 3, width: 140, verticalAlignment: Alignment.Center, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus,
                accessibilityLabel: "Reading Mode");
            search = Button(column: 4, style: Bind(() => searchOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless), foreground: chrome,
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4), accessibilityLabel: "Search Book",
                onClick: () =>
                {
                    settingsOpen.Value = false;
                    searchOpen.Value = !searchOpen.Peek();
                },
                content: () => Icon(Icons.Search, size: 15, verticalAlignment: Alignment.Center));
            // Highlights the words selected on the page.
            Button(column: 5, style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4),
                enabled: selected, accessibilityLabel: "Highlight", onClick: highlight, content: () => Icon(BooksIcons.Highlight, size: 15, verticalAlignment: Alignment.Center));
            // Marks the page shown, or unmarks it: the ribbon filled while it is marked.
            Button(column: 6, style: ButtonStyle.Borderless, foreground: chrome, focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, padding: new Thickness(8, 4),
                enabled: Bind(() => pageShown.Value is not null),
                accessibilityLabel: Bind(() => marked.Value ? "Remove Bookmark" : "Add Bookmark"),
                onClick: () =>
                {
                    if (pageShown.Peek() is { } shown) _ = session.ToggleBookmark(shown.Start, shown.End);
                },
                content: () => Switch(() => marked.Value, isMarked => Icon(isMarked ? BooksIcons.Bookmarked : Icons.Bookmark, size: 15,
                    foreground: isMarked ? (BrushValue?)Themed(Palette.BookmarkMark) : null, verticalAlignment: Alignment.Center)));
            settings = Button("Aa", column: 7, style: Bind(() => settingsOpen.Value ? ButtonStyle.Standard : ButtonStyle.Borderless), foreground: chrome,
                focusOnPress: false, onGotFocus: gotFocus, onLostFocus: lostFocus, accessibilityLabel: "Reading Settings", onClick: () =>
                {
                    searchOpen.Value = false;
                    settingsOpen.Value = !settingsOpen.Peek();
                });
        });
        return (search!, settings!);
    }

    private const float SettingsWidth = 300;

    /// <summary>
    /// The reading settings, on a popover under their button: the text's size, the page's look, the face, and justified
    /// lines; each takes effect at once.
    /// </summary>
    private static void Settings(ReadingPreferences preferences, IReadOnlySignal<Theme> windowTheme, Application? app)
    {
        Grid(columns: [Auto, Fill(), Auto], columnSpacing: 10, content: () =>
        {
            Label("A", fontSize: 13, verticalAlignment: Alignment.Center, accessibilityHidden: true);
            Slider(preferences.TextSize, minimum: ReadingPreferences.MinTextSize, maximum: ReadingPreferences.MaxTextSize, step: 1,
                valueText: v => $"{v:0} points", column: 1, accessibilityLabel: "Text size");
            Label("A", column: 2, fontSize: 22, verticalAlignment: Alignment.Center, accessibilityHidden: true);
        });
        Grid(columns: [Fill(), Fill(), Fill()], columnSpacing: 10, content: () =>
        {
            LookButton(preferences, windowTheme, PageLook.Paper, "Paper", 0);
            LookButton(preferences, windowTheme, PageLook.Sepia, "Sepia", 1);
            LookButton(preferences, windowTheme, PageLook.Night, "Night", 2);
        });
        // A high contrast theme of the system's sets the page's colors whichever look is chosen, as it does the window's.
        Label("Your contrast theme sets the page's colors while it is on.", fontSize: 12, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap,
            visible: Bind(() => windowTheme.Value.HighContrastColors is not null));
        SegmentedControl(preferences.Face, [BookFace.Serif, BookFace.Sans], itemText: static face => face == BookFace.Serif ? "Serif" : "Sans Serif",
            horizontalAlignment: Alignment.Stretch, accessibilityLabel: "Font");
        // Any other family, picked in the font panel beside the window (the system's, or where it has none the one Cis
        // draws): each pick sets the book at once.
        if (app is { HasFontPanel: true })
        {
            Flex(spacing: 8, alignItems: Alignment.Center, content: () =>
            {
                Label(Bind(() => preferences.Face.Value == BookFace.Other && preferences.OtherFamily.Value is { } family ? family : "Other fonts"),
                    style: LabelStyle.Secondary, maxLines: 1, grow: 1, shrink: 1);
                Button("Choose…", accessibilityLabel: "Choose a Font", onClick: () => app.ShowFontPanel(preferences.Shown(), preferences.Pick));
            });
        }
        CheckBox(preferences.Justify, text: "Justify Lines");
    }

    private const float SearchWidth = 340;

    /// <summary>
    /// Searching the book, on a popover under its button: a box for the words, what the search found (or why not), and
    /// the places, each going there with a click while the popover stays for the next.
    /// </summary>
    private static void SearchPanel(ReadingSession session)
    {
        var page = UsePage();
        var search = session.Search;
        SearchBox(search.Query, placeholder: "Search Book", selectAllOnFocus: true, autoFocus: true, margin: new Thickness(0, 0, 8, 0),
            accessibilityLabel: "Search for", onSubmit: () => _ = search.Run());
        Label(() => Status(search), fontSize: 12, wrapping: TextWrapping.Wrap, margin: new Thickness(4, 0, 8, 0),
                    foreground: Themed(t => search.Problem.Value is null ? page.Value.Chrome : Palette.ProblemText(t)),
                    visible: Bind(() => Status(search).Length > 0));
        // A row holds where the match is, in one line, and two lines around it, within its padding; the list as long as
        // its rows, up to seven of them. The row's padding is its own, not a button's, which sizes a control rather than
        // a row of text.
        VirtualList(Bind(() => search.Hits.Value.Length), rowHeight: 64, maxHeight: 7 * 64, accessibilityLabel: "Matches", template: index =>
        {
            var hit = Bind(() => index.Value < search.Hits.Value.Length ? search.Hits.Value[index.Value] : null);
            Button(style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false, margin: new Thickness(0, 0, 8, 0),
                padding: new Thickness(12, 6),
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
        var colors = Bind(() => Palette.Look(windowTheme.Value, look));
        var chosen = Bind(() => preferences.Look.Value == look);
        Button(style: ButtonStyle.Plain, column: column, accessibilityLabel: name, accessibilitySelected: chosen, onClick: () => preferences.Look.Value = look,
            content: () => StackPanel(spacing: 4, content: () =>
            {
                Box(height: 40, cornerRadius: 8, background: Bind(() => colors.Value.Ground), borderWidth: Bind(() => chosen.Value ? 2f : 1f),
                    // Ringed in the accent once chosen; in a high contrast theme, whose page isn't the look's, each edged as its lines are.
                    borderBrush: Themed(t => chosen.Value ? Palette.AccentMark(t) : Palette.HasEdges(t) ? t.Border : colors.Value.Border),
                    content: () => Label("Aa", fontSize: 15, fontWeight: 600, foreground: Bind(() => colors.Value.Ink),
                        horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
                Label(name, fontSize: 11, horizontalAlignment: Alignment.Center,
                    foreground: Bind(() => chosen.Value ? Palette.AccentText(theme.Value) : theme.Value.SecondaryForeground));
            }));
    }

    /// <summary>The contents, every level of it, to go to with a click.</summary>
    private static void Contents(ReadingSession session, Signal<bool> contentsOpen)
    {
        var page = UsePage();
        // Set apart from the page by its tone; in a high contrast theme, whose page and panels are one color, by a line.
        ScrollView(width: ContentsWidth, rowSpan: 2, background: Bind(() => page.Value.Panel), borderWidth: Themed(Palette.CardEdge),
            borderBrush: Bind(() => page.Value.Border), accessibilityLabel: "Contents", content: () =>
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
                    For(() => session.Bookmarks.Value, mark => BookmarkRow(session, mark, contentsOpen), key: mark => mark.Id);
                });
                Show(() => !session.Highlights.Value.IsEmpty, () =>
                {
                    Label("Highlights", fontSize: 11, fontWeight: 600, foreground: Bind(() => page.Value.Chrome),
                        margin: new Thickness(10, session.Toc.IsEmpty && session.Bookmarks.Peek().IsEmpty ? 4 : 18, 0, 4));
                    For(() => session.Highlights.Value, highlight => HighlightRow(session, highlight, contentsOpen), key: highlight => highlight.Id);
                });
            }));
    }

    /// <summary>
    /// A highlight in the contents: its color, where it is, its words and the note on it, going there with a click; and
    /// a button that takes it away. Its color and note follow changes made to it, as does what assistive technology
    /// reads it as.
    /// </summary>
    private static void HighlightRow(ReadingSession session, Highlight highlight, Signal<bool> contentsOpen)
    {
        var page = UsePage();
        var id = highlight.Id;
        var current = Bind(() => session.FindHighlight(id));
        var where = session.TitleOfPart(highlight.Part);
        Grid(columns: [Auto, Fill(), Auto], content: () =>
        {
            Box(width: 3, cornerRadius: 1.5f, margin: new Thickness(8, 8, 0, 8),
                background: Bind(() => current.Value is { } shown ? Palette.Swatch(shown.Color) : Colors.Transparent));
            Button(column: 1, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, focusOnPress: false,
                // Read with its note, as it shows it: the note is half of what a highlight in the list is.
                accessibilityLabel: Bind(() =>
                {
                    var words = where is null ? highlight.Excerpt : $"{where}: {highlight.Excerpt}";
                    return current.Value?.Note is { Length: > 0 } note ? $"{words}. Note: {note}" : words;
                }),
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
    private static void BookmarkRow(ReadingSession session, Bookmark mark, Signal<bool> contentsOpen)
    {
        var page = UsePage();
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

    private static FlowDocumentReader Page(AppState state, ReadingSession session, Signal<bool> searchOpen,
        Signal<bool> selected, Signal<long?> editing)
    {
        var page = UsePage();
        var theme = UseTheme();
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
            highlights: Bind<IReadOnlyList<TextHighlight>>(() => Marks(session, searchOpen.Value, theme.Value, page.Value)),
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
    /// the one gone to last (so it is drawn over any it touches), as <paramref name="theme"/> has them drawn. Made again
    /// only when one of those changes.
    /// </summary>
    private static TextHighlight[] Marks(ReadingSession session, bool searching, Theme theme, Palette.PageColors page)
    {
        if (session.Shown.Value is not { } shown) return [];
        var marks = new List<TextHighlight>();
        foreach (var highlight in session.Highlights.Value)
        {
            // One going on into the next part is cut at this one's end by the reader.
            if (highlight.Part == shown.Part) marks.Add(Palette.HighlightMark(theme, highlight.Color, page, new TextRange(highlight.Start, highlight.End)));
        }
        if (searching)
        {
            var search = session.Search;
            var chosen = search.Chosen.Value;
            foreach (var hit in search.Hits.Value)
            {
                if (hit.Position.Part != shown.Part || hit == chosen) continue;
                marks.Add(Palette.SearchMark(theme, page, Range(hit), chosen: false));
            }
            if (chosen is not null && chosen.Position.Part == shown.Part) marks.Add(Palette.SearchMark(theme, page, Range(chosen), chosen: true));
        }
        return marks.Count == 0 ? [] : [.. marks];

        static TextRange Range(SearchHit hit) => new(hit.Position.Offset, hit.Position.Offset + hit.Length);
    }

    private const float HighlightWidth = 300;

    private static readonly (HighlightColor Color, string Name)[] s_colors =
        [(HighlightColor.Yellow, "Yellow"), (HighlightColor.Green, "Green"), (HighlightColor.Blue, "Blue"), (HighlightColor.Pink, "Pink"), (HighlightColor.Purple, "Purple")];

    /// <summary>
    /// A highlight looked at, on a popover hanging from <paramref name="anchor"/> at the toolbar's end: its words, its color to change, a note to write on
    /// it, and a button that takes it away. Each change is kept as it is made. Escape, or a click beside it, puts it
    /// away, and a click on another highlight shows that one instead.
    /// </summary>
    private static void HighlightPanel(ReadingSession session, Element anchor, long id, Signal<long?> editing,
        Signal<HighlightColor> lastColor)
    {
        var page = UsePage();
        var highlight = Bind(() => session.FindHighlight(id));
        var note = new Signal<string>(highlight.Peek()?.Note ?? "");
        var color = new Signal<HighlightColor>(highlight.Peek()?.Color ?? lastColor.Peek());
        var open = new Signal<bool>(true);
        Popover(open, anchor, alignment: PopupAlignment.End, width: HighlightWidth, background: Bind(() => page.Value.Panel),
            borderBrush: Bind(() => page.Value.Border), accessibilityLabel: "Highlight",
            // Put away by the user: no highlight is looked at (unless another took its place meanwhile).
            onClosed: () =>
            {
                if (editing.Peek() == id) editing.Value = null;
            },
            content: () =>
            {
                Label(() => highlight.Value is { } shown ? $"“{shown.Excerpt}”" : "", fontSize: 13, maxLines: 4, wrapping: TextWrapping.Wrap);
                SwatchPicker(color, [.. s_colors.Select(c => c.Color)], (c, _) => Palette.Swatch(c), itemText: c => Array.Find(s_colors, n => n.Color == c).Name,
                    // A color picked leaves the keyboard in the note.
                    swatchSize: 36, spacing: 18, horizontalAlignment: Alignment.Center, focusOnPress: false, accessibilityLabel: "Color",
                    onChanged: chosen =>
                    {
                        lastColor.Value = chosen;
                        _ = session.Recolor(id, chosen);
                    });
                TextBox(note, placeholder: "Add a note", multiline: true, wrapping: TextWrapping.Wrap, height: 88, autoFocus: true,
                    accessibilityLabel: "Note", onTextChanged: text => _ = session.Annotate(id, text));
                Button("Remove Highlight", style: ButtonStyle.Borderless, foreground: Themed(Palette.ProblemText), horizontalAlignment: Alignment.Start,
                    focusOnPress: false, onClick: () =>
                    {
                        editing.Value = null;
                        _ = session.RemoveHighlight(id);
                    });
            });
    }

    /// <summary>How far through the chapter the reader is, below the page.</summary>
    private static void Footer(ReadingSession session, FlowDocumentReader reader)
    {
        var page = UsePage();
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
