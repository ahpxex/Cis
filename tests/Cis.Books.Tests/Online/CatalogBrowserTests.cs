using Cis.Books.Online;
using Cis.Platform.Headless;

namespace Cis.Books.Tests.Online;

/// <summary>
/// A catalog as the window browses it: a search's books page after page, each once; the same search again keeping what
/// is shown till it comes; the catalog changing (an account signed in) dropping what it gave before; and the task a
/// search gives done once its books are shown, as when it is asked from an event (in a batch).
/// </summary>
public sealed class CatalogBrowserTests : IDisposable
{
    private readonly HeadlessPlatform _platform = new();
    private readonly Answers _catalog = new();
    private readonly CatalogBrowser _browser;

    public CatalogBrowserTests() => _browser = new CatalogBrowser(_catalog, _platform.Dispatcher);

    /// <summary>A catalog that answers as the test says, and records what it was asked.</summary>
    private sealed class Answers : ICatalog
    {
        public readonly List<(string Asked, TaskCompletionSource<CatalogPage> Answer)> Asked = new();

        public string Name => "Test Catalog";

        public string Source => "test";

        public string Featuring => "Featured";

        public bool CanSearch { get; set; } = true;

        public Task<CatalogPage> Search(string query, CancellationToken cancellation) => Ask($"search {query}");

        public Task<CatalogPage> Page(Uri next, CancellationToken cancellation) => Ask($"page {next}");

        private Task<CatalogPage> Ask(string asked)
        {
            var answer = new TaskCompletionSource<CatalogPage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (Asked) Asked.Add((asked, answer));
            return answer.Task;
        }

        public int Count
        {
            get
            {
                lock (Asked) return Asked.Count;
            }
        }

        public (string Asked, TaskCompletionSource<CatalogPage> Answer) this[int index]
        {
            get
            {
                lock (Asked) return Asked[index];
            }
        }
    }

    private static CatalogBook Book(string id) =>
        new("test", id, $"Book {id}", ["An Author"], "en", null, new Uri($"https://example.com/{id}.epub"), null);

    private static CatalogPage Page(Uri? next, params string[] ids) => new([.. ids.Select(Book)], null, next);

    private string[] Shown() => [.. _browser.Books.Peek().Select(book => book.SourceId)];

    /// <summary>
    /// Waits for the catalog to be asked a <paramref name="count"/>th time: the browser asks off the UI thread, which
    /// posts nothing back to wake the platform's wait.
    /// </summary>
    private void WaitAsked(int count) =>
        Assert.True(SpinWait.SpinUntil(() => _catalog.Count >= count, HeadlessPlatform.DefaultWait), $"The catalog wasn't asked a {count}th time.");

    [Fact]
    public void A_search_asked_from_an_event_is_done_once_its_books_are_shown()
    {
        _browser.Start();
        WaitAsked(1);
        _catalog[0].Answer.SetResult(Page(null, "1"));
        _platform.RunUntil(() => !_browser.Loading.Peek());

        // Input is handled in a batch: the search's task is the one of its own books.
        var searched = Task.CompletedTask;
        Reactive.Reactive.Batch(() => searched = _browser.Search("  emma "));
        Assert.False(searched.IsCompleted);
        Assert.True(_browser.Loading.Peek());
        WaitAsked(2);
        Assert.Equal("search emma", _catalog[1].Asked);
        _catalog[1].Answer.SetResult(Page(null, "2"));
        _platform.RunUntil(() => searched.IsCompleted);
        Assert.Equal(["2"], Shown());
        Assert.Equal(2, _catalog.Count);
    }

    [Fact]
    public void Its_books_come_page_after_page_each_once()
    {
        _browser.Start();
        WaitAsked(1);
        _catalog[0].Answer.SetResult(Page(new Uri("https://example.com/2"), "1", "2"));
        _platform.RunUntil(() => !_browser.Loading.Peek());
        Assert.True(_browser.HasMore.Peek());

        var more = _browser.More();
        WaitAsked(2);
        Assert.Equal("page https://example.com/2", _catalog[1].Asked);
        // Book 2 moved down past the end of the first page as the catalog's order changed.
        _catalog[1].Answer.SetResult(Page(null, "2", "3"));
        _platform.RunUntil(() => more.IsCompleted);
        Assert.Equal(["1", "2", "3"], Shown());
        Assert.False(_browser.HasMore.Peek());
    }

    [Fact]
    public void The_same_search_again_keeps_the_books_shown_till_they_come_again()
    {
        var first = _browser.Search("emma");
        WaitAsked(1);
        _catalog[0].Answer.SetResult(Page(null, "1"));
        _platform.RunUntil(() => first.IsCompleted);

        var again = _browser.Search("emma");
        Assert.Equal(["1"], Shown());
        WaitAsked(2);
        _catalog[1].Answer.SetResult(Page(null, "1", "4"));
        _platform.RunUntil(() => again.IsCompleted);
        Assert.Equal(["1", "4"], Shown());
    }

    [Fact]
    public void A_change_to_the_catalog_drops_what_it_gave_before()
    {
        _browser.Start();
        WaitAsked(1);
        // Signed in while the featured books come: those of the catalog as it was are never shown.
        var changed = _browser.Changed();
        Assert.Empty(Shown());
        WaitAsked(2);
        Assert.Equal("search ", _catalog[1].Asked);
        _catalog[0].Answer.SetResult(Page(null, "old"));
        _catalog[1].Answer.SetResult(Page(null, "new"));
        _platform.RunUntil(() => changed.IsCompleted);
        Assert.Equal(["new"], Shown());

        // A catalog that can no longer be searched shows what it features instead of the search.
        var searched = _browser.Search("emma");
        WaitAsked(3);
        _catalog[2].Answer.SetResult(Page(null, "emma"));
        _platform.RunUntil(() => searched.IsCompleted);
        _browser.Query.Value = "emma";
        _catalog.CanSearch = false;
        changed = _browser.Changed();
        Assert.Equal(("", ""), (_browser.Searched.Peek(), _browser.Query.Peek()));
        WaitAsked(4);
        Assert.Equal("search ", _catalog[3].Asked);
        _catalog[3].Answer.SetResult(Page(null, "featured"));
        _platform.RunUntil(() => changed.IsCompleted);
        Assert.Equal(["featured"], Shown());
    }

    [Fact]
    public void What_went_wrong_is_said_and_tried_again()
    {
        _browser.Start();
        WaitAsked(1);
        _catalog[0].Answer.SetException(new CatalogException("Test Catalog couldn't be reached."));
        _platform.RunUntil(() => !_browser.Loading.Peek());
        Assert.Equal("Test Catalog couldn't be reached.", _browser.Problem.Peek());

        var retried = _browser.Retry();
        WaitAsked(2);
        // The client's own time limit, not another search taking over.
        _catalog[1].Answer.SetCanceled(new CancellationToken(true));
        _platform.RunUntil(() => retried.IsCompleted);
        Assert.Equal("Test Catalog took too long to answer. Try again in a while.", _browser.Problem.Peek());
        Assert.Empty(Shown());
    }

    public void Dispose() => _browser.Dispose();
}
