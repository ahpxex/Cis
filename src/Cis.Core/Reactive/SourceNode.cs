namespace Cis.Reactive;

/// <summary>A node whose value can be observed: a <see cref="Signal{T}"/> or a <see cref="Computed{T}"/>.</summary>
public abstract class SourceNode
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private HashSet<Computation>? _observers;

    internal int ObserverCount => _observers?.Count ?? 0;

    internal void AddObserver(Computation c) => (_observers ??= []).Add(c);

    internal void RemoveObserver(Computation c) => _observers?.Remove(c);

    /// <summary>Marks every direct observer stale with <paramref name="state"/>.</summary>
    internal void NotifyObservers(NodeState state)
    {
        if (_observers is null || _observers.Count == 0) return;
        // Copy: marking can re-enter and mutate the set (e.g. an effect disposing itself).
        var snapshot = new Computation[_observers.Count];
        _observers.CopyTo(snapshot);
        foreach (var o in snapshot) o.MarkStale(state);
    }

    /// <summary>Forces direct observers to Dirty after this node's value changed during a pull.</summary>
    internal void MarkObserversDirty()
    {
        if (_observers is null) return;
        foreach (var o in _observers) o.State = NodeState.Dirty;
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
