using System.Collections.Immutable;
using Cis.Books.Library;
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
        Grid(columns: [SidebarWidth, Fill()], background: Themed(Palette.Shelf), content: () =>
        {
            Sidebar(state);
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
        });
    }

    private static void Sidebar(AppState state)
    {
        var window = UseWindow();
        // Below the window's buttons, where the title bar is overlaid.
        Grid(rows: [Auto, Auto, Auto, Auto, Auto, Fill(), Auto], rowSpacing: 4, background: Themed(Palette.Sidebar), focusOnPress: false,
            padding: Bind(() => new Thickness(10, MathF.Max(16, window.SafeArea.Top + 10), 10, 12)), content: () =>
            {
                SearchBox(state);
                Label("Library", row: 1, fontSize: 11, fontWeight: 600, margin: new Thickness(8, 12, 0, 2), foreground: Themed(Palette.Secondary));
                StackPanel(row: 2, spacing: 2, content: () =>
                {
                    SidebarRow(state, Shelf.ReadingNow, "Reading Now", BooksIcons.ReadingNow);
                    SidebarRow(state, Shelf.Library, "All Books", BooksIcons.Library);
                    SidebarRow(state, Shelf.Finished, "Finished", BooksIcons.Finished);
                });
                Label("Discover", row: 3, fontSize: 11, fontWeight: 600, margin: new Thickness(8, 14, 0, 2), foreground: Themed(Palette.Secondary));
                StackPanel(row: 4, spacing: 2, content: () =>
                {
                    foreach (var catalog in state.Catalogs) CatalogRow(state, catalog);
                });
                Button(row: 6, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Stretch, accessibilityLabel: "Add Books",
                    focusOnPress: false, enabled: Bind(() => state.Library.Value is not null), onClick: () => _ = state.AddBooks(window),
                    content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                    {
                        Icon(Icons.Plus, size: 14, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
                        Label("Add Books…", verticalAlignment: Alignment.Center);
                    }));
            });
    }

    /// <summary>The search box: what is typed in it finds books in the library as it is typed; Escape clears it.</summary>
    private static void SearchBox(AppState state) =>
        Grid(columns: [Auto, Fill()], columnSpacing: 6, padding: new Thickness(8, 5), cornerRadius: 7, background: Themed(Palette.SidebarSelection),
            content: () =>
            {
                Icon(Icons.Search, size: 13, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
                TextBox(state.Search, placeholder: "Search Library", style: TextBoxStyle.Plain, column: 1, selectAllOnFocus: true,
                    enabled: Bind(() => state.Library.Value is not null), onCancel: () => state.Search.Value = "", accessibilityLabel: "Search Library");
            });

    private static void SidebarRow(AppState state, Shelf shelf, string name, VectorIcon icon)
    {
        var shown = Bind(() => !state.Searching && state.Browsing.Value is null && state.Shelf.Value == shelf);
        Button(style: ButtonStyle.Plain, cornerRadius: 6, accessibilityLabel: name, accessibilitySelected: shown, focusOnPress: false,
            background: Themed(t => shown.Value ? Palette.SidebarSelection(t) : Colors.Transparent),
            onClick: () => state.ShowShelf(shelf),
            content: () => Grid(columns: [Auto, Fill(), Auto], columnSpacing: 9, padding: new Thickness(8, 6), content: () =>
            {
                Icon(icon, foreground: Palette.Accent, verticalAlignment: Alignment.Center);
                Label(name, column: 1, verticalAlignment: Alignment.Center);
                Label(() => $"{state.BooksOn(shelf).Length}", column: 2, fontSize: 12, verticalAlignment: Alignment.Center,
                    foreground: Themed(Palette.Secondary), visible: Bind(() => state.BooksOn(shelf).Length > 0));
            }));
    }

    /// <summary>A catalog in the sidebar: shows it, with how many of its books are coming.</summary>
    private static void CatalogRow(AppState state, CatalogBrowser catalog)
    {
        var shown = Bind(() => !state.Searching && state.Browsing.Value == catalog);
        var coming = Bind(() => state.Downloads.Value?.All.Count(d => d.Book.Source == catalog.Catalog.Source && d.Active) ?? 0);
        // Read as the catalog, and how many of its books are coming.
        Button(style: ButtonStyle.Plain, cornerRadius: 6, focusOnPress: false, accessibilitySelected: shown,
            accessibilityLabel: Bind(() => coming.Value switch
            {
                0 => catalog.Catalog.Name,
                1 => $"{catalog.Catalog.Name}, 1 book coming",
                var n => $"{catalog.Catalog.Name}, {n} books coming",
            }),
            background: Themed(t => shown.Value ? Palette.SidebarSelection(t) : Colors.Transparent),
            onClick: () => state.Browse(catalog),
            content: () => Grid(columns: [Auto, Fill(), Auto], columnSpacing: 9, padding: new Thickness(8, 6), content: () =>
            {
                Icon(BooksIcons.Catalog, foreground: Palette.Accent, verticalAlignment: Alignment.Center);
                Label(catalog.Catalog.Name, column: 1, maxLines: 1, verticalAlignment: Alignment.Center);
                Label(() => $"{coming.Value}", column: 2, fontSize: 12, verticalAlignment: Alignment.Center,
                    foreground: Themed(Palette.Secondary), visible: Bind(() => coming.Value > 0));
            }));
    }

    private static void Message(AppState state, string text) =>
        StackPanel(column: 1, spacing: 8, padding: new Thickness(32, 48), content: () =>
        {
            Label(text, foreground: Themed(Palette.Secondary));
            Problem(state);
        });

    /// <summary>What went wrong, if something did, in red.</summary>
    private static void Problem(AppState state) =>
        Show(() => state.Problem.Value is not null, () =>
            Label(() => state.Problem.Value ?? "", wrapping: TextWrapping.Wrap, foreground: Palette.Problem, accessibilityLabel: "Problem"));

    private static void ShelfPage(AppState state, BookLibrary library, Shelf shelf)
    {
        var window = UseWindow();
        var books = Bind(() => state.BooksOn(shelf));
        Grid(column: 1, rows: [Auto, Auto, Fill()], rowSpacing: 12,
            padding: Bind(() => new Thickness(32, MathF.Max(20, window.SafeArea.Top + 6), 0, 0)), content: () =>
            {
                Header(state, shelf, books);
                Problem(state);
                Show(() => books.Value.IsEmpty,
                    () => Label(Empty(shelf, library), row: 2, wrapping: TextWrapping.Wrap, foreground: Themed(Palette.Secondary),
                        margin: new Thickness(0, 24, 32, 0)),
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
                Grid(columns: [Auto, Fill(), Auto], columnSpacing: 12, margin: new Thickness(0, 0, 32, 0), content: () =>
                {
                    StackPanel(spacing: 2, content: () =>
                    {
                        Label(() => $"Results for “{query.Value}”", fontSize: 26, fontWeight: 700, maxLines: 1);
                        Label(() => books.Value.Length switch { 0 => "No books in your library", 1 => "1 book", var n => $"{n} books" },
                            fontSize: 12, foreground: Themed(Palette.Secondary));
                    });
                    StackPanel(column: 2, orientation: Orientation.Horizontal, spacing: 2, verticalAlignment: Alignment.End, focusOnPress: false, content: () =>
                    {
                        OrderButton(state, BookOrder.Recent, "Recent");
                        OrderButton(state, BookOrder.Title, "Title");
                        OrderButton(state, BookOrder.Author, "Author");
                    });
                });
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
                                    Icon(BooksIcons.Catalog, size: 13, foreground: Palette.Accent, verticalAlignment: Alignment.Center);
                                    Label($"Search {catalog.Catalog.Name}", fontSize: 12, verticalAlignment: Alignment.Center);
                                })));
                    }
                });
                Show(() => !books.Value.IsEmpty, () => CoverGrid(state, books, row: 2));
            });
    }

    private static string Empty(Shelf shelf, BookLibrary library) => shelf switch
    {
        _ when library.Books.Peek().IsEmpty => "No books yet. Add EPUB books with “Add Books…”, or open one with Books.",
        Shelf.ReadingNow => "Books you start reading show here.",
        Shelf.Finished => "Books you read to the end show here.",
        _ => "No books yet.",
    };

    /// <summary>The shelf's name and how many books are on it, and for the library the order they are in.</summary>
    private static void Header(AppState state, Shelf shelf, Computed<ImmutableArray<Book>> books)
    {
        Grid(columns: [Auto, Fill(), Auto], columnSpacing: 12, margin: new Thickness(0, 0, 32, 0), content: () =>
        {
            StackPanel(spacing: 2, content: () =>
            {
                Label(shelf switch { Shelf.ReadingNow => "Reading Now", Shelf.Finished => "Finished", _ => "All Books" },
                    fontSize: 26, fontWeight: 700);
                Label(() => books.Value.Length == 1 ? "1 book" : $"{books.Value.Length} books", fontSize: 12, foreground: Themed(Palette.Secondary));
            });
            if (shelf != Shelf.ReadingNow)
            {
                StackPanel(column: 2, orientation: Orientation.Horizontal, spacing: 2, verticalAlignment: Alignment.End, focusOnPress: false, content: () =>
                {
                    OrderButton(state, BookOrder.Recent, "Recent");
                    OrderButton(state, BookOrder.Title, "Title");
                    OrderButton(state, BookOrder.Author, "Author");
                });
            }
        });
    }

    private static void OrderButton(AppState state, BookOrder order, string text) =>
        Button(text, style: Bind(() => state.Order.Value == order ? ButtonStyle.Standard : ButtonStyle.Borderless), focusOnPress: false,
            accessibilityLabel: $"Sort by {text}", accessibilitySelected: Bind(() => state.Order.Value == order), onClick: () => state.Order.Value = order);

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
        StackPanel(width: CoverWidth, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Start,
            margin: new Thickness(0, 0, 0, TileGap), accessibilityLabel: Bind(() => book.Value?.Title ?? ""), content: () =>
        {
            // Read as what it shows: the title and authors.
            Button(style: ButtonStyle.Plain, onClick: () => Open(state, book), content: () => TileText(
                () => BookCover.Create(state, book, CoverWidth, CoverHeight), () => book.Value?.Title ?? "", () => book.Value?.Byline ?? ""));
            Flex(alignItems: Alignment.Center, margin: new Thickness(0, TileFootGap, 0, 0), content: () =>
            {
                Label(() => Status(book.Value), fontSize: 11, fontWeight: 600, maxLines: 1,
                    accessibilityLabel: Bind(() => Spoken(Status(book.Value))),
                    foreground: Themed(t => book.Value is { } b && b.Position.Value is null ? Palette.Accent : Palette.Secondary(t)));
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
        Box(verticalAlignment: Alignment.Start, margin: new Thickness(0, 0, 0, CardSpacing), cornerRadius: 12,
            background: Themed(Palette.Card), accessibilityLabel: Bind(() => book.Value?.Title ?? ""), content: () =>
            {
                Button(style: ButtonStyle.Plain, cornerRadius: 12,
                    // Read as the book, its author and how far it is read; what is in it says no more.
                    accessibilityLabel: Bind(() => book.Value is { } shown ? $"{shown.Title}, {shown.Byline}, {Spoken(Status(shown))}" : ""),
                    onClick: () => Open(state, book), content: () =>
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
