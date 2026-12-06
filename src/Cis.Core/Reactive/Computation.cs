namespace Cis.Reactive;

/// <summary>
/// Base class of derived nodes (<see cref="Computed{T}"/> and <see cref="Effect"/>): it runs a function,
/// records the sources read during the run, and re-runs when one of them changes.
/// </summary>
public abstract class Computation : SourceNode, IDisposable
{
    private List<SourceNode> _sources = [];
    private List<SourceNode>? _nextSources;
    private OwnedScope? _ownedScope;
    private Owner? _parentOwner;
    internal NodeState State = NodeState.Dirty;

    private protected Computation()
    {
        _parentOwner = ReactiveRuntime.Current.Owner;
        _parentOwner?.Adopt(this);
    }

    public bool IsDisposed { get; private set; }

    internal void AddSource(SourceNode source)
    {
        var next = _nextSources!;
        if (next.Contains(source)) return;
        next.Add(source);
        // Subscribe on first read, not after the run, so a write later in this same run re-dirties us.
        if (!_sources.Contains(source)) source.AddObserver(this);
    }

    internal virtual void MarkStale(NodeState state)
    {
        if (State >= state) return;
        bool wasClean = State == NodeState.Clean;
        State = state;
        if (wasClean) OnBecameStale();
    }

    /// <summary>Called the first time this node leaves the Clean state.</summary>
    private protected abstract void OnBecameStale();

    /// <summary>Brings the node up to date, re-running only if a source really changed.</summary>
    internal void UpdateIfNecessary()
    {
        if (IsDisposed) return;
        if (State == NodeState.Check)
        {
            foreach (var source in _sources.ToArray())
            {
                if (source is Computation c)
                {
                    c.UpdateIfNecessary();
                    if (State == NodeState.Dirty) break;
                }
            }
        }
        if (State == NodeState.Dirty)
        {
            Execute(); // resets State itself, so a write during evaluation can re-dirty the node
        }
        else
        {
            State = NodeState.Clean;
        }
    }

    /// <summary>Runs <see cref="Evaluate"/> with dependency tracking and rewires subscriptions.</summary>
    private protected void Execute()
    {
        // Nested computations and cleanups from the previous run belong to that run only.
        _ownedScope?.Dispose();
        _ownedScope = new OwnedScope();

        var rt = ReactiveRuntime.Current;
        var previousObserver = rt.Observer;
        var previousOwner = rt.Owner;
        _nextSources = new List<SourceNode>(_sources.Count);
        rt.Observer = this;
        rt.Owner = _ownedScope;
        State = NodeState.Clean; // writes during evaluation may re-dirty this node
        try
        {
            Evaluate();
        }
        finally
        {
            rt.Observer = previousObserver;
            rt.Owner = previousOwner;
            var next = _nextSources;
            _nextSources = null;
            foreach (var old in _sources)
            {
                if (!next.Contains(old)) old.RemoveObserver(this);
            }
            _sources = next;
        }
        // Effects queued while this computation ran were deferred (see FlushIfIdle); run them now
        // unless an outer computation is still evaluating.
        if (previousObserver is null) rt.FlushIfIdle();
    }

    private protected abstract void Evaluate();

    internal void AddCleanup(Action cleanup) => (_ownedScope ??= new OwnedScope()).AddCleanupInternal(cleanup);

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        foreach (var s in _sources) s.RemoveObserver(this);
        _sources.Clear();
        _ownedScope?.Dispose();
        _ownedScope = null;
        _parentOwner?.Release(this);
        _parentOwner = null;
        GC.SuppressFinalize(this);
    }

    private sealed class OwnedScope : Owner
    {
        public void AddCleanupInternal(Action cleanup) => AddCleanup(cleanup);
    }
}
