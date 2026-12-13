namespace Cis.Reactive;

/// <summary>A node whose value can be observed: a <see cref="Signal{T}"/> or a <see cref="Computed{T}"/>.</summary>
public abstract class SourceNode
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private HashSet<Computation>? _observers;

    internal int ObserverCount => _observers?.Count ?? 0;

    /// <summary>
    /// Goes up each time the value changes, so a computation that isn't subscribed (a computed nobody watches) can tell,
    /// by comparing it with the version it read, whether it must run again.
    /// </summary>
    internal int Version;

    internal void AddObserver(Computation c)
    {
        if ((_observers ??= []).Add(c) && _observers.Count == 1) OnWatched();
    }

    internal void RemoveObserver(Computation c)
    {
        if (_observers is not null && _observers.Remove(c) && _observers.Count == 0) OnUnwatched();
    }

    /// <summary>Called when the node gains its first observer.</summary>
    private protected virtual void OnWatched()
    {
    }

    /// <summary>Called when the node loses its last observer.</summary>
    private protected virtual void OnUnwatched()
    {
    }

    /// <summary>The value changed: moves the version on and marks every direct observer to run again.</summary>
    internal void Changed()
    {
        Version++;
        ReactiveRuntime.Current.Version++;
        NotifyObservers(NodeState.Dirty);
    }

    /// <summary>Marks every direct observer stale with <paramref name="state"/>.</summary>
    internal void NotifyObservers(NodeState state)
    {
        if (_observers is null || _observers.Count == 0) return;
        // Copy: marking can re-enter and mutate the set (e.g. an effect disposing itself). Notifications nest (a
        // computed going stale notifies its own observers), so each level has its own buffer.
        var runtime = ReactiveRuntime.Current;
        var count = _observers.Count;
        var snapshot = runtime.RentSnapshot(count);
        try
        {
            _observers.CopyTo(snapshot);
            for (var i = 0; i < count; i++) snapshot[i].MarkStale(state);
        }
        finally
        {
            runtime.ReturnSnapshot(snapshot, count);
        }
    }

    /// <summary>
    /// Makes the direct observers waiting to check their sources (<see cref="NodeState.Check"/>) re-run, after this
    /// node's value changed during a pull.
    /// </summary>
    /// <remarks>
    /// A clean observer stays clean: this node told it to check when it went stale, so a clean one has run since, and
    /// read the new value (reading a computed brings it up to date first). The observer reading it right now, in the
    /// middle of its own run, is one; marking it dirty would leave it dirty without being queued, and a stale node
    /// ignores further notifications, so it would never run again.
    /// </remarks>
    internal void MarkObserversDirty()
    {
        if (_observers is null) return;
        foreach (var o in _observers)
        {
            if (o.State == NodeState.Check) o.State = NodeState.Dirty;
        }
    }

    protected internal void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException(
                "Reactive state can only be accessed from the thread that created it. " +
                "Use Dispatcher.Post to marshal the change onto the UI thread.");
        }
    }
}

internal enum NodeState : byte
{
    Clean = 0,
    /// <summary>An upstream computed may have changed; sources must be checked before re-running.</summary>
    Check = 1,
    /// <summary>A direct source changed; the computation must re-run.</summary>
    Dirty = 2,
}
