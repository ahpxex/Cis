using System.Collections.Immutable;
using Cis.Books.Library;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>
/// The library, as Apple Books shows it: a sidebar of shelves (reading now, the library, finished) with a button that
/// adds books, and beside it the shelf chosen: covers on a grid, most recent first or in another order, each opening
/// its book with a click.
/// </summary>
public static class LibraryView
{
    public const float SidebarWidth = 210;

    /// <summary>The box a cover stands in on a shelf: two by three, the shape of most books.</summary>
    public const float CoverWidth = 140, CoverHeight = 210;

    /// <summary>The least space between two covers on a row.</summary>
    public const float CoverSpacing = 28;

    /// <summary>The space between the foot of a tile and the covers of the next row.</summary>
    public const float TileGap = 24;

    /// <summary>The space between a tile's authors and the line at its foot.</summary>
    public const float TileFootGap = 12;

    public static void Create(AppState state)
    {
        var window = UseWindow();
        // Whether files dragged from the Finder are over the window, to be added if dropped: it shows by an outline.
        var dropping = new Signal<bool>(false);
        // Edit > Paste (or its shortcut, where no text is being typed) and a drop add the books among the files copied
        // or dragged in the Finder, while no card is over the shelf; Paste is enabled while there are files to take.
        // With nothing focused the window offers the Edit menu's commands to its content, which this is.
        Grid(columns: [SidebarWidth, Fill()], background: Themed(Palette.Shelf), onEditCommand: e =>
        {
            if (e.Command != EditCommand.Paste || !state.CanPasteBooks(window)) return;
            e.Handled = true;
            if (e.Performs) state.PasteBooks(window);
        }, onDragOver: e =>
        {
            if ((e.AllowedEffects & DropEffects.Copy) == 0 || !state.CanAddFiles) return;
            e.Effect = DropEffects.Copy;
            dropping.Value = true;
        }, onDragLeave: () => dropping.Value = false, onDrop: e =>
        {
            if ((e.AllowedEffects & DropEffects.Copy) == 0 || !state.CanAddFiles) return;
            e.Effect = DropEffects.Copy;
            _ = state.AddFiles(e.Files);
        }, content: () =>
        {
            Sidebar(state);
            // Set apart from the shelf by its tone; in a high contrast theme, whose one background has none, by a line.
            Separator(Orientation.Vertical, horizontalAlignment: Alignment.End, visible: Themed(Palette.HasEdges));
            Switch(() => state.Searching ? null : state.Browsing.Value, catalog =>
            {
                if (catalog is not null)
                {
                    DiscoverView.Create(state, catalog);
                    return;
                }
                Switch(() => state.Library.Value, library =>
                {
                    if (library is null)
                    {
                        Message(state, "Opening your library…");
                        return;
                    }
                    Switch(() => state.Searching, searching =>
                    {
                        if (searching) SearchPage(state);
                        else Switch(() => state.Shelf.Value, shelf => ShelfPage(state, library, shelf));
                    });
                });
            });
            // A book's details, over everything.
            Switch(() => state.Details.Value, book =>
            {
                if (book is not null) BookDetails.Create(state, book, columnSpan: 2);
            });
            Switch(() => state.CatalogDetails.Value, book =>
            {
                if (book is not null) DiscoverView.Details(state, book, columnSpan: 2);
            });
            // Over everything, taking no input: where the files go.
            Show(() => dropping.Value, () => Box(columnSpan: 2, margin: 4, borderWidth: 3, cornerRadius: 10,
                borderBrush: Themed(t => t.Accent), accessibilityHidden: true));
        });
    }

    private static void Sidebar(AppState state)
    {
        var window = UseWindow();
        // Below the window's buttons, where the title bar is overlaid.
        Grid(rows: [Auto, Fill(), Auto], rowSpacing: 8, background: Themed(Palette.Sidebar), focusOnPress: false,
            padding: Bind(() => new Thickness(10, MathF.Max(16, window.SafeArea.Top + 10), 10, 12)), content: () =>
            {
                SearchBox(state.Search, placeholder: "Search Library", selectAllOnFocus: true, enabled: Bind(() => state.Library.Value is not null),
                    accessibilityLabel: "Search Library");
                ScrollView(row: 1, content: () => Places(state));
                Grid(row: 2, columns: [Fill(), Auto], columnSpacing: 2, content: () =>
                {
                    Button(style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, accessibilityLabel: "Add Books",
                        focusOnPress: false, enabled: Bind(() => state.Library.Value is not null), onClick: () => _ = state.AddBooks(window),
                        content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                        {
                            Icon(Icons.Plus, size: 14, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
                            Label("Add Books…", verticalAlignment: Alignment.Center);
                        }));
                    Button(column: 1, style: ButtonStyle.Borderless, accessibilityLabel: "Add a Folder of Books", toolTip: "Add a Folder of Books…",
                        focusOnPress: false, enabled: Bind(() => state.Library.Value is not null), onClick: () => _ = state.AddFolder(window),
                        content: () => Icon(Icons.Folder, size: 14, foreground: Themed(Palette.Secondary)));
                });
            });
    }

    /// <summary>A place the sidebar shows: a shelf of the library, or a catalog to find books in.</summary>
    private abstract record Place
    {
        public sealed record OnShelf(Shelf Shelf) : Place;

        public sealed record InCatalog(CatalogBrowser Catalog) : Place;
    }

    /// <summary>
    /// The shelves, each with how many books are on it, and the catalogs, each with how many of its books are coming:
    /// one stop for Tab, the arrow keys showing another; none is chosen during a search, and showing one ends it.
    /// </summary>
    private static void Places(AppState state)
    {
        var chosen = new Binding<Place?>(
            () => state.Searching ? null : state.Browsing.Value is { } catalog ? new Place.InCatalog(catalog) : new Place.OnShelf(state.Shelf.Value),
            place =>
            {
                if (place is Place.InCatalog inCatalog) state.Browse(inCatalog.Catalog);
                else if (place is Place.OnShelf onShelf) state.ShowShelf(onShelf.Shelf);
            });
        NavigationList(accessibilityLabel: "Places", content: () =>
        {
            NavigationHeader("Library");
            Shelf(Books.Shelf.ReadingNow, "Reading Now", BooksIcons.ReadingNow);
            Shelf(Books.Shelf.Library, "All Books", BooksIcons.Library);
            Shelf(Books.Shelf.Finished, "Finished", BooksIcons.Finished);
            NavigationHeader("Discover");
            foreach (var catalog in state.Catalogs)
            {
                var coming = Bind(() => state.Downloads.Value?.All.Count(d => d.Book.Source == catalog.Catalog.Source && d.Active) ?? 0);
                // Read as the catalog, and how many of its books are coming.
                NavigationItem(chosen, new Place.InCatalog(catalog), catalog.Catalog.Name, icon: BooksIcons.Catalog,
                    count: Bind<int?>(() => coming.Value > 0 ? coming.Value : null),
                    accessibilityLabel: Bind(() => coming.Value switch
                    {
                        0 => catalog.Catalog.Name,
                        1 => $"{catalog.Catalog.Name}, 1 book coming",
                        var n => $"{catalog.Catalog.Name}, {n} books coming",
                    }));
            }
        });

        void Shelf(Shelf shelf, string name, VectorIcon icon) =>
            NavigationItem(chosen, new Place.OnShelf(shelf), name, icon: icon,
                count: Bind<int?>(() => state.BooksOn(shelf).Length is > 0 and var count ? count : null));
    }

    private static void Message(AppState state, string text) =>
        StackPanel(column: 1, spacing: 8, padding: new Thickness(32, 48), content: () =>
        {
            Label(text, foreground: Themed(Palette.Secondary));
            Problem(state);
        });

    /// <summary>
    /// What went wrong, if something did, in red; in <paramref name="row"/> when it is put in a grid, and in its place
    /// among the others when not. Assistive technology reads it as the words shown, and reads each new one out as it
    /// comes, as the user doesn't go looking for it.
    /// </summary>
    private static void Problem(AppState state, int? row = null)
    {
        Problems.Announce(() => state.Problem.Value);
        Show(() => state.Problem.Value is not null, () =>
            Label(() => state.Problem.Value ?? "", row: row, wrapping: TextWrapping.Wrap, foreground: Themed(Palette.ProblemText)));
    }

    private static void ShelfPage(AppState state, BookLibrary library, Shelf shelf)
    {
        var window = UseWindow();
        var books = Bind(() => state.BooksOn(shelf));
        Grid(column: 1, rows: [Auto, Auto, Fill()], rowSpacing: 12,
            padding: Bind(() => new Thickness(32, MathF.Max(20, window.SafeArea.Top + 6), 0, 0)), content: () =>
            {
                Header(state, shelf, books);
                Problem(state, row: 1);
                Show(() => books.Value.IsEmpty,
                    () => Empty(state, library, shelf, row: 2),
                    () =>
                    {
                        if (shelf == Shelf.ReadingNow) Cards(state, books, row: 2);
                        else CoverGrid(state, books, row: 2);
                    });
            });
    }

    /// <summary>
    /// The books the search finds, on the grid as on a shelf and in the same order, and under them the catalogs to look in
    /// for what the library doesn't have.
    /// </summary>
    private static void SearchPage(AppState state)
    {
        var window = UseWindow();
        var books = Bind(state.Found);
        var query = Bind(() => state.Search.Value.Trim());
        Grid(column: 1, rows: [Auto, Auto, Fill()], rowSpacing: 12,
            padding: Bind(() => new Thickness(32, MathF.Max(20, window.SafeArea.Top + 6), 0, 0)), content: () =>
            {
                PageHeader(Bind(() => $"Results for “{query.Value}”"),
                    subtitle: Bind(() => books.Value.Length switch { 0 => "No books in your library", 1 => "1 book", var n => $"{n} books" }),
                    margin: new Thickness(0, 0, 32, 0), content: () => Order(state));
                // Where else to look: each catalog, searched for the same words.
                StackPanel(row: 1, orientation: Orientation.Horizontal, spacing: 8, focusOnPress: false, content: () =>
                {
                    // Those that can be searched now (Standard Ebooks only for a Patrons Circle member).
                    foreach (var catalog in state.Catalogs)
                    {
                        Show(() => catalog.CanSearch.Value, () =>
                            Button(style: ButtonStyle.Standard, accessibilityLabel: Bind(() => $"Search {catalog.Catalog.Name} for “{query.Value}”"),
                                onClick: () => _ = state.SearchCatalog(catalog, query.Peek()),
                                content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
                                {
                                    Icon(BooksIcons.Catalog, size: 13, foreground: Themed(Palette.AccentMark), verticalAlignment: Alignment.Center);
                                    Label($"Search {catalog.Catalog.Name}", fontSize: 12, verticalAlignment: Alignment.Center);
                                })));
                    }
                });
                Show(() => !books.Value.IsEmpty, () => CoverGrid(state, books, row: 2));
            });
    }

    /// <summary>
    /// A shelf with no books on it: what shows there once there are, and in an empty library a way to add some.
    /// </summary>
    private static void Empty(AppState state, BookLibrary library, Shelf shelf, int row)
    {
        var window = UseWindow();
        var none = library.Books.Peek().IsEmpty;
        EmptyState(none ? "No Books Yet" : shelf switch { Shelf.ReadingNow => "Nothing Being Read", Shelf.Finished => "Nothing Finished", _ => "No Books Yet" },
            message: none ? "Add EPUB books or a folder of them, or open one with Books." : shelf switch
            {
                Shelf.ReadingNow => "Books you start reading show here.",
                Shelf.Finished => "Books you read to the end show here.",
                _ => "Books you add show here.",
            },
            icon: shelf switch { Shelf.ReadingNow => BooksIcons.ReadingNow, Shelf.Finished => BooksIcons.Finished, _ => BooksIcons.Library },
            row: row, margin: new Thickness(0, 0, 32, 48), content: () =>
            {
                if (none)
                {
                    StackPanel(orientation: Orientation.Horizontal, spacing: 8, horizontalAlignment: Alignment.Center, content: () =>
                    {
                        Button("Add Books…", onClick: () => _ = state.AddBooks(window));
                        Button("Add a Folder…", onClick: () => _ = state.AddFolder(window));
                    });
                }
            });
    }

    /// <summary>The shelf's name and how many books are on it, and for the library the order they are in.</summary>
    private static void Header(AppState state, Shelf shelf, Computed<ImmutableArray<Book>> books) =>
        PageHeader(shelf switch { Shelf.ReadingNow => "Reading Now", Shelf.Finished => "Finished", _ => "All Books" },
            subtitle: Bind(() => books.Value.Length == 1 ? "1 book" : $"{books.Value.Length} books"), margin: new Thickness(0, 0, 32, 0),
            content: () =>
            {
                if (shelf != Shelf.ReadingNow) Order(state);
            });

    /// <summary>The order the books are in: most recent first, or by title or author.</summary>
    private static void Order(AppState state) =>
        SegmentedControl(state.Order, [BookOrder.Recent, BookOrder.Title, BookOrder.Author], itemText: static order => order.ToString(),
            width: 210, focusOnPress: false, accessibilityLabel: "Sort by");

    /// <summary>The covers on a grid, as many to a row as fit, made only as they come into view.</summary>
    private static void CoverGrid(AppState state, Computed<ImmutableArray<Book>> books, int row)
    {
        // Each row as tall as its tiles ask for, which is the same for all (see Tile).
        VirtualList(Bind(() => books.Value.Length), row: row, itemWidth: CoverWidth, columnSpacing: CoverSpacing,
            padding: new Thickness(0, 8, 32, 0), accessibilityLabel: "Books", template: index =>
            {
                var book = Bind(() => index.Value < books.Value.Length ? books.Value[index.Value] : null);
                Tile(state, book);
            });
    }

    /// <summary>
    /// A book on the grid: its cover, title and authors (opening it with a click), and under them how far it is read
    /// and a button for its details. The grid makes it an item of its list, read as the book's title.
    /// </summary>
    /// <remarks>
    /// The title keeps two lines' room and the authors one however long they are, so every tile is as tall as the
    /// others and the line at their feet is level along the row.
    /// </remarks>
    private static void Tile(AppState state, Computed<Book?> book)
    {
        Element? tile = null;
        tile = StackPanel(width: CoverWidth, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Start,
            margin: new Thickness(0, 0, 0, TileGap), accessibilityLabel: Bind(() => book.Value?.Title ?? ""),
            contextMenu: () => BookMenu(state, book, tile), content: () =>
        {
            // Read as what it shows: the title and authors.
            Button(style: ButtonStyle.Plain, onClick: () => Open(state, book), dragSource: () => FileDrag(state, book), content: () => TileText(
                () => BookCover.Create(state, book, CoverWidth, CoverHeight), () => book.Value?.Title ?? "", () => book.Value?.Byline ?? ""));
            Flex(alignItems: Alignment.Center, margin: new Thickness(0, TileFootGap, 0, 0), content: () =>
            {
                Label(() => Status(book.Value), fontSize: 11, fontWeight: 600, maxLines: 1,
                    accessibilityLabel: Bind(() => Spoken(Status(book.Value))),
                    foreground: Themed(t => book.Value is { } b && b.Position.Value is null ? Palette.AccentText(t) : Palette.Secondary(t)));
                Spacer();
                MoreButton(state, book);
            });
        });
    }

    /// <summary>
    /// A tile's cover (made by <paramref name="cover"/>), title (up to two lines) and authors (one), for a book on the
    /// shelf or in a catalog: as tall whatever the book.
    /// </summary>
    public static void TileText(Content cover, Func<string> title, Func<string> byline) =>
        StackPanel(content: () =>
        {
            cover();
            // The room of two lines of title and one of authors, kept whatever the book has, so that tiles are as tall
            // as each other and their feet level; the title and authors stand together at its top. The empty labels
            // keep the room and draw nothing (nor are they read).
            Box(margin: new Thickness(0, 10, 0, 0), content: () =>
            {
                StackPanel(content: () =>
                {
                    Label("", fontSize: 13, fontWeight: 600, minLines: 2);
                    Label("", fontSize: 12, minLines: 1, margin: new Thickness(0, 2, 0, 0));
                });
                StackPanel(verticalAlignment: Alignment.Start, content: () =>
                {
                    Label(title, fontSize: 13, fontWeight: 600, maxLines: 2);
                    Label(byline, fontSize: 12, maxLines: 1, foreground: Themed(Palette.Secondary), margin: new Thickness(0, 2, 0, 0));
                });
            });
        });

    /// <summary>The button that shows a book's details.</summary>
    private static void MoreButton(AppState state, Computed<Book?> book, Thickness? margin = null,
        Alignment horizontalAlignment = Alignment.Stretch, Alignment verticalAlignment = Alignment.Center) =>
        Button(style: ButtonStyle.Borderless, margin: margin, padding: new Thickness(6, 4),
            horizontalAlignment: horizontalAlignment, verticalAlignment: verticalAlignment, accessibilityLabel: Bind(() => $"About {book.Value?.Title}"),
            onClick: () => state.Details.Value = book.Peek(), content: () => Icon(Icons.More, size: 14, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center));

    /// <summary>
    /// A book's context menu: reading it, its details, its file (shown in the system's file manager, or shared with the system's share
    /// menu, pointing at <paramref name="shownFor"/>, the book's tile or card), and copying its cover.
    /// </summary>
    private static void BookMenu(AppState state, Computed<Book?> book, Element? shownFor)
    {
        var window = UseWindow();
        MenuItem(Bind(() => book.Value?.Position.Value is null ? "Read" : "Continue Reading"), onClick: () => Open(state, book));
        MenuItem("Get Info", onClick: () => state.Details.Value = book.Peek());
        MenuSeparator();
        MenuItem(window.SystemNames.RevealFile, onClick: () =>
        {
            if (book.Peek() is { } shown && state.Library.Peek() is { } library) _ = window.RevealFile(library.PathOf(shown));
        });
        MenuItem("Share…", visible: window.SupportsSharing, onClick: () =>
        {
            if (book.Peek() is { } shown && state.Library.Peek() is { } library && shownFor is { Window: not null })
                _ = window.ShareAsync(new ShareContent { Files = [library.PathOf(shown)] }, shownFor);
        });
        MenuItem("Copy Cover", enabled: Bind(() => book.Value?.HasCover == true), onClick: () =>
        {
            if (book.Peek() is { } shown) _ = state.CopyCover(window, shown);
        });
    }

    /// <summary>
    /// The book dragged by its cover: its file, which a drop in the Finder (or another app that takes files) copies.
    /// Nothing in the app takes it; a book whose file has gone from the library drags nothing.
    /// </summary>
    private static DragData? FileDrag(AppState state, Computed<Book?> book) =>
        book.Peek() is { } shown && state.Library.Peek() is { } library && library.PathOf(shown) is var file && File.Exists(file)
            ? new DragData { Content = new ClipboardContent { Files = [file] }, Allowed = DropEffects.Copy, AllowedWithin = DropEffects.None }
            : null;

    private static void Open(AppState state, Computed<Book?> book)
    {
        if (book.Peek() is { } shown) _ = state.OpenBook(shown);
    }

    /// <summary>The books being read, each on a card with a larger cover, its progress as a bar, and where to go on.</summary>
    private static void Cards(AppState state, Computed<ImmutableArray<Book>> books, int row)
    {
        VirtualList(Bind(() => books.Value.Length), row: row, itemWidth: CardWidth, columnSpacing: CardSpacing,
            padding: new Thickness(0, 8, 32, 0), accessibilityLabel: "Books", template: index =>
            {
                var book = Bind(() => index.Value < books.Value.Length ? books.Value[index.Value] : null);
                Card(state, book);
            });
    }

    private const float CardWidth = 340, CardSpacing = 20;

    /// <summary>
    /// A book being read, on a card as tall as its cover: the title and author at the top, how far it is read at the
    /// bottom, and the button for its details in the corner.
    /// </summary>
    private static void Card(AppState state, Computed<Book?> book)
    {
        Element? card = null;
        card = Box(verticalAlignment: Alignment.Start, margin: new Thickness(0, 0, 0, CardSpacing), cornerRadius: 12,
            background: Themed(Palette.Card), borderWidth: Themed(Palette.CardEdge), borderBrush: Themed(t => t.Border),
            accessibilityLabel: Bind(() => book.Value?.Title ?? ""),
            contextMenu: () => BookMenu(state, book, card), content: () =>
            {
                Button(style: ButtonStyle.Plain, cornerRadius: 12,
                    // Read as the book, its author and how far it is read; what is in it says no more.
                    accessibilityLabel: Bind(() => book.Value is { } shown ? $"{shown.Title}, {shown.Byline}, {Spoken(Status(shown))}" : ""),
                    onClick: () => Open(state, book), dragSource: () => FileDrag(state, book), content: () =>
                        Flex(spacing: 16, padding: 14, content: () =>
                        {
                            BookCover.Create(state, book, 100, 150, verticalAlignment: Alignment.Center);
                            // Takes the rest of the card's width, the cover's height; clear of the button for its details.
                            Flex(orientation: Orientation.Vertical, grow: 1, margin: new Thickness(0, 0, 24, 0), content: () =>
                            {
                                Label(() => book.Value?.Title ?? "", fontSize: 15, fontWeight: 650, maxLines: 2);
                                Label(() => book.Value?.Byline ?? "", fontSize: 12, maxLines: 1, foreground: Themed(Palette.Secondary),
                                    margin: new Thickness(0, 3, 0, 0));
                                Spacer();
                                // The card's button reads how far the book is read, so the bar adds nothing to hear.
                                ProgressBar(Bind(() => book.Value?.Progress.Value ?? 0), accessibilityHidden: true);
                                Label(() => $"{Status(book.Value)} · Continue", fontSize: 11, fontWeight: 600,
                                    foreground: Themed(Palette.Secondary), margin: new Thickness(0, 6, 0, 0));
                            });
                        }));
                MoreButton(state, book, margin: new Thickness(0, 0, 8, 8), horizontalAlignment: Alignment.End, verticalAlignment: Alignment.End);
            });
    }

    /// <summary>The status as it is read out: in words, not capitals.</summary>
    private static string Spoken(string status) => status switch
    {
        "NEW" => "New",
        "FINISHED" => "Finished",
        "" => "",
        _ => $"{status} read",
    };

    /// <summary>How far a book is read, in a word or a number: new, a percentage, or finished.</summary>
    public static string Status(Book? book)
    {
        if (book is null) return "";
        if (book.Position.Value is null) return "NEW";
        var progress = book.Progress.Value;
        if (progress >= AppState.FinishedProgress) return "FINISHED";
        return $"{Math.Max(1, (int)Math.Round(progress * 100))}%";
    }
}
