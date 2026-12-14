using Cis.Books.Online;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books;

/// <summary>
/// One catalog as the window browses it: the search typed, the books found so far (page after page), and whether it
/// is loading or what went wrong. Nothing is asked of the catalog until it is first shown (<see cref="Start"/>). On
/// the UI thread.
/// </summary>
/// <remarks>
/// The books are a <see cref="PagedResource{TKey, TItem, TCursor}"/> keyed by the search and the catalog's changes: a
/// new search, or the catalog changing, takes over from what is loading, whose answer is dropped when it comes; the same
/// search again keeps the books shown until they come again; a further page is asked for only while none is coming.
/// The books are those of the latest search, in the catalog's order, each once (by <see cref="CatalogBook.SourceId"/>:
/// a catalog ordered by popularity gives again a book that moved down past the end of a page).
/// </remarks>
public sealed class CatalogBrowser : IDisposable
{
    private readonly PagedResource<(string? Searched, int Changes), CatalogBook, Uri> _pages;
    // Counts the changes to the catalog (an account signed in or out): part of the key, so what it gave before is dropped.
    private readonly Signal<int> _changes = new(0);

    public CatalogBrowser(ICatalog catalog, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(dispatcher);
        Catalog = catalog;
        CanSearch = new Signal<bool>(catalog.CanSearch);
        // Off the UI thread: the catalog reads and parses what the server answers.
        _pages = new PagedResource<(string? Searched, int Changes), CatalogBook, Uri>(dispatcher, () => (Searched.Value, _changes.Value),
            (key, cancellation) => key.Searched is not { } searched
                ? Task.FromResult(new Page<CatalogBook, Uri>([]))
                : Task.Run(async () => PageOf(await Catalog.Search(searched, cancellation).ConfigureAwait(false)), cancellation),
            (_, next, cancellation) => Task.Run(async () => PageOf(await Catalog.Page(next, cancellation).ConfigureAwait(false)), cancellation),
            Describe, itemKey: static book => book.SourceId);
    }

    public ICatalog Catalog { get; }

    /// <summary>Whether the catalog can be searched (<see cref="ICatalog.CanSearch"/>), as of the last <see cref="Changed"/>.</summary>
    public Signal<bool> CanSearch { get; }

    /// <summary>What is typed in the search box.</summary>
    public Signal<string> Query { get; } = new("");

    /// <summary>The search whose books are shown ("" for what the catalog features); null before the first.</summary>
    public Signal<string?> Searched { get; } = new(null);

    /// <summary>The books found so far, in the catalog's order.</summary>
    public ReactiveList<CatalogBook> Books => _pages.Items;

    /// <summary>How many books the search found in all, if the catalog says.</summary>
    public IReadOnlySignal<int?> Total => _pages.Total;

    /// <summary>Whether a search or a further page is coming.</summary>
    public IReadOnlySignal<bool> Loading => _pages.Loading;

    /// <summary>Whether the catalog has more books for the search than those shown.</summary>
    public IReadOnlySignal<bool> HasMore => _pages.HasMore;

    /// <summary>Why the last search or page couldn't be had, in words for the user; null if nothing went wrong.</summary>
    public IReadOnlySignal<string?> Problem => _pages.Problem;

    /// <summary>Shows what the catalog features, the first time it is shown.</summary>
    public void Start()
    {
        if (Searched.Peek() is null) Searched.Value = "";
    }

    /// <summary>
    /// Searches the catalog for <paramref name="query"/> (what it features if empty), in place of the books shown, or
    /// again if it is the search shown; done when they are shown or the user was told why not.
    /// </summary>
    public Task Search(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Show(query.Trim(), changed: false);
    }

    /// <summary>Asks for the catalog's next page of books for the search, unless one is coming or there is none.</summary>
    public Task More() => _pages.More();

    /// <summary>
    /// Takes in a change to the catalog (an account signed in or out): whether it can be searched, and, if it has
    /// been shown, its books again: the same search if it still can be searched, otherwise what it features.
    /// </summary>
    public Task Changed()
    {
        CanSearch.Value = Catalog.CanSearch;
        if (Searched.Peek() is not { } searched) return Task.CompletedTask;
        if (!CanSearch.Peek()) Query.Value = "";
        return Show(CanSearch.Peek() ? searched : "", changed: true);
    }

    /// <summary>Asks again for what failed: the search, or the page after those shown.</summary>
    public Task Retry() => _pages.Retry();

    /// <summary>Stops what is coming: for when the window closes.</summary>
    public void Dispose() => _pages.Dispose();

    /// <summary>
    /// Shows the books of <paramref name="searched"/>, of the catalog as it is now if it <paramref name="changed"/>;
    /// done once they are shown or the user was told why not.
    /// </summary>
    private Task Show(string searched, bool changed)
    {
        var settled = Task.CompletedTask;
        // One write of the key, seen by the reload: a new key loads its first page once, the same key loads it again.
        Reactive.Reactive.Batch(() =>
        {
            Searched.Value = searched;
            if (changed) _changes.Value++;
            settled = _pages.Reload();
        });
        return settled;
    }

    private static Page<CatalogBook, Uri> PageOf(CatalogPage page) =>
        (page.Next is { } next ? new Page<CatalogBook, Uri>(page.Books, next) : new Page<CatalogBook, Uri>(page.Books)) with { Total = page.Total };

    /// <summary>Why a page couldn't be had, in words for the user; null for an exception that is a bug.</summary>
    private string? Describe(Exception exception) => exception switch
    {
        CatalogException problem => problem.Message,
        // The client's own time limit: the load's own cancellation (another search took over, the window closed) is
        // dropped before it is described.
        OperationCanceledException => $"{Catalog.Name} took too long to answer. Try again in a while.",
        _ => null,
    };
}
