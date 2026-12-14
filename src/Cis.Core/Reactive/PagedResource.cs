using System.Runtime.ExceptionServices;
using Cis.Threading;

namespace Cis.Reactive;

/// <summary>
/// Items loaded a page at a time for a key the app's signals give, as a search's results or a feed are: the first page
/// when the key is given, each further page when <see cref="More"/> asks for it, appended to the <see cref="Items"/>.
/// When the key changes, what is loading is cancelled, the items go, and the first page for the new key loads; only
/// pages of the latest key are shown, whatever order the answers come in. It is <see cref="Resource{TKey, TValue}"/>
/// for a list that grows.
/// </summary>
/// <remarks>
/// <para>
/// The key is watched as a resource's is: a function of signals, run as an effect; when it gives another key (by
/// <c>keyComparer</c>), the items are cleared and the first page starts loading at once, in the same turn as the write
/// that changed it, so the resource is <see cref="Loading"/> before that write returns. Each load runs detached and is
/// given a token cancelled when it is superseded or the resource disposed; its outcome is applied on the dispatcher's
/// thread, in work posted there, unless the load completed before returning, when it is applied then and there (a key
/// with nothing to load gives an empty last page at once).
/// </para>
/// <para>
/// The first page replaces the items, as one change (a reset); each further page is appended, as one change, so a list
/// following <see cref="Items"/> (a <c>VirtualList</c>, a <c>For</c>) builds only the new rows. With <c>itemKey</c>,
/// an item whose key one already shown has is left out: a source paged by offset over data that changes meanwhile
/// gives again an item that moved down past the end of a page.
/// </para>
/// <para>
/// <see cref="More"/> asks for the next page only while nothing loads and there is one. <see cref="Reload"/> loads the
/// first page again (the data may have changed), keeping the items until it comes: asked while the first page loads,
/// it runs one more load after that one, as a resource's reload does; asked while a further page loads, it cancels that
/// one, whose page would belong to the list the reload replaces. <see cref="Retry"/> asks again for the page that
/// failed: the first, or the one after those shown.
/// </para>
/// <para>
/// Failures are a resource's: the text <c>describe</c> gives for the exception goes into <see cref="Problem"/>; an
/// exception it gives no text for is a bug in the app, thrown on the dispatcher's thread, in work posted there, where
/// it fails the app. A superseded load's outcome is dropped, but for such an exception; its cancellation for its own
/// token is dropped too. A further page that fails leaves the items and <see cref="HasMore"/> as they were. Once the
/// resource is disposed, every outcome is dropped.
/// </para>
/// <para>
/// Created while an owner is current, it belongs to it and is disposed with it; disposed on its own, the owner lets go
/// of it. It lives on the dispatcher's thread: it is created, read, asked for more, reloaded and disposed there.
/// <see cref="Items"/> is the resource's: the app reads and follows it, and leaves the writing to the resource.
/// </para>
/// </remarks>
/// <typeparam name="TKey">What the pages are loaded for.</typeparam>
/// <typeparam name="TItem">What the pages list.</typeparam>
/// <typeparam name="TCursor">What the source asks for to give the next page (<see cref="Page{TItem, TCursor}.Next"/>).</typeparam>
public sealed class PagedResource<TKey, TItem, TCursor> : IDisposable, IOwned
    where TCursor : notnull
{
    /// <summary>Which page a load is for.</summary>
    private enum Stage : byte
    {
        None,
        First,
        Next,
    }

    private Dispatcher? _dispatcher;
    private readonly Func<TKey> _keyOf;
    private readonly Func<TKey, CancellationToken, Task<Page<TItem, TCursor>>> _first;
    private readonly Func<TKey, TCursor, CancellationToken, Task<Page<TItem, TCursor>>> _next;
    private readonly Func<Exception, string?>? _describe;
    private readonly Func<TItem, object?>? _itemKey;
    private readonly IEqualityComparer<TKey> _keyComparer;
    private readonly ReactiveList<TItem> _items = new();
    // The keys of the items shown, with itemKey.
    private readonly HashSet<object?>? _shown;
    private readonly Signal<bool> _loading = new(false);
    private readonly Signal<string?> _problem = new(null);
    private readonly Signal<bool> _hasMore = new(false);
    private readonly Signal<int?> _total = new(null);
    private readonly Owner? _owner;
    private Effect? _watch;
    private TKey _key = default!;
    private bool _hasKey;
    // What asks for the page after those shown, while _hasMore.
    private TCursor? _cursor;
    // Counts loads begun, so an outcome knows whether a later load has taken its place.
    private int _generation;
    // The page the load under way (the one of _generation) is for.
    private Stage _stage;
    // The page whose load failed last, until another begins.
    private Stage _failed;
    private CancellationTokenSource? _cancel;
    private bool _again;
    private TaskCompletionSource? _settled;
    private bool _disposed;

    /// <param name="dispatcher">The thread the resource lives on, where outcomes are applied.</param>
    /// <param name="key">What to load for: a function of signals, run again when they change.</param>
    /// <param name="first">Loads the first page for a key; the token is cancelled when the load is superseded or the resource disposed.</param>
    /// <param name="next">Loads the page a cursor of the one before gives, for the same key; the token is cancelled as for <paramref name="first"/>.</param>
    /// <param name="describe">The text telling why a load failed, for an exception the app expects (a server down); null for any other.</param>
    /// <param name="itemKey">What tells an item from the others: one whose key an item shown has is left out of a page. Without it, every item is shown.</param>
    /// <param name="keyComparer">Whether two keys are the same key; by default, as their type says.</param>
    public PagedResource(Dispatcher dispatcher, Func<TKey> key, Func<TKey, CancellationToken, Task<Page<TItem, TCursor>>> first,
        Func<TKey, TCursor, CancellationToken, Task<Page<TItem, TCursor>>> next, Func<Exception, string?>? describe = null,
        Func<TItem, object?>? itemKey = null, IEqualityComparer<TKey>? keyComparer = null)
        : this(key, first, next, describe, itemKey, keyComparer)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        Start(dispatcher);
    }

    private PagedResource(Func<TKey> key, Func<TKey, CancellationToken, Task<Page<TItem, TCursor>>> first,
        Func<TKey, TCursor, CancellationToken, Task<Page<TItem, TCursor>>> next, Func<Exception, string?>? describe,
        Func<TItem, object?>? itemKey, IEqualityComparer<TKey>? keyComparer)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(next);
        _keyOf = key;
        _first = first;
        _next = next;
        _describe = describe;
        _itemKey = itemKey;
        _shown = itemKey is null ? null : new HashSet<object?>();
        _keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        _owner = Owner.Current;
        _owner?.Adopt(this);
    }

    /// <summary>
    /// A resource that loads nothing until <see cref="Start(Dispatcher)"/> gives it the thread it lives on: for one
    /// created where that thread isn't known yet (in a block built for a window that hasn't opened). Until then it is
    /// still: it has no items, isn't loading, and asking for more or a reload does nothing (it loads once started).
    /// </summary>
    internal static PagedResource<TKey, TItem, TCursor> Unstarted(Func<TKey> key, Func<TKey, CancellationToken, Task<Page<TItem, TCursor>>> first,
        Func<TKey, TCursor, CancellationToken, Task<Page<TItem, TCursor>>> next, Func<Exception, string?>? describe = null,
        Func<TItem, object?>? itemKey = null, IEqualityComparer<TKey>? keyComparer = null) =>
        new(key, first, next, describe, itemKey, keyComparer);

    /// <summary>Starts watching the key, loading its first page at once, with outcomes applied on <paramref name="dispatcher"/>.</summary>
    internal void Start(Dispatcher dispatcher)
    {
        dispatcher.VerifyAccess();
        if (_disposed) return;
        if (_dispatcher is not null) throw new InvalidOperationException("The resource has started already.");
        _dispatcher = dispatcher;
        // The effect is the resource's own: created with no owner current, it is disposed with the resource alone.
        Reactive.Detached(this, static resource => resource._watch = new Effect(resource.Watch));
    }

    /// <summary>
    /// The items of the pages loaded for the key now, in the source's order: none while a new key's first page loads,
    /// and if it couldn't be loaded; a reload keeps them until the first page comes again.
    /// </summary>
    public ReactiveList<TItem> Items => _items;

    /// <summary>Whether a page is loading: the first, or a further one.</summary>
    public IReadOnlySignal<bool> Loading => _loading;

    /// <summary>Why the last load failed, as <c>describe</c> told; null while loading, and once a load succeeded.</summary>
    public IReadOnlySignal<string?> Problem => _problem;

    /// <summary>Whether the source has a page after those shown: true while it loads, and after it failed.</summary>
    public IReadOnlySignal<bool> HasMore => _hasMore;

    /// <summary>
    /// How many items there are in all, as the last page that said told; null until one has, and while a new key's first
    /// page loads. It may differ from the items shown: those left out as already shown, those on pages not loaded yet.
    /// </summary>
    public IReadOnlySignal<int?> Total => _total;

    /// <summary>
    /// Done once nothing loads: the items shown are those of the latest key and reload asked for, and of the further
    /// pages asked for (or the resource was disposed). It doesn't fail when a load does.
    /// </summary>
    public Task Settled => _settled?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Loads the page after those shown, unless a page is loading or there is none; returns <see cref="Settled"/>. A key
    /// changed but not yet watched (in a batch) has its first page loaded instead.
    /// </summary>
    public Task More()
    {
        if (!Watching()) return Settled;
        if (!_loading.Peek() && _hasMore.Peek()) Reactive.Detached(this, static resource => resource.Load(Stage.Next));
        return Settled;
    }

    /// <summary>
    /// Loads the first page again now, or after the first page under way if it is loading; returns <see cref="Settled"/>.
    /// A further page loading is cancelled. A key changed but not yet watched (in a batch) is loaded for instead, once.
    /// </summary>
    public Task Reload()
    {
        if (!Watching()) return Settled;
        if (_loading.Peek() && _stage == Stage.First) _again = true;
        else Reactive.Detached(this, static resource => resource.Load(Stage.First));
        return Settled;
    }

    /// <summary>
    /// Asks again for the page whose load failed last: the first (as <see cref="Reload"/>), or the one after those shown
    /// (as <see cref="More"/>). Nothing if no load failed since the last began. Returns <see cref="Settled"/>.
    /// </summary>
    public Task Retry() => _failed switch
    {
        Stage.First => Reload(),
        Stage.Next => More(),
        _ => Settled,
    };

    int IOwned.SlotInOwner { get; set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watch?.Dispose();
        _cancel?.Cancel();
        _cancel = null;
        _loading.Value = false;
        Settle();
        _owner?.Release(this);
    }

    /// <summary>
    /// Whether the resource is started and not disposed, with the key it watches up to date; false too when bringing it
    /// up to date began the first page of a new key, which takes the place of what the caller asked for.
    /// </summary>
    private bool Watching()
    {
        if (_disposed || _dispatcher is null) return false;
        _dispatcher.VerifyAccess();
        var generation = _generation;
        // Inside a batch, the key's change waits to be seen: a load for the key before it would be superseded at once.
        _watch!.RunIfStale();
        return _generation == generation;
    }

    private void Watch()
    {
        var key = _keyOf();
        if (_hasKey && _keyComparer.Equals(key, _key)) return;
        _key = key;
        _hasKey = true;
        Reactive.Detached(this, static resource =>
        {
            resource._items.Clear();
            resource._shown?.Clear();
            resource._total.Value = null;
            resource._hasMore.Value = false;
            resource._cursor = default;
            resource.Load(Stage.First);
        });
    }

    /// <summary>Starts loading a page now, taking the place of a load under way.</summary>
    private void Load(Stage stage)
    {
        if (_disposed) return;
        _cancel?.Cancel();
        if (stage == Stage.First) _again = false;
        var generation = ++_generation;
        var cancel = _cancel = new CancellationTokenSource();
        _stage = stage;
        _failed = Stage.None;
        _problem.Value = null;
        Task<Page<TItem, TCursor>> task;
        try
        {
            task = stage == Stage.First ? _first(_key, cancel.Token) : _next(_key, _cursor!, cancel.Token);
        }
        catch (Exception e)
        {
            Fail(generation, cancel, ExceptionDispatchInfo.Capture(e));
            return;
        }
        if (task.IsCompleted)
        {
            Complete(generation, cancel, task);
            return;
        }
        if (!_loading.Peek())
        {
            _settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _loading.Value = true;
        }
        _ = task.ContinueWith(static (task, state) =>
        {
            var (resource, generation, cancel) = ((PagedResource<TKey, TItem, TCursor>, int, CancellationTokenSource))state!;
            // Applied in a batch: the effects of what it sets run once the resource is in order again (one may change
            // the key, ask for more, or dispose the resource), never between the page and the end of its loading.
            resource._dispatcher!.Post(() => Reactive.Batch((resource, generation, cancel, task),
                static outcome => outcome.resource.Complete(outcome.generation, outcome.cancel, outcome.task)));
        }, (this, generation, cancel), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Complete(int generation, CancellationTokenSource cancel, Task<Page<TItem, TCursor>> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            if (generation != _generation || _disposed) return;
            Reactive.Batch((this, task.Result), static state => state.Item1.Apply(state.Item2));
            Finish();
            return;
        }
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Fail(generation, cancel, ExceptionDispatchInfo.Capture(e));
        }
    }

    /// <summary>Shows the page the load under way gave: in place of the items for the first, after them for another.</summary>
    private void Apply(Page<TItem, TCursor> page)
    {
        if (_stage == Stage.First)
        {
            _shown?.Clear();
            _items.Reset(Unshown(page.Items));
            _total.Value = page.Total;
        }
        else
        {
            _items.AddRange(Unshown(page.Items));
            if (page.Total is { } total) _total.Value = total;
        }
        _cursor = page.Next;
        _hasMore.Value = page.HasNext;
    }

    /// <summary>The items of a page not shown already (by <c>itemKey</c>), each once; all of them without it.</summary>
    private IReadOnlyList<TItem> Unshown(IReadOnlyList<TItem> items)
    {
        if (_itemKey is null) return items;
        var unshown = new List<TItem>(items.Count);
        foreach (var item in items)
        {
            if (_shown!.Add(_itemKey(item))) unshown.Add(item);
        }
        return unshown;
    }

    private void Fail(int generation, CancellationTokenSource cancel, ExceptionDispatchInfo failure)
    {
        if (_disposed) return;
        var e = failure.SourceException;
        if (e is OperationCanceledException && cancel.IsCancellationRequested) return;
        var problem = _describe?.Invoke(e);
        // Thrown where the app's code fails the app, not into the effect or the caller that started the load.
        if (problem is null) _dispatcher!.Post(failure.Throw);
        if (generation != _generation) return;
        _problem.Value = problem;
        _failed = _stage;
        Finish();
    }

    /// <summary>The load under way is done: the first page loads once more if a reload was asked meanwhile.</summary>
    private void Finish()
    {
        _cancel = null;
        if (_again)
        {
            Load(Stage.First);
            return;
        }
        _loading.Value = false;
        Settle();
    }

    private void Settle()
    {
        var settled = _settled;
        _settled = null;
        settled?.SetResult();
    }
}
