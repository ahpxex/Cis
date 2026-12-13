using System.Runtime.ExceptionServices;
using Cis.Threading;

namespace Cis.Reactive;

/// <summary>
/// A value loaded asynchronously for a key the app's signals give: the value, whether it is loading, and why it could
/// not be loaded. When the key changes, the load under way is cancelled and one for the new key starts; its value is
/// the only one shown, whatever order the answers come in.
/// </summary>
/// <remarks>
/// <para>
/// The key is a function of signals, run as an effect: when what it read changes and it gives another key (by
/// <c>keyComparer</c>), a load starts at once, in the same turn as the write that changed it, so the resource is
/// <see cref="Loading"/> before that write returns. The load runs detached (what it reads subscribes nothing, what it
/// creates belongs to no owner) and is given a token cancelled when it is superseded or the resource disposed; its
/// outcome is applied on the dispatcher's thread, in work posted there, unless the load completed before returning,
/// when it is applied then and there (a key with nothing to load, a value cached).
/// </para>
/// <para>
/// <see cref="Reload"/> loads the same key again (the data may have changed). A reload asked while a load is under way
/// doesn't cancel it: that one is applied, then one more load runs, however many reloads were asked meanwhile.
/// </para>
/// <para>
/// A load that fails gives <see cref="Problem"/> the text <c>describe</c> gives for its exception. An exception it gives
/// no text for (null, or no <c>describe</c>) is a bug in the app, so it is thrown on the dispatcher's thread, where an
/// exception thrown by the app's code fails the app, in work posted there. The outcome of a load superseded by a newer
/// key is dropped, but for such an exception; its <see cref="OperationCanceledException"/> for the token it was given
/// is dropped too. Once the resource is disposed, every outcome is dropped: what failed as it was torn down, nobody
/// is waiting for.
/// </para>
/// <para>
/// Created while an owner is current (in a component, in a computation's run), the resource belongs to it and is
/// disposed with it, as a computation is; disposed on its own, the owner lets go of it. It lives on the dispatcher's
/// thread: it is created, read, reloaded and disposed there.
/// </para>
/// </remarks>
/// <typeparam name="TKey">What a value is loaded for.</typeparam>
/// <typeparam name="TValue">The value loaded.</typeparam>
public sealed class Resource<TKey, TValue> : IDisposable, IOwned
{
    private Dispatcher? _dispatcher;
    private readonly Func<TKey> _keyOf;
    private readonly Func<TKey, CancellationToken, Task<TValue>> _load;
    private readonly Func<Exception, string?>? _describe;
    private readonly IEqualityComparer<TKey> _keyComparer;
    private readonly TValue _initial;
    private readonly Signal<TValue> _current;
    private readonly Signal<TValue> _latest;
    private readonly Signal<bool> _loading = new(false);
    private readonly Signal<string?> _problem = new(null);
    private readonly Owner? _owner;
    private Effect? _watch;
    private TKey _key = default!;
    private bool _hasKey;
    // Counts loads begun, so an outcome knows whether a later load has taken its place.
    private int _generation;
    private CancellationTokenSource? _cancel;
    private bool _again;
    private TaskCompletionSource? _settled;
    private bool _disposed;

    /// <param name="dispatcher">The thread the resource lives on, where outcomes are applied.</param>
    /// <param name="key">What to load for: a function of signals, run again when they change.</param>
    /// <param name="load">Loads the value for a key; the token is cancelled when the load is superseded or the resource disposed.</param>
    /// <param name="initial">The value before anything was loaded, and of <see cref="Current"/> while a key's value loads.</param>
    /// <param name="describe">The text telling why a load failed, for an exception the app expects (a file unreadable, a server down); null for any other.</param>
    /// <param name="keyComparer">Whether two keys are the same key; by default, as their type says.</param>
    public Resource(Dispatcher dispatcher, Func<TKey> key, Func<TKey, CancellationToken, Task<TValue>> load, TValue initial,
        Func<Exception, string?>? describe = null, IEqualityComparer<TKey>? keyComparer = null)
        : this(key, load, initial, describe, keyComparer)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        Start(dispatcher);
    }

    private Resource(Func<TKey> key, Func<TKey, CancellationToken, Task<TValue>> load, TValue initial, Func<Exception, string?>? describe,
        IEqualityComparer<TKey>? keyComparer)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(load);
        _keyOf = key;
        _load = load;
        _describe = describe;
        _keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        _initial = initial;
        _current = new Signal<TValue>(initial);
        _latest = new Signal<TValue>(initial);
        _owner = Owner.Current;
        _owner?.Adopt(this);
    }

    /// <summary>
    /// A resource that loads nothing until <see cref="Start(Dispatcher)"/> gives it the thread it lives on: for one
    /// created where that thread isn't known yet (in a block built for a window that hasn't opened). Until then it is
    /// still: its values are <c>initial</c>, it isn't loading, and a reload does nothing (it loads once started).
    /// </summary>
    internal static Resource<TKey, TValue> Unstarted(Func<TKey> key, Func<TKey, CancellationToken, Task<TValue>> load, TValue initial,
        Func<Exception, string?>? describe = null, IEqualityComparer<TKey>? keyComparer = null) =>
        new(key, load, initial, describe, keyComparer);

    /// <summary>Starts watching the key, loading for it at once, with outcomes applied on <paramref name="dispatcher"/>.</summary>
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
    /// The value loaded for the key now: <c>initial</c> while a new key's value loads, and if it couldn't be loaded; a
    /// reload keeps the value it loads again until it has another.
    /// </summary>
    public IReadOnlySignal<TValue> Current => _current;

    /// <summary>The value last loaded, for whichever key: what was shown stays shown while the next key's value loads.</summary>
    public IReadOnlySignal<TValue> Latest => _latest;

    /// <summary>Whether a load is under way.</summary>
    public IReadOnlySignal<bool> Loading => _loading;

    /// <summary>Why the last load failed, as <c>describe</c> told; null while loading, and once a load succeeded.</summary>
    public IReadOnlySignal<string?> Problem => _problem;

    /// <summary>
    /// Done once no load is under way: the values shown are those of the latest key and reload asked for (or the
    /// resource was disposed). It doesn't fail when a load does.
    /// </summary>
    public Task Settled => _settled?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Loads the key again now, or after the load under way if there is one; returns <see cref="Settled"/>. A key
    /// changed but not yet watched (in a batch) is loaded for instead, once.
    /// </summary>
    public Task Reload()
    {
        if (_disposed || _dispatcher is null) return Settled;
        _dispatcher.VerifyAccess();
        var generation = _generation;
        // Inside a batch, the key's change waits to be seen: a load of the key before it would be superseded at once.
        _watch!.RunIfStale();
        if (_generation != generation) return Settled;
        if (_loading.Peek()) _again = true;
        else Reactive.Detached(this, static resource => resource.Load());
        return Settled;
    }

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

    private void Watch()
    {
        var key = _keyOf();
        if (_hasKey && _keyComparer.Equals(key, _key)) return;
        _key = key;
        _hasKey = true;
        Reactive.Detached(this, static resource =>
        {
            resource._current.Value = resource._initial;
            resource.Load();
        });
    }

    /// <summary>Starts loading the key now, taking the place of a load under way.</summary>
    private void Load()
    {
        if (_disposed) return;
        _cancel?.Cancel();
        _again = false;
        var generation = ++_generation;
        var cancel = _cancel = new CancellationTokenSource();
        _problem.Value = null;
        Task<TValue> task;
        try
        {
            task = _load(_key, cancel.Token);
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
            var (resource, generation, cancel) = ((Resource<TKey, TValue>, int, CancellationTokenSource))state!;
            // Applied in a batch: the effects of what it sets run once the resource is in order again (one may change
            // the key, or dispose the resource), never between its value and the end of its loading.
            resource._dispatcher!.Post(() => Reactive.Batch((resource, generation, cancel, task),
                static outcome => outcome.resource.Complete(outcome.generation, outcome.cancel, outcome.task)));
        }, (this, generation, cancel), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Complete(int generation, CancellationTokenSource cancel, Task<TValue> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            if (generation != _generation || _disposed) return;
            Reactive.Batch((this, task.Result), static state =>
            {
                state.Item1._current.Value = state.Item2;
                state.Item1._latest.Value = state.Item2;
            });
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
        Finish();
    }

    /// <summary>The load under way is done: one more runs if a reload was asked meanwhile.</summary>
    private void Finish()
    {
        _cancel = null;
        if (_again)
        {
            Load();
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
