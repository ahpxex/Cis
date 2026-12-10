using System.Globalization;
using Cis.Books.Online;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>
/// A catalog of free books, as the store in Apple Books shows one: its name and a search, then the covers of the books
/// it features or found, more coming as the grid is scrolled to its end. Under each book a button gets it: while it
/// comes, a ring fills with its progress (a click stops it); once it is in the library, the button reads it. A catalog
/// that can't be searched has no search box; Standard Ebooks says how its Patrons Circle members can search it, and
/// lets them sign in.
/// </summary>
public static class DiscoverView
{
    public static void Create(AppState state, CatalogBrowser catalog)
    {
        var window = UseWindow();
        var membership = catalog.Catalog == state.StandardEbooks;
        Grid(column: 1, rows: membership ? [Auto, Auto, Auto, Fill()] : [Auto, Auto, Fill()], rowSpacing: 12,
            padding: Bind(() => new Thickness(32, MathF.Max(20, window.SafeArea.Top + 6), 0, 0)), content: () =>
            {
                Header(catalog);
                if (membership) Membership(state, row: 1);
                var next = membership ? 2 : 1;
                Problem(catalog, row: next);
                Results(state, catalog, row: next + 1);
            });
    }

    private static void Header(CatalogBrowser catalog)
    {
        Grid(columns: [Fill(), Auto], columnSpacing: 12, margin: new Thickness(0, 0, 32, 0), content: () =>
        {
            StackPanel(spacing: 2, content: () =>
            {
                Label(catalog.Catalog.Name, fontSize: 26, fontWeight: 700);
                Label(() => Count(catalog), fontSize: 12, foreground: Themed(Palette.Secondary));
            });
            Show(() => catalog.CanSearch.Value, () =>
                TextBox(catalog.Query, column: 1, placeholder: $"Search {catalog.Catalog.Name}", width: 260, verticalAlignment: Alignment.End,
                    accessibilityLabel: $"Search {catalog.Catalog.Name}", onSubmit: () => _ = catalog.Search(catalog.Query.Peek())));
        });
    }

    /// <summary>
    /// Standard Ebooks' Patrons Circle: signed in, who as and a way out; signed out, what only members can do and a
    /// way in (their email address, no password).
    /// </summary>
    private static void Membership(AppState state, int row) =>
        Grid(row: row, margin: new Thickness(0, 0, 32, 0), content: () =>
            Show(() => state.Patron.Value is not null, () => SignedIn(state), () => SignedOut(state)));

    private static void SignedIn(AppState state) =>
        Grid(columns: [Fill(), Auto], columnSpacing: 12, content: () =>
        {
            Label(() => $"Signed in to the Patrons Circle as {state.Patron.Value}: everything Standard Ebooks has can be searched.",
                wrapping: TextWrapping.Wrap, fontSize: 12, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
            Button("Sign Out", column: 1, onClick: state.SignOut);
        });

    private static void SignedOut(AppState state)
    {
        var editing = new Signal<bool>(false);
        var address = new Signal<string>("");
        // Escape in the box does what the button does, and neither while the address is being checked.
        void Cancel()
        {
            if (state.SigningIn.Peek()) return;
            editing.Value = false;
            state.SignInProblem.Value = null;
        }
        StackPanel(spacing: 6, content: () =>
        {
            Show(() => editing.Value,
                () => Grid(columns: [Auto, Auto, Auto], columnSpacing: 8, horizontalAlignment: Alignment.Start, content: () =>
                {
                    // Left enabled while the address is checked, so it keeps the keyboard if the address is refused (a second
                    // submit meanwhile is ignored).
                    TextBox(address, placeholder: "Patrons Circle email address", width: 260, autoFocus: true, accessibilityLabel: "Patrons Circle email address",
                        onSubmit: () => _ = state.SignIn(address.Peek()),
                        onCancel: Cancel);
                    Button(() => state.SigningIn.Value ? "Signing In…" : "Sign In", column: 1, enabled: Bind(() => !state.SigningIn.Value),
                        onClick: () => _ = state.SignIn(address.Peek()));
                    Button("Cancel", column: 2, enabled: Bind(() => !state.SigningIn.Value), onClick: Cancel);
                }),
                () => Grid(columns: [Fill(), Auto], columnSpacing: 12, content: () =>
                {
                    Label("These are Standard Ebooks’ newest books. Members of its Patrons Circle can search everything it has. Standard Ebooks is made by volunteers and paid for by donations: if you can, give at standardebooks.org/donate.",
                        wrapping: TextWrapping.Wrap, fontSize: 12, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
                    Button("Sign In…", column: 1, onClick: () => editing.Value = true);
                }));
            Show(() => state.SignInProblem.Value is not null, () =>
                Label(() => state.SignInProblem.Value ?? "", wrapping: TextWrapping.Wrap, fontSize: 12, foreground: Palette.Problem));
        });
    }

    /// <summary>What the books shown are: those featured, or how many a search found.</summary>
    private static string Count(CatalogBrowser catalog)
    {
        if (catalog.Searched.Value is not { } searched) return "";
        if (searched.Length == 0) return catalog.Catalog.Featuring;
        if (catalog.Loading.Value && catalog.Books.Value.IsEmpty) return $"Searching for “{searched}”…";
        var total = catalog.Total.Value ?? catalog.Books.Value.Length;
        return total == 1 ? $"1 book for “{searched}”" : string.Create(CultureInfo.InvariantCulture, $"{total:N0} books for “{searched}”");
    }

    private static void Problem(CatalogBrowser catalog, int row) =>
        Show(() => catalog.Problem.Value is not null, () =>
            Grid(row: row, columns: [Fill(), Auto], columnSpacing: 12, margin: new Thickness(0, 0, 32, 0), content: () =>
            {
                Label(() => catalog.Problem.Value ?? "", wrapping: TextWrapping.Wrap, foreground: Palette.Problem, verticalAlignment: Alignment.Center);
                Button("Try Again", column: 1, onClick: () => _ = catalog.Retry());
            }));

    private static void Results(AppState state, CatalogBrowser catalog, int row)
    {
        Show(() => catalog.Books.Value.IsEmpty,
            () => Label(() => Empty(catalog), row: row, wrapping: TextWrapping.Wrap, foreground: Themed(Palette.Secondary),
                margin: new Thickness(0, 24, 32, 0)),
            // One more cell at the end while more is coming or can be had: shown, it asks for the next page.
            // Each row as tall as its tiles ask for, which is the same for all (see Tile).
            () => VirtualList(Bind(() => catalog.Books.Value.Length + (catalog.HasMore.Value || catalog.Loading.Value ? 1 : 0)),
                row: row, itemWidth: LibraryView.CoverWidth, columnSpacing: LibraryView.CoverSpacing,
                padding: new Thickness(0, 8, 32, 0), accessibilityLabel: "Books", template: index =>
                {
                    var book = Bind(() => index.Value < catalog.Books.Value.Length ? catalog.Books.Value[index.Value] : null);
                    // Read as the book's title, or as more coming.
                    Box(width: LibraryView.CoverWidth, horizontalAlignment: Alignment.Center,
                        accessibilityLabel: Bind(() => book.Value?.Title ?? (catalog.Loading.Value ? "Loading more books" : "More books")),
                        content: () => Show(() => book.Value is not null, () => Tile(state, book), () => More(catalog)));
                }));
    }

    private static string Empty(CatalogBrowser catalog)
    {
        if (catalog.Loading.Value) return "Loading…";
        if (catalog.Problem.Value is not null) return "";
        return catalog.Searched.Value is { Length: > 0 } searched ? $"No books found for “{searched}”." : "";
    }

    /// <summary>The cell after the last book: shown, it asks for the next page, and says so while it comes.</summary>
    private static void More(CatalogBrowser catalog)
    {
        var dispatcher = UseWindow().Dispatcher;
        // Asked for after the build that showed it, not inside it; a failure stops asking until the user tries again.
        _ = new Effect(() =>
        {
            if (catalog.HasMore.Value && !catalog.Loading.Value && catalog.Problem.Value is null) dispatcher.Post(() => _ = catalog.More());
        });
        Label(() => catalog.Loading.Value ? "Loading more…" : "", width: LibraryView.CoverWidth, height: LibraryView.CoverHeight,
            textAlignment: TextAlignment.Center, verticalAlignment: Alignment.Start, padding: new Thickness(0, 90, 0, 0),
            fontSize: 12, foreground: Themed(Palette.Secondary));
    }

    /// <summary>
    /// A book of the catalog: its cover, title and authors (its details with a click), and at the foot of its cell the
    /// button that gets it, level with the others on its row however long the title (the tile is as tall as the
    /// shelf's, see <see cref="LibraryView.TileText"/>). A download that failed says so beside the button; its details
    /// say why.
    /// </summary>
    private static void Tile(AppState state, Computed<CatalogBook?> book)
    {
        var failed = Bind(() => StandingOf(state, book.Value) == Standing.Failed);
        StackPanel(verticalAlignment: Alignment.Start, margin: new Thickness(0, 0, 0, LibraryView.TileGap), content: () =>
        {
            Button(style: ButtonStyle.Plain, accessibilityLabel: Bind(() => $"About {book.Value?.Title}"), onClick: () => state.CatalogDetails.Value = book.Peek(),
                content: () => LibraryView.TileText(
                    () => BookCover.Create(state, book, LibraryView.CoverWidth, LibraryView.CoverHeight),
                    () => book.Value?.Title ?? "", () => book.Value?.Byline ?? ""));
            Flex(spacing: 8, alignItems: Alignment.Center, margin: new Thickness(0, LibraryView.TileFootGap, 0, 0), content: () =>
            {
                GetButton(state, book);
                Show(() => failed.Value, () =>
                    Label("Failed", fontSize: 11, maxLines: 1, foreground: Palette.Problem,
                        accessibilityLabel: Bind(() => $"Failed: {DownloadOf(state, book.Value)?.Problem.Value}")));
            });
        });
    }

    /// <summary>What a catalog's book is to the library now: not there, coming, or there.</summary>
    private enum Standing
    {
        Get,
        Coming,
        Adding,
        Failed,
        Owned,
    }

    /// <summary>The download of <paramref name="book"/>, if one was asked for. Reactive.</summary>
    private static Download? DownloadOf(AppState state, CatalogBook? book)
    {
        if (book is null || state.Downloads.Value is not { } downloads) return null;
        // A new download is told by the list growing.
        _ = downloads.All.Value;
        return downloads.Find(book);
    }

    private static Standing StandingOf(AppState state, CatalogBook? book)
    {
        if (book is null) return Standing.Get;
        if (state.Owned(book) is not null) return Standing.Owned;
        return DownloadOf(state, book)?.Status.Value switch
        {
            DownloadStatus.Waiting or DownloadStatus.Downloading => Standing.Coming,
            DownloadStatus.Adding => Standing.Adding,
            DownloadStatus.Failed => Standing.Failed,
            _ => Standing.Get,
        };
    }

    /// <summary>
    /// Get, the download's progress (a click stops it), or Read: the one button a catalog's book has, which stays the
    /// same button as it changes (so the keyboard stays on it). After a download failed it is Try Again.
    /// </summary>
    public static void GetButton(AppState state, IReadOnlySignal<CatalogBook?> book, int? row = null, int? column = null)
    {
        var standing = Bind(() => StandingOf(state, book.Value));
        var download = Bind(() => DownloadOf(state, book.Value));
        // As tall whatever it shows (the ring is the tallest), so that a download starting moves nothing.
        Button(row: row, column: column, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Center, minHeight: RingSize + 8,
                style: Bind(() => standing.Value switch
                {
                    Standing.Owned => ButtonStyle.Accent,
                    Standing.Coming or Standing.Adding => ButtonStyle.Borderless,
                    _ => ButtonStyle.Standard,
                }),
                padding: Bind(() => standing.Value == Standing.Coming ? new Thickness(4) : new Thickness(12, 4)),
                // Not disabled while the book is added: that would take the keyboard from it (a click does nothing then).
                enabled: Bind(() => state.Downloads.Value is not null),
                accessibilityLabel: Bind(() => (standing.Value switch
                {
                    Standing.Owned => "Read ",
                    Standing.Coming => "Stop getting ",
                    Standing.Adding => "Adding ",
                    Standing.Failed => "Try again to get ",
                    _ => "Get ",
                }) + book.Value?.Title + (standing.Value == Standing.Coming ? $", {Spoken(download.Value)}" : "")),
                onClick: () =>
                {
                    if (book.Peek() is not { } shown) return;
                    switch (StandingOf(state, shown))
                    {
                        case Standing.Owned when state.Owned(shown) is { } owned:
                            state.CatalogDetails.Value = null;
                            _ = state.OpenBook(owned);
                            break;
                        case Standing.Coming when download.Peek() is { } coming:
                            state.Downloads.Peek()?.Cancel(coming);
                            break;
                        case Standing.Get or Standing.Failed:
                            _ = state.Get(shown);
                            break;
                    }
                },
                content: () => Switch(() => standing.Value, now =>
                {
                    if (now == Standing.Coming)
                    {
                        var fraction = Bind(() => download.Value is { } d ? (float)d.Fraction : 0f);
                        Paint? ring = null;
                        ring = Paint((context, size) => DrawRing(context, size, fraction.Value, ring!.Theme), width: RingSize, height: RingSize);
                        return;
                    }
                    Label(now switch
                    {
                        Standing.Owned => "Read",
                        Standing.Adding => "Adding…",
                        Standing.Failed => "Try Again",
                        _ => "Get",
                    }, fontWeight: 600, foreground: now switch
                    {
                        Standing.Owned => Colors.White,
                        Standing.Adding => Themed(Palette.Secondary),
                        _ => Palette.Accent,
                    });
                }));
    }

    /// <summary>The size of the ring that shows a download's progress in its button.</summary>
    private const float RingSize = 22;

    private static string Spoken(Download? download) => download?.Status.Value switch
    {
        DownloadStatus.Waiting => "waiting",
        DownloadStatus.Downloading when download.Total.Value is not null => $"{(int)(download.Fraction * 100)}% downloaded",
        _ => "downloading",
    };

    private static void DrawRing(DrawingContext context, Size size, float fraction, Theme theme)
    {
        var center = new Point(size.Width / 2, size.Height / 2);
        var radius = MathF.Min(size.Width, size.Height) / 2 - 1.5f;
        context.DrawCircleOutline(center, radius, 2.5f, Palette.Track(theme));
        if (fraction > 0)
        {
            // From the top, clockwise.
            var angle = MathF.Min(fraction, 0.999f) * MathF.Tau;
            var end = new Point(center.X + radius * MathF.Sin(angle), center.Y - radius * MathF.Cos(angle));
            var arc = new PathBuilder().MoveTo(center.X, center.Y - radius).ArcTo(radius, radius, 0, angle > MathF.PI, true, end).Build();
            context.StrokePath(arc, new StrokeStyle(2.5f, LineCap.Round, LineJoin.Round), Palette.Accent);
        }
        var stop = 3.5f;
        context.FillRectangle(new Rect(center.X - stop, center.Y - stop, stop * 2, stop * 2), Palette.Accent, new CornerRadius(1));
    }

    /// <summary>
    /// A catalog's book on a card over the dimmed catalog: its cover, title and authors, its language, what the catalog
    /// says of it, and the button that gets it. A click around it, Escape or Done puts it away; it is modal, as the
    /// library's book details are.
    /// </summary>
    public static void Details(AppState state, CatalogBook book, int columnSpan)
    {
        const float CardWidth = 620, CoverWidth = 180, CoverHeight = 270;
        var shown = new Signal<CatalogBook?>(book);
        Box(columnSpan: columnSpan, background: new Color(0, 0, 0, 0.32f), accessibilityHidden: true,
            onPointerDown: e =>
            {
                state.CatalogDetails.Value = null;
                e.Handled = true;
            });
        Grid(columnSpan: columnSpan, columns: [CoverWidth, Fill()], rows: [Auto, Auto], columnSpacing: 24, rowSpacing: 20,
            width: CardWidth, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center, padding: 24, cornerRadius: 12,
            background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, accessibilityLabel: $"About {book.Title}",
            modal: true, shadow: new BoxShadow(new Color(0, 0, 0, 0.28f), 0, 12, 36),
            onPointerDown: e => e.Handled = true,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                state.CatalogDetails.Value = null;
                e.Handled = true;
            }, content: () =>
            {
                BookCover.Create(state, shown, CoverWidth, CoverHeight, verticalAlignment: Alignment.Start);
                StackPanel(column: 1, spacing: 4, content: () =>
                {
                    Label(book.Title, fontSize: 22, fontWeight: 700, maxLines: 3);
                    Label(book.Byline, fontSize: 15, maxLines: 2, foreground: Themed(Palette.Secondary));
                    Grid(columns: [Auto, Fill()], rows: [Auto, Auto], columnSpacing: 12, rowSpacing: 3, margin: new Thickness(0, 14, 0, 0), content: () =>
                    {
                        Label("From", fontSize: 12, foreground: Themed(Palette.Secondary));
                        Label(state.Catalogs.FirstOrDefault(c => c.Catalog.Source == book.Source)?.Catalog.Name ?? book.Source, column: 1, fontSize: 12);
                        if (book.Language is { Length: > 0 } language)
                        {
                            Label("Language", row: 1, fontSize: 12, foreground: Themed(Palette.Secondary));
                            Label(BookDetails.LanguageName(language), row: 1, column: 1, fontSize: 12);
                        }
                    });
                    if (!string.IsNullOrWhiteSpace(book.Summary))
                    {
                        ScrollView(maxHeight: 150, margin: new Thickness(0, 12, 0, 0), accessibilityLabel: "Description",
                            content: () => Label(book.Summary, wrapping: TextWrapping.Wrap, fontSize: 13));
                    }
                });
                Grid(row: 1, columnSpan: 2, columns: [Fill(), Auto, Auto], columnSpacing: 8, content: () =>
                {
                    // Why a download failed, beside the button that tries again.
                    Show(() => StandingOf(state, shown.Value) == Standing.Failed, () =>
                        Label(() => DownloadOf(state, shown.Value)?.Problem.Value ?? "", wrapping: TextWrapping.Wrap, fontSize: 12,
                            verticalAlignment: Alignment.Center, foreground: Palette.Problem));
                    GetButton(state, shown, column: 1);
                    Button("Done", column: 2, autoFocus: true, verticalAlignment: Alignment.Start, onClick: () => state.CatalogDetails.Value = null);
                });
            });
    }
}
