using System.Collections.Immutable;
using Cis.Books.Epub;
using Cis.Books.Imaging;
using Cis.Books.Library;
using Cis.Books.Online;
using Cis.Books.Reading;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.Threading;
using Cis.UI;

namespace Cis.Books;

/// <summary>Which of the library's shelves the window shows.</summary>
public enum Shelf
{
    /// <summary>The books being read, and those added lately.</summary>
    ReadingNow,

    /// <summary>Every book.</summary>
    Library,

    /// <summary>The books read to the end.</summary>
    Finished,
}

/// <summary>The order the library's books are shown in.</summary>
public enum BookOrder
{
    /// <summary>The ones read or added most lately first.</summary>
    Recent,
    Title,
    Author,
}

/// <summary>
/// The app's state, apart from its controls: the library once it is open, the book being read, and what went wrong
/// if something did. Starts opening the library when made; on the UI thread.
/// </summary>
public sealed class AppState : IDisposable
{
    private readonly Dispatcher _dispatcher;
    // Cancelled as the state closes: what is fetched for it (a sign-in, the catalogs' covers) stops there. Never
    // disposed: it has no timer, and the tokens it handed out stay good to ask.
    private readonly CancellationTokenSource _closing = new();
    private Task<StoredLibrary>? _libraryReading;
    private Task? _libraryClosing;
    private readonly FontLibrary _fonts;
    // Books closed whose files may still be closing, which closing the app waits for.
    private readonly List<Task> _closingBooks = [];
    private readonly ISecretStore? _secrets;
    private readonly string _patronAccount;
    // The secret store's work under way (reading, keeping or forgetting the address), which closing the app waits for
    // to be done, however it went (its caller told the user): tasks that need no UI thread, each started once the one
    // before is done, so the last asked is what is kept.
    private readonly List<Task> _keeping = [];
    private Task _lastKeeping = Task.CompletedTask;
    // Counts the user's signing in and out, so the address read at the start doesn't undo one made meanwhile.
    private int _patronChanges;

    /// <param name="fonts">The fonts books are set in: the app's.</param>
    /// <param name="imports">
    /// Files to add to the library once it is open, by their full paths (those the app was started with), as
    /// <see cref="OpenFiles"/> adds them: one book alone is opened to read as well.
    /// </param>
    /// <param name="http">What the catalogs, covers and downloads are fetched through: the network unless given (tests give a server in memory).</param>
    /// <param name="secrets">Where the Patrons Circle address is kept (the system's keychain); null where there is none, so it is kept for a run alone.</param>
    public AppState(string folder, Dispatcher dispatcher, FontLibrary fonts, IReadOnlyList<string> imports, HttpMessageHandler? http = null, ISecretStore? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(imports);
        _dispatcher = dispatcher;
        _fonts = fonts;
        _secrets = secrets;
        // The library's own, so a scratch library (a test's, a walk's) never meets the user's address.
        _patronAccount = Path.GetFullPath(folder);
        Http = MakeClient(http);
        StandardEbooks = new StandardEbooksCatalog(Http);
        Catalogs = [new CatalogBrowser(new GutendexCatalog(Http), dispatcher), new CatalogBrowser(StandardEbooks, dispatcher)];
        RemoteCovers = new ScaledBitmaps<Uri, Uri>(ReadRemoteCover, dispatcher, Covers.MaxCoverPixels, concurrency: 4, maxWaiting: 48, budget: 48L << 20);
        Opening = Open(folder, dispatcher, imports);
    }

    /// <summary>The name the app gives servers it asks things of: what it is, nothing of who uses it.</summary>
    public const string UserAgent = "CisBooks/0.1";

    /// <summary>The largest cover read from a catalog.</summary>
    public const int MaxRemoteCoverBytes = 8 << 20;

    private static HttpClient MakeClient(HttpMessageHandler? handler)
    {
        var client = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(20),
            })
            : new HttpClient(handler, disposeHandler: false);
        client.Timeout = TimeSpan.FromSeconds(60);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    /// <summary>Reads a catalog's cover: none if the server has none there; a failure to reach it is tried again later.</summary>
    private async Task<byte[]?> ReadRemoteCover(Uri uri)
    {
        try
        {
            return await CatalogHttp.Get(Http, uri, "The cover's server", _closing.Token, MaxRemoteCoverBytes).ConfigureAwait(false);
        }
        catch (CatalogException ex) when (ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        {
            return null;
        }
    }

    /// <summary>What the catalogs, covers and downloads are fetched through.</summary>
    public HttpClient Http { get; }

    /// <summary>The catalogs books can be found and downloaded from, as the sidebar lists them.</summary>
    public ImmutableArray<CatalogBrowser> Catalogs { get; }

    /// <summary>Standard Ebooks, among <see cref="Catalogs"/>: the one with an account to sign in to.</summary>
    public StandardEbooksCatalog StandardEbooks { get; }

    /// <summary>
    /// The preference an older version kept a Patrons Circle member's address under, in the library's database: moved to
    /// the secret store (<see cref="PatronService"/>) and erased from the database as the library opens.
    /// </summary>
    public const string PatronPreference = "standardebooks.patron";

    /// <summary>
    /// The service the Patrons Circle address is kept for in the secret store (the system's keychain), with the
    /// library's folder as the account: the address is the member's whole credential, so it isn't kept in the library.
    /// </summary>
    public const string PatronService = "Cis Books: Standard Ebooks Patrons Circle";

    /// <summary>Whether a Patrons Circle address is being checked with Standard Ebooks.</summary>
    public Signal<bool> SigningIn { get; } = new(false);

    /// <summary>
    /// Why the last sign-in didn't take, or why the address couldn't be kept or forgotten for next time, in words for the
    /// user; null if all went as asked or nothing was.
    /// </summary>
    public Signal<string?> SignInProblem { get; } = new(null);

    /// <summary>The Patrons Circle member's address Standard Ebooks is read with; null when its public feed is.</summary>
    public Signal<string?> Patron { get; } = new(null);

    /// <summary>
    /// Signs in to Standard Ebooks' Patrons Circle with <paramref name="address"/>: once Standard Ebooks takes it, its
    /// whole catalog can be searched and the address is kept in the library for next time. Done when it is in use or
    /// the user was told why not (<see cref="SignInProblem"/>).
    /// </summary>
    public Task SignIn(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        address = address.Trim();
        SignInProblem.Value = null;
        if (!StandardEbooksCatalog.IsAddress(address))
        {
            SignInProblem.Value = "Give the email address you joined the Patrons Circle with.";
            return Task.CompletedTask;
        }
        if (SigningIn.Peek()) return Task.CompletedTask;
        SigningIn.Value = true;
        return _dispatcher.Observe(Check(address));
    }

    private async Task Check(string address)
    {
        try
        {
            var closing = _closing.Token;
            var accepted = await _dispatcher.Complete(Task.Run(() => StandardEbooks.Accepts(address, closing)));
            // The window closed while Standard Ebooks answered: there is nothing left to sign in to.
            if (Closed is not null) return;
            if (accepted)
            {
                _patronChanges++;
                UsePatron(address, keep: true);
            }
            else
            {
                SignInProblem.Value = $"Standard Ebooks didn't take “{address}” as a Patrons Circle member's address.";
            }
        }
        catch (CatalogException ex)
        {
            SignInProblem.Value = ex.Message;
        }
        catch (OperationCanceledException) when (Closed is null)
        {
            // The client's own time limit.
            SignInProblem.Value = "Standard Ebooks took too long to answer. Try again in a while.";
        }
        catch (OperationCanceledException)
        {
            // Stopped as the window closed.
        }
        finally
        {
            SigningIn.Value = false;
        }
    }

    /// <summary>Signs out of the Patrons Circle: Standard Ebooks shows its public feed again, and the address is forgotten.</summary>
    public void SignOut()
    {
        SignInProblem.Value = null;
        _patronChanges++;
        UsePatron(null, keep: true);
    }

    /// <summary>Reads Standard Ebooks as <paramref name="address"/> (null: its public feed), and with <paramref name="keep"/> keeps it (or forgets it) for next time.</summary>
    private void UsePatron(string? address, bool keep)
    {
        if (Closed is not null) return;
        StandardEbooks.Use(address);
        Patron.Value = address;
        if (keep) _ = _dispatcher.Observe(KeepPatron(address));
        foreach (var catalog in Catalogs)
        {
            if (catalog.Catalog == StandardEbooks) _ = catalog.Changed();
        }
    }

    /// <summary>Keeps <paramref name="address"/> in the secret store for next time, or forgets the one kept (null); tells the user if it can't.</summary>
    private async Task KeepPatron(string? address)
    {
        if (_secrets is null)
        {
            if (address is not null) SignInProblem.Value = "Signed in for now: this system has nowhere safe to keep your address, so you'll sign in again next time.";
            return;
        }
        var secrets = _secrets;
        try
        {
            await InTurn(() => address is null ? secrets.RemoveAsync(PatronService, _patronAccount) : secrets.SetAsync(PatronService, _patronAccount, address));
        }
        catch (SecretStoreException ex)
        {
            if (Closed is not null) return;
            SignInProblem.Value = address is null
                ? $"Signed out for now, but your address couldn't be forgotten: {ex.Message}"
                : $"Signed in for now, but your address couldn't be kept for next time: {ex.Message}";
        }
    }

    /// <summary>
    /// Starts <paramref name="work"/> with the secret store once what was asked of it before is done (however that went:
    /// its own caller hears), and holds it for closing to wait for. Needs no UI thread.
    /// </summary>
    private Task<T> InTurn<T>(Func<Task<T>> work)
    {
        var before = _lastKeeping;
        var task = Run();
        _lastKeeping = Done(task);
        _keeping.RemoveAll(static done => done.IsCompleted);
        _keeping.Add(_lastKeeping);
        return task;

        async Task<T> Run()
        {
            await before.ConfigureAwait(false);
            return await work().ConfigureAwait(false);
        }

        static async Task Done(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private Task<bool> InTurn(Func<Task> work) => InTurn(async () =>
    {
        await work().ConfigureAwait(false);
        return true;
    });

    /// <summary>
    /// The Patrons Circle address kept for this library, read once it is open without holding it up (the system may ask
    /// the user first): an address an older version kept in the library is moved to the secret store, then erased from
    /// the library. One the store can't give leaves the user signed out, told why.
    /// </summary>
    private async Task ReadPatron(BookLibrary library)
    {
        var changes = _patronChanges;
        library.Preferences.TryGetValue(PatronPreference, out var stored);
        var old = StandardEbooksCatalog.IsAddress(stored) ? stored : null;
        string? address;
        try
        {
            if (_secrets is not { } secrets)
            {
                address = old;
            }
            else if (old is not null)
            {
                await InTurn(() => secrets.SetAsync(PatronService, _patronAccount, old));
                address = old;
            }
            else
            {
                address = await InTurn(() => secrets.GetAsync(PatronService, _patronAccount));
            }
        }
        catch (SecretStoreException ex)
        {
            if (Closed is not null || changes != _patronChanges) return;
            // Not moved: the old address stays where it was for the next try, and serves this run.
            if (old is not null) UsePatron(old, keep: false);
            SignInProblem.Value = old is not null
                ? $"Your Standard Ebooks address couldn't be moved to the keychain: {ex.Message}"
                : $"Your Standard Ebooks address couldn't be read from the keychain, so you're signed out: {ex.Message}";
            return;
        }
        // An address kept by anyone but a member's sign-in (not an address at all) is left unused.
        if (Closed is not null) return;
        if (changes == _patronChanges && StandardEbooksCatalog.IsAddress(address)) UsePatron(address, keep: false);
        // Kept safe now, or with no store to keep it in: either way it leaves the library's database.
        if (stored is not null)
        {
            if (_secrets is null && old is not null && changes == _patronChanges)
            {
                SignInProblem.Value = "Signed in for now: this system has nowhere safe to keep your address, so you'll sign in again next time.";
            }
            try
            {
                await library.ErasePreference(PatronPreference);
            }
            catch (Exception ex) when (ex is IOException or Data.SqliteException)
            {
                Problem.Value = $"Your Standard Ebooks address couldn't be erased from the library: {ex.Message}";
            }
        }
    }

    /// <summary>The catalog shown in place of the library's shelves; null while a shelf is shown.</summary>
    public Signal<CatalogBrowser?> Browsing { get; } = new(null);

    /// <summary>The catalog's book whose details are shown over the catalog; null for none.</summary>
    public Signal<CatalogBook?> CatalogDetails { get; } = new(null);

    /// <summary>The covers of the catalogs' books, by their address.</summary>
    public ScaledBitmaps<Uri, Uri> RemoteCovers { get; }

    /// <summary>The books downloaded from the catalogs, once the library is open (null until then, or if they can't be).</summary>
    public Signal<Downloads?> Downloads { get; } = new(null);

    /// <summary>How many books are downloading (or waiting to, or being added) now. Reactive.</summary>
    public int DownloadsUnderWay => Downloads.Value is { } downloads ? downloads.All.Count(d => d.Active) : 0;

    /// <summary>
    /// Whether closing the window while books download asks first; the user's “Don't ask again” turns it off for good
    /// (<see cref="StopAskingBeforeStoppingDownloads"/>), kept in the library.
    /// </summary>
    public Signal<bool> AsksBeforeStoppingDownloads { get; } = new(true);

    private const string AsksBeforeStoppingDownloadsName = "ask-before-stopping-downloads";

    /// <summary>The user said not to ask again before closing the window stops the downloads: saved in the library.</summary>
    public void StopAskingBeforeStoppingDownloads()
    {
        AsksBeforeStoppingDownloads.Value = false;
        if (Library.Peek() is not { } library || Closed is not null) return;
        _ = _dispatcher.Observe(Save());

        async Task Save()
        {
            try
            {
                await library.SavePreference(AsksBeforeStoppingDownloadsName, "false");
            }
            catch (Data.SqliteException ex)
            {
                Problem.Value = $"Your choice couldn't be saved: {ex.Message}";
            }
        }
    }

    /// <summary>What the library is searched for, as typed: while it holds a word, the books found are shown in place of a shelf or a catalog.</summary>
    public Signal<string> Search { get; } = new("");

    /// <summary>Whether the library is being searched: whether <see cref="Search"/> holds a word. Reactive.</summary>
    public bool Searching => LibrarySearch.Words(Search.Value).Length > 0;

    /// <summary>The books whose title or authors hold every word of <see cref="Search"/>, in the <see cref="Order"/> chosen. Reactive.</summary>
    public ImmutableArray<Book> Found()
    {
        if (Library.Value is not { } library) return [];
        var words = LibrarySearch.Words(Search.Value);
        return words.Length == 0 ? [] : Ordered(library.Books.Value.Where(book => LibrarySearch.Matches(book, words)));
    }

    /// <summary>Shows <paramref name="shelf"/> of the library.</summary>
    public void ShowShelf(Shelf shelf)
    {
        Search.Value = "";
        Browsing.Value = null;
        CatalogDetails.Value = null;
        Shelf.Value = shelf;
    }

    /// <summary>Shows <paramref name="catalog"/>, with what it features the first time.</summary>
    public void Browse(CatalogBrowser catalog)
    {
        ShowCatalog(catalog);
        catalog.Start();
    }

    /// <summary>Shows <paramref name="catalog"/> searched for <paramref name="query"/>: what the library was searched for, looked for there.</summary>
    public Task SearchCatalog(CatalogBrowser catalog, string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ShowCatalog(catalog);
        if (!catalog.CanSearch.Peek()) query = "";
        catalog.Query.Value = query.Trim();
        return catalog.Search(query);
    }

    private void ShowCatalog(CatalogBrowser catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Search.Value = "";
        Details.Value = null;
        CatalogDetails.Value = null;
        Browsing.Value = catalog;
    }

    /// <summary>The book in the library downloaded as <paramref name="book"/>, if it is there. Reactive.</summary>
    public Book? Owned(CatalogBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        if (Library.Value is not { } library) return null;
        var origin = new BookOrigin(book.Source, book.SourceId);
        foreach (var each in library.Books.Value)
        {
            if (each.Origin == origin) return each;
        }
        return null;
    }

    /// <summary>Downloads <paramref name="book"/> into the library (or tries again if its download failed); null while the library isn't open.</summary>
    public Download? Get(CatalogBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return Closed is null ? Downloads.Peek()?.Get(book) : null;
    }

    /// <summary>How the reader likes books set; saved in the library a moment after they change (<see cref="PreferenceSaveDelay"/>).</summary>
    public ReadingPreferences Preferences { get; } = new();

    /// <summary>How long after the reader's last change their choices are saved: a slider dragged is saved once, where it ends.</summary>
    public static readonly TimeSpan PreferenceSaveDelay = TimeSpan.FromSeconds(0.5);

    // Watches the choices once the library is open, saving them when they change.
    private Debounce<IReadOnlyList<(string Name, string Value)>>? _savePreferences;

    /// <summary>The library, once it is open; null until then, or if it couldn't be.</summary>
    public Signal<BookLibrary?> Library { get; } = new(null);

    /// <summary>What the user should hear went wrong (the library didn't open, a book couldn't be added); null for nothing.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>The book being read; null while the library is shown.</summary>
    public Signal<ReadingSession?> Reading { get; } = new(null);

    /// <summary>Whether books are read a page at a time or scrolled.</summary>
    public Signal<ReadingMode> Mode { get; } = new(ReadingMode.Paged);

    /// <summary>The shelf shown while no book is open.</summary>
    public Signal<Shelf> Shelf { get; } = new(Books.Shelf.Library);

    /// <summary>The order of the books on the library's shelves.</summary>
    public Signal<BookOrder> Order { get; } = new(BookOrder.Recent);

    /// <summary>The book whose details are shown over the shelf; null for none.</summary>
    public Signal<Book?> Details { get; } = new(null);

    /// <summary>The books' covers, once the library is open.</summary>
    public Covers? Covers { get; private set; }

    /// <summary>How much of a book makes it read: its last page, whatever is past the end of its text.</summary>
    public const double FinishedProgress = 0.995;

    /// <summary>The books on <paramref name="shelf"/>, in the <see cref="Order"/> chosen (reading now: those begun, the latest first). Reactive.</summary>
    public ImmutableArray<Book> BooksOn(Shelf shelf)
    {
        if (Library.Value is not { } library) return [];
        var books = library.Books.Value;
        return shelf switch
        {
            Books.Shelf.ReadingNow => [.. books.Where(b => b.Position.Value is not null && b.Progress.Value < FinishedProgress)
                .OrderByDescending(b => b.Opened.Value ?? b.Added)],
            Books.Shelf.Finished => Ordered(books.Where(b => b.Progress.Value >= FinishedProgress)),
            _ => Ordered(books),
        };
    }

    private ImmutableArray<Book> Ordered(IEnumerable<Book> books) => Order.Value switch
    {
        BookOrder.Title => [.. books.OrderBy(b => SortKey(b.Title), StringComparer.CurrentCultureIgnoreCase)],
        // Books without an author last.
        BookOrder.Author => [.. books.OrderBy(b => b.Authors.IsEmpty)
            .ThenBy(b => b.Authors.IsEmpty ? "" : AuthorKey(b.Authors[0]), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(b => SortKey(b.Title), StringComparer.CurrentCultureIgnoreCase)],
        _ => [.. books.OrderByDescending(b => Max(b.Opened.Value, b.Added))],
    };

    private static DateTimeOffset Max(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x > b ? x : b;

    /// <summary>A title as it is sorted: without a leading article.</summary>
    private static string SortKey(string title)
    {
        foreach (var article in (ReadOnlySpan<string>)["The ", "A ", "An "])
        {
            if (title.StartsWith(article, StringComparison.OrdinalIgnoreCase) && title.Length > article.Length) return title[article.Length..];
        }
        return title;
    }

    /// <summary>An author as sorted: by the last word of the name ("Austen" for "Jane Austen"), unless it is already "Last, First".</summary>
    private static string AuthorKey(string author)
    {
        if (author.Contains(',', StringComparison.Ordinal)) return author;
        var last = author.TrimEnd().LastIndexOf(' ');
        return last < 0 ? author : $"{author[(last + 1)..]}, {author[..last]}";
    }

    /// <summary>Opening the library and adding the books given: done when both are, never failing (failures go to <see cref="Problem"/>).</summary>
    public Task Opening { get; }

    private async Task Open(string folder, Dispatcher dispatcher, IReadOnlyList<string> imports)
    {
        BookLibrary library;
        try
        {
            // Read off the UI thread, and held as it is for closing (CloseLibrary); made the library back on it.
            _libraryReading = BookLibrary.Read(folder);
            var stored = await _libraryReading;
            // The window closed while it opened: closing has it, and closes it.
            if (_libraryClosing is not null) return;
            library = BookLibrary.Of(stored, dispatcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Data.SqliteException or InvalidOperationException)
        {
            Problem.Value = $"The library in “{folder}” couldn't be opened: {ex.Message}";
            return;
        }
        Preferences.Load(library.Preferences);
        if (library.Preferences.TryGetValue(AsksBeforeStoppingDownloadsName, out var asks) && bool.TryParse(asks, out var asking))
            AsksBeforeStoppingDownloads.Value = asking;
        WatchPreferences(library);
        Covers = new Covers(library, dispatcher);
        try
        {
            Downloads.Value = new Downloads(Http, library, dispatcher, Path.Combine(folder, "Downloads"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"Books can't be downloaded: “{Path.Combine(folder, "Downloads")}” couldn't be made ({ex.Message}).";
        }
        Library.Value = library;
        // Not waited for: the system may ask the user before giving it.
        _ = _dispatcher.Observe(ReadPatron(library));
        if (imports.Count > 0) await Opened([.. imports.Select(path => new PickedFile(path))]);
    }

    /// <summary>Saves the reader's choices once they have stayed put for a moment, those that changed.</summary>
    private void WatchPreferences(BookLibrary library)
    {
        var saved = Preferences.Saved();
        _savePreferences = new(_dispatcher, PreferenceSaveDelay, Preferences.Saved, now =>
        {
            foreach (var (name, value) in now.Except(saved)) _ = _dispatcher.Observe(Save(name, value));
            saved = now;
        });

        async Task Save(string name, string value)
        {
            try
            {
                await library.SavePreference(name, value);
            }
            catch (Data.SqliteException ex)
            {
                Problem.Value = $"Your reading settings couldn't be saved: {ex.Message}";
            }
        }
    }

    /// <summary>Adds the book at <paramref name="path"/>, telling the user if it can't be; gives the book, or null if it couldn't be added.</summary>
    public async Task<Book?> Import(string path)
    {
        if (Library.Peek() is not { } library) return null;
        try
        {
            return await library.Import(path);
        }
        catch (Exception ex) when (ex is InvalidBookException or IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{Path.GetFileName(path)}” couldn't be added: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Asks the user for books to add (EPUB files) in <paramref name="window"/>, and adds them; done when they are, or
    /// the user cancelled. The books added show on the library's shelf.
    /// </summary>
    public Task AddBooks(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return _dispatcher.Observe(Pick(window));

        async Task Pick(Window window)
        {
            var files = await window.OpenFilesAsync(new OpenFileOptions
            {
                Title = "Add Books",
                AllowMultiple = true,
                FileTypes = [new FileType("EPUB book", ["epub"])],
            });
            if (files.Count == 0) return;
            Shelf.Value = Books.Shelf.Library;
            foreach (var file in files) await Import(file);
        }
    }

    /// <summary>
    /// Asks the user for folders of books in <paramref name="window"/>, and adds every EPUB book in them and the folders in
    /// them; done when they are, or the user cancelled. The books added show on the library's shelf; folders with none
    /// say so.
    /// </summary>
    public Task AddFolder(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return _dispatcher.Observe(Pick(window));

        async Task Pick(Window window)
        {
            var folders = await window.OpenFoldersAsync(new OpenFolderOptions
            {
                Title = "Add a Folder of Books",
                Message = "Every EPUB book in the folders you choose, and in the folders in them, is added to the library.",
                AcceptLabel = "Add",
                AllowMultiple = true,
            });
            if (folders.Count == 0) return;
            // Looking through a large folder takes a while: not on the UI thread.
            var paths = await Task.Run(() => folders.SelectMany(folder => BooksIn(folder.Path)).Distinct().ToList());
            if (paths.Count == 0)
            {
                Problem.Value = folders is [var only] ? $"“{only.Name}” has no EPUB books in it." : "The folders have no EPUB books in them.";
                return;
            }
            Shelf.Value = Books.Shelf.Library;
            foreach (var path in paths) await Import(path);
        }
    }

    /// <summary>
    /// Whether <see cref="PasteBooks"/> has files to take from <paramref name="window"/>'s clipboard now: the library
    /// takes them (<see cref="CanAddFiles"/>) and some were copied (text or an image is left to whatever else takes a
    /// Paste).
    /// </summary>
    public bool CanPasteBooks(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return CanAddFiles && window.Clipboard is { } clipboard && (clipboard.Formats & ClipboardFormats.Files) != 0;
    }

    /// <summary>
    /// Adds the books among the files on <paramref name="window"/>'s clipboard (copied in the Finder), as
    /// <see cref="AddFiles"/> does, where there are some (<see cref="CanPasteBooks"/>).
    /// </summary>
    public void PasteBooks(Window window)
    {
        if (!CanPasteBooks(window)) return;
        _ = _dispatcher.Observe(Paste(window.Clipboard!));

        async Task Paste(IClipboard clipboard) => await AddFiles(await clipboard.GetFilesAsync());
    }

    /// <summary>Whether files given to the library (pasted, dropped) are taken now: it is open, and no card is over the shelf.</summary>
    public bool CanAddFiles => Library.Peek() is not null && Details.Peek() is null && CatalogDetails.Peek() is null;

    /// <summary>
    /// Adds the books among <paramref name="files"/> (pasted or dropped from the Finder): the EPUB files, and the EPUB
    /// books in the folders and the folders in them. The books show on the library's shelf as they are added; files
    /// with no book among them say so. Done when they are added.
    /// </summary>
    public Task AddFiles(IReadOnlyList<PickedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return _dispatcher.Observe(Add(files));

        async Task Add(IReadOnlyList<PickedFile> files)
        {
            if (await BooksToAdd(files) is not { } paths) return;
            Shelf.Value = Books.Shelf.Library;
            foreach (var path in paths) await Import(path);
        }
    }

    /// <summary>
    /// Adds the books among <paramref name="files"/>, which the user opened with the app from outside it (the Finder,
    /// its Dock icon, Open With), as <see cref="AddFiles"/> does, whatever the window shows: once the library is open,
    /// and with the cards over it put away. One book file alone is opened to read; more are shown on the library's
    /// shelf, the book being read closed. Done when they are added (and the one is open).
    /// </summary>
    public Task OpenFiles(IReadOnlyList<PickedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return _dispatcher.Observe(Open(files));

        async Task Open(IReadOnlyList<PickedFile> files)
        {
            await Opening;
            await Opened(files);
        }
    }

    /// <summary><see cref="OpenFiles"/> once the library is open (or couldn't be).</summary>
    private async Task Opened(IReadOnlyList<PickedFile> files)
    {
        if (Library.Peek() is null || Closed is not null || await BooksToAdd(files) is not { } paths) return;
        Details.Value = null;
        CatalogDetails.Value = null;
        if (files.Count == 1 && paths is [var only] && !Directory.Exists(files[0].Path))
        {
            if (await Import(only) is { } book) await Read(book);
            return;
        }
        CloseBook();
        Browsing.Value = null;
        Search.Value = "";
        Shelf.Value = Books.Shelf.Library;
        foreach (var path in paths) await Import(path);
    }

    /// <summary>
    /// The paths of the books among <paramref name="files"/> (<see cref="BooksAmong"/>, looked through off the UI
    /// thread), or null when there are none, the user told so.
    /// </summary>
    private async Task<List<string>?> BooksToAdd(IReadOnlyList<PickedFile> files)
    {
        if (files.Count == 0) return null;
        // What comes of these replaces what came of the last files given.
        Problem.Value = null;
        // Looking through a folder takes a while: not on the UI thread.
        var paths = await Task.Run(() => BooksAmong(files));
        if (paths.Count > 0) return paths;
        Problem.Value = files.Count == 1 ? $"“{files[0].Name}” isn't an EPUB book or a folder of them." : "None of these files is an EPUB book or a folder of them.";
        return null;
    }

    /// <summary>
    /// The EPUB books among <paramref name="files"/>, by path, in their order: each EPUB file, and for each folder the
    /// books in it (<see cref="BooksIn"/>). Files with no path (the platform gave none) are left out.
    /// </summary>
    internal static List<string> BooksAmong(IReadOnlyList<PickedFile> files)
    {
        var paths = new List<string>();
        foreach (var file in files)
        {
            if (file.Path is not { } path) continue;
            if (Directory.Exists(path)) paths.AddRange(BooksIn(path));
            else if (path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) paths.Add(path);
        }
        return paths;
    }

    /// <summary>
    /// Puts <paramref name="book"/>'s cover on <paramref name="window"/>'s clipboard as the book has it, not shrunk to
    /// the shelf; done when it is there, or the user was told why it couldn't be.
    /// </summary>
    public Task CopyCover(Window window, Book book)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(book);
        return _dispatcher.Observe(Copy(window, book));

        async Task Copy(Window window, Book book)
        {
            if (Library.Peek() is not { } library || window.Clipboard is not { } clipboard) return;
            var bytes = book.HasCover ? await library.Cover(book) : null;
            // A large cover takes a while to decode: not on the UI thread.
            var cover = bytes is null ? null : await Task.Run(() => Graphics.ImageDecoder.TryDecode(bytes, out var bitmap, Covers.MaxCoverPixels) ? bitmap : null);
            if (cover is null)
            {
                Problem.Value = $"“{book.Title}” has no cover that can be copied.";
                return;
            }
            clipboard.Set(new ClipboardContent { Image = cover });
        }
    }

    /// <summary>The EPUB books in <paramref name="folder"/> and the folders in it, by path; hidden ones and folders that can't be read left out.</summary>
    internal static List<string> BooksIn(string folder)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        var paths = Directory.EnumerateFiles(folder, "*.epub", options).ToList();
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <summary>Adds a file the user picked: from where it is, or (where the platform gives no path) from a copy of it.</summary>
    private async Task Import(PickedFile file)
    {
        if (file.Path is { } path)
        {
            await Import(path);
            return;
        }
        var copy = Path.Combine(Path.GetTempPath(), $"cis-books-{Guid.NewGuid():N}.epub");
        try
        {
            await Task.Run(async () =>
            {
                await using var source = file.OpenRead();
                await using var target = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
                await source.CopyToAsync(target).ConfigureAwait(false);
            });
            await Import(copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{file.Name}” couldn't be added: {ex.Message}";
        }
        finally
        {
            File.Delete(copy);
        }
    }

    /// <summary>
    /// Deletes <paramref name="book"/> from the library (its file, its place, its bookmarks) and puts its details away;
    /// done once it is gone, or the user was told why it couldn't be.
    /// </summary>
    public Task Delete(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return _dispatcher.Observe(Remove(book));

        async Task Remove(Book book)
        {
            if (Library.Peek() is not { } library || Closed is not null) return;
            if (Details.Peek() == book) Details.Value = null;
            Covers?.Forget(book);
            try
            {
                await library.Delete(book);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem.Value = $"“{book.Title}” couldn't be deleted: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// Opens <paramref name="book"/> to read, in place of the one open (if any), telling the user if it can't be; done
    /// once it shows (or couldn't).
    /// </summary>
    public Task OpenBook(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        // Called from a click, which doesn't wait: a failure it doesn't expect is a bug, thrown where the app's go.
        return _dispatcher.Observe(Read(book));
    }

    private async Task Read(Book book)
    {
        if (Library.Peek() is not { } library || Closed is not null) return;
        CloseBook();
        ReadingSession session;
        try
        {
            session = await ReadingSession.Open(library, book, _fonts, Preferences.Settings(), _dispatcher);
        }
        catch (Exception ex) when (ex is InvalidBookException or IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{book.Title}” couldn't be opened: {ex.Message}";
            return;
        }
        // The window closed, or another book was opened, while this one was.
        if (Closed is not null || Reading.Peek() is not null)
        {
            await session.Close();
            return;
        }
        Problem.Value = null;
        Reading.Value = session;
        await session.Opening;
    }

    /// <summary>Closes the book being read, saving the reader's place, and shows the library.</summary>
    public void CloseBook()
    {
        if (Reading.Peek() is not { } session) return;
        Reading.Value = null;
        // Those closed by now are let go, so a long day's reading doesn't pile them up; a failure is kept for the app's close to report.
        _closingBooks.RemoveAll(static closing => closing.IsCompletedSuccessfully);
        _closingBooks.Add(session.DisposeAsync().AsTask());
    }

    /// <summary>Closing the book and the library, once the window closed: done when the work given them is, and they are closed.</summary>
    public Task? Closed { get; private set; }

    /// <summary>
    /// Closes the book being read (saving the reader's place), then the library once the work given it is done (see
    /// <see cref="Closed"/>).
    /// </summary>
    public void Close()
    {
        if (Closed is not null) return;
        _closing.Cancel();
        CloseBook();
        // A choice made a moment ago is saved before the library closes.
        _savePreferences?.Flush();
        _savePreferences?.Dispose();
        Covers?.Close();
        RemoteCovers.Close();
        foreach (var catalog in Catalogs) catalog.Dispose();
        // What came of a download under way is kept, to carry on from next time.
        _ = Downloads.Peek()?.Close();
        // The place is saved before the library closes, which waits for it to be written.
        Closed = _dispatcher.Complete(Task.WhenAll([.. _closingBooks, .. _keeping, CloseLibrary()]));
    }

    /// <summary>
    /// Closes the library, once: the one shown at once; one still opening once it has opened, needing no UI thread
    /// (it may be the app exiting, after which posted work never runs), and then it is never shown.
    /// </summary>
    private Task CloseLibrary() => _libraryClosing ??= Library.Peek() is { } library ? library.DisposeAsync().AsTask() : CloseOnceRead(_libraryReading);

    private static async Task CloseOnceRead(Task<StoredLibrary>? reading)
    {
        if (reading is null) return;
        StoredLibrary library;
        try
        {
            library = await reading.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Data.SqliteException or InvalidOperationException)
        {
            // Never opened (the user was told): nothing to close.
            return;
        }
        await library.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Closes the state, as <see cref="Close"/> does.</summary>
    public void Dispose() => Close();

    /// <summary>
    /// Finishes the library's work and closes it and the book, needing no UI thread: for when the app exits
    /// (<see cref="BooksApp.OnExiting"/>), where posted work no longer runs, so the writes still queued (the last
    /// reading position) are made before the process exits.
    /// </summary>
    public Task Finish() => Task.WhenAll([.. _closingBooks, .. _keeping, CloseLibrary()]);
}
