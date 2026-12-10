namespace Cis.Reactive;

/// <summary>
/// Base class of derived nodes (<see cref="Computed{T}"/> and <see cref="Effect"/>): it runs a function,
/// records the sources read during the run, and re-runs when one of them changes.
/// </summary>
/// <remarks>
/// Running again doesn't allocate once the node has run with as many sources and owned children as it has now: the
/// lists of sources alternate between runs, and the scope that owns what a run creates is reset rather than replaced.
/// Bindings that re-run every frame (a scroll offset, an animated value) cost nothing to the collector.
/// </remarks>
public abstract class Computation : SourceNode, IDisposable
{
    private List<SourceNode> _sources = [];
    private List<SourceNode> _spareSources = [];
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

    /// <summary>
    /// How many times the computation has run, for tools that show why something updates (often, or never); counted,
    /// not timed, so it costs an add a run.
    /// </summary>
    internal int Runs;

    /// <summary>What the computation is for, as code wrote it (a binding's setter), for tools to name it; null if nobody said.</summary>
    internal string? Label;

    /// <summary>How many reactive values the computation read in its last run.</summary>
    internal int SourceCount => _sources.Count;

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
        var wasClean = State == NodeState.Clean;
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
            // Bringing a source up to date runs user code, which may dispose this node (clearing its sources): stop
            // then. Nothing else changes the list before this node runs.
            var sources = _sources;
            for (var i = 0; i < sources.Count; i++)
            {
                if (sources[i] is Computation c)
                {
                    c.UpdateIfNecessary();
                    if (IsDisposed) return;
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
        if (_ownedScope is null) _ownedScope = new OwnedScope();
        else _ownedScope.Reset();

        var rt = ReactiveRuntime.Current;
        var previousObserver = rt.Observer;
        var previousOwner = rt.Owner;
        _spareSources.Clear();
        _nextSources = _spareSources;
        rt.Observer = this;
        if (OwnsWhatItCreates) rt.Owner = _ownedScope;
        State = NodeState.Clean; // writes during evaluation may re-dirty this node
        Runs++;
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
            var previous = _sources;
            foreach (var old in previous)
            {
                if (!next.Contains(old)) old.RemoveObserver(this);
            }
            previous.Clear();
            _spareSources = previous;
            _sources = next;
            // Disposed during the run: what it read after that subscribed it again.
            if (IsDisposed) Unsubscribe();
        }
        // Effects queued while this computation ran were deferred (see FlushIfIdle); run them now
        // unless an outer computation is still evaluating.
        if (previousObserver is null) rt.FlushIfIdle();
    }

    private protected abstract void Evaluate();

    /// <summary>
    /// Whether computations created during a run belong to the run (disposed before the next one) rather than to the
    /// owner current when it started. Cleanups registered during a run always belong to the run.
    /// </summary>
    private protected virtual bool OwnsWhatItCreates => true;

    internal void AddCleanup(Action cleanup) => (_ownedScope ??= new OwnedScope()).AddCleanupInternal(cleanup);

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Unsubscribe();
        _ownedScope?.Dispose();
        _ownedScope = null;
        _parentOwner?.Release(this);
        _parentOwner = null;
        GC.SuppressFinalize(this);
    }

    private void Unsubscribe()
    {
        foreach (var s in _sources) s.RemoveObserver(this);
        _sources.Clear();
    }

    private sealed class OwnedScope : Owner
    {
        public void AddCleanupInternal(Action cleanup) => AddCleanup(cleanup);

        public void Reset() => ResetOwned();
    }
}
