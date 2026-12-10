using System.Collections.Immutable;
using Cis.Books.Library;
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
/// A new search takes over from the one under way, whose answer is dropped when it comes; a further page is asked for
/// only while none is coming. The books are those of the latest search, in the catalog's order, each once.
/// </remarks>
public sealed class CatalogBrowser : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private CancellationTokenSource? _loading;
    private Uri? _next;

    public CatalogBrowser(ICatalog catalog, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(dispatcher);
        Catalog = catalog;
        _dispatcher = dispatcher;
        CanSearch = new Signal<bool>(catalog.CanSearch);
    }

    public ICatalog Catalog { get; }

    /// <summary>Whether the catalog can be searched (<see cref="ICatalog.CanSearch"/>), as of the last <see cref="Changed"/>.</summary>
    public Signal<bool> CanSearch { get; }

    /// <summary>What is typed in the search box.</summary>
    public Signal<string> Query { get; } = new("");

    /// <summary>The search whose books are shown ("" for what the catalog features); null before the first.</summary>
    public Signal<string?> Searched { get; } = new(null);

    /// <summary>The books found so far, in the catalog's order.</summary>
    public Signal<ImmutableArray<CatalogBook>> Books { get; } = new([]);

    /// <summary>How many books the search found in all, if the catalog says.</summary>
    public Signal<int?> Total { get; } = new(null);

    /// <summary>Whether a search or a further page is coming.</summary>
    public Signal<bool> Loading { get; } = new(false);

    /// <summary>Whether the catalog has more books for the search than those shown.</summary>
    public Signal<bool> HasMore { get; } = new(false);

    /// <summary>Why the last search or page couldn't be had, in words for the user; null if nothing went wrong.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>Shows what the catalog features, the first time it is shown.</summary>
    public void Start()
    {
        if (Searched.Peek() is null && !Loading.Peek()) _ = Search("");
    }

    /// <summary>Searches the catalog for <paramref name="query"/> (what it features if empty), in place of the books shown; done when they are shown or the user was told why not.</summary>
    public Task Search(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        query = query.Trim();
        var cancellation = Begin();
        Searched.Value = query;
        Books.Value = [];
        Total.Value = null;
        HasMore.Value = false;
        _next = null;
        return OffThread.Observe(_dispatcher, Load(() => Catalog.Search(query, cancellation.Token), cancellation, append: false));
    }

    /// <summary>Asks for the catalog's next page of books for the search, unless one is coming or there is none.</summary>
    public Task More()
    {
        if (_next is not { } next || Loading.Peek()) return Task.CompletedTask;
        var cancellation = Begin();
        return OffThread.Observe(_dispatcher, Load(() => Catalog.Page(next, cancellation.Token), cancellation, append: true));
    }

    /// <summary>
    /// Takes in a change to the catalog (an account signed in or out): whether it can be searched, and, if it has
    /// been shown, its books again: the same search if it still can be searched, otherwise what it features.
    /// </summary>
    public Task Changed()
    {
        CanSearch.Value = Catalog.CanSearch;
        if (Searched.Peek() is not { } searched) return Task.CompletedTask;
        if (!CanSearch.Peek()) Query.Value = "";
        return Search(CanSearch.Peek() ? searched : "");
    }

    /// <summary>Asks again for what failed: the search, or the page after those shown.</summary>
    public Task Retry() => _next is not null && !Books.Peek().IsEmpty ? More() : Search(Searched.Peek() ?? "");

    /// <summary>Stops what is coming: for when the window closes.</summary>
    public void Dispose() => _loading?.Cancel();

    private CancellationTokenSource Begin()
    {
        _loading?.Cancel();
        _loading = new CancellationTokenSource();
        Loading.Value = true;
        Problem.Value = null;
        return _loading;
    }

    private async Task Load(Func<Task<CatalogPage>> ask, CancellationTokenSource cancellation, bool append)
    {
        try
        {
            var page = await OffThread.Complete(_dispatcher, Task.Run(ask));
            if (_loading != cancellation) return;
            var books = append ? Books.Peek() : [];
            var known = books.Select(b => b.SourceId).ToHashSet(StringComparer.Ordinal);
            Books.Value = books.AddRange(page.Books.Where(b => known.Add(b.SourceId)));
            Total.Value = page.Total;
            _next = page.Next;
            HasMore.Value = page.Next is not null;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Another search took over, or the window closed.
        }
        catch (OperationCanceledException)
        {
            // The client's own time limit.
            if (_loading == cancellation) Problem.Value = $"{Catalog.Name} took too long to answer. Try again in a while.";
        }
        catch (CatalogException ex)
        {
            if (_loading == cancellation) Problem.Value = ex.Message;
        }
        finally
        {
            if (_loading == cancellation)
            {
                Loading.Value = false;
                _loading = null;
                cancellation.Dispose();
            }
        }
    }
}
