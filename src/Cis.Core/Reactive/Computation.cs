namespace Cis.Reactive;

/// <summary>
/// Base class of derived nodes (<see cref="Computed{T}"/>, <see cref="Effect"/> and <see cref="Reaction"/>): it runs a
/// function, records the sources read during the run, and re-runs when one of them changes.
/// </summary>
/// <remarks>
/// <para>
/// Recording what a run reads costs the same for every read, however many there are: reads are matched by position
/// against the last run's, and while they come in the same order (the usual case: the same code over the same values)
/// nothing is looked up or subscribed again. From the first read out of place, the rest are collected in a second list,
/// checked for repeats in a set once there are more than a few. A computed counting ten thousand items' flags re-runs
/// in time proportional to ten thousand, not to its square.
/// </para>
/// <para>
/// Running again doesn't allocate once the node has run with as many sources and owned children as it has now: the
/// lists of sources are kept between runs, and the scope that owns what a run creates is reset rather than replaced.
/// Bindings that re-run every frame (a scroll offset, an animated value) cost nothing to the collector.
/// </para>
/// </remarks>
public abstract class Computation : SourceNode, IDisposable, IOwned
{
    // Up to this many reads in a run, repeats are found by looking through them; past it, in a set.
    private const int LinearLookups = 16;

    // What the last run read, in order, without repeats, and the version of each it saw.
    private readonly List<SourceNode> _sources = [];
    private readonly List<int> _versions = [];
    // What the run in progress read out of step with the last one (from the first read that didn't match), and when
    // there were many reads, everything it read so far.
    private readonly List<SourceNode> _later = [];
    private readonly List<int> _laterVersions = [];
    private HashSet<SourceNode>? _seen;
    private bool _seenInUse;
    private int _matched;
    private bool _diverged;
    private bool _running;
    // Whether the run in progress subscribed to what it read, and whether being watched changed while it ran.
    private bool _subscribing;
    private bool _watchChangedWhileRunning;
    private OwnedScope? _ownedScope;
    private Owner? _parentOwner;
    internal NodeState State = NodeState.Dirty;

    private protected Computation()
    {
        _parentOwner = ReactiveRuntime.Current.Owner;
        _parentOwner?.Adopt(this);
    }

    public bool IsDisposed { get; private set; }

    int IOwned.SlotInOwner { get; set; }

    /// <summary>
    /// How many times the computation has run, for tools that show why something updates (often, or never); counted,
    /// not timed, so it costs an add a run.
    /// </summary>
    internal int Runs;

    /// <summary>What the computation is for, as code wrote it (a binding's setter), for tools to name it; null if nobody said.</summary>
    internal string? Label;

    /// <summary>How many reactive values the computation read in its last run.</summary>
    internal int SourceCount => _sources.Count;

    /// <summary>
    /// Whether the computation is subscribed to what it reads, so changes are pushed to it. Effects and reactions always
    /// are; a computed only while something observes it (see <see cref="Computed{T}"/>).
    /// </summary>
    private protected virtual bool IsWatched => true;

    internal void AddSource(SourceNode source)
    {
        if (!_diverged)
        {
            if (_matched < _sources.Count && ReferenceEquals(_sources[_matched], source))
            {
                // Same as last time at this place: already subscribed.
                _versions[_matched] = source.Version;
                if (_seenInUse) _seen!.Add(source);
                _matched++;
                return;
            }
            if (HasRead(source)) return;
            _diverged = true;
        }
        else if (HasRead(source))
        {
            return;
        }
        _later.Add(source);
        _laterVersions.Add(source.Version);
        if (_seenInUse) _seen!.Add(source);
        // Subscribe on first read, not after the run, so a write later in this same run re-dirties us.
        if (_subscribing) source.AddObserver(this);
    }

    /// <summary>Whether the run in progress has read <paramref name="source"/> already.</summary>
    private bool HasRead(SourceNode source)
    {
        if (!_seenInUse)
        {
            if (_matched + _later.Count <= LinearLookups)
            {
                for (var i = 0; i < _matched; i++)
                {
                    if (ReferenceEquals(_sources[i], source)) return true;
                }
                foreach (var read in _later)
                {
                    if (ReferenceEquals(read, source)) return true;
                }
                return false;
            }
            var seen = _seen ??= new HashSet<SourceNode>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < _matched; i++) seen.Add(_sources[i]);
            foreach (var read in _later) seen.Add(read);
            _seenInUse = true;
        }
        return _seen!.Contains(source);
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
    internal virtual void UpdateIfNecessary()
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

    /// <summary>
    /// For a node not subscribed to its sources: whether one of them changed since the last run read it, bringing the
    /// computed ones up to date first (which is how they find out themselves).
    /// </summary>
    private protected bool AnySourceChanged()
    {
        var sources = _sources;
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (source is Computation c)
            {
                c.UpdateIfNecessary();
                if (IsDisposed) return false;
            }
            if (source.Version != _versions[i]) return true;
        }
        return false;
    }

    /// <summary>Subscribes to everything the last run read (the node is being watched again).</summary>
    private protected void SubscribeToSources()
    {
        if (_running)
        {
            _watchChangedWhileRunning = true;
            return;
        }
        foreach (var source in _sources) source.AddObserver(this);
    }

    /// <summary>Lets go of everything the last run read (nothing watches the node any more), keeping the list.</summary>
    private protected void UnsubscribeFromSources()
    {
        if (_running)
        {
            _watchChangedWhileRunning = true;
            return;
        }
        foreach (var source in _sources) source.RemoveObserver(this);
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
        _matched = 0;
        _diverged = false;
        _seenInUse = false;
        _running = true;
        _subscribing = IsWatched;
        _watchChangedWhileRunning = false;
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
            _running = false;
            Settle();
            // Disposed during the run: let go of everything it read.
            if (IsDisposed) Unsubscribe();
        }
        // Effects queued while this computation ran were deferred (see FlushIfIdle); run them now
        // unless an outer computation is still evaluating.
        if (previousObserver is null) rt.FlushIfIdle();
    }

    /// <summary>
    /// Makes what the run read the node's sources (with what the earlier runs read, when it keeps them), and brings the
    /// subscriptions in line with whether the node is watched.
    /// </summary>
    private void Settle()
    {
        var sources = _sources;
        if (KeepsEarlierReads)
        {
            KeepEarlierReads();
        }
        else
        {
            LetGoOfUnread();
        }
        if (_seenInUse)
        {
            _seen!.Clear();
            _seenInUse = false;
        }
        var watched = IsWatched;
        if (_watchChangedWhileRunning || watched != _subscribing)
        {
            // Being watched started or stopped while the run was in progress: what it subscribed to doesn't say what it
            // should be subscribed to now. Subscribing is idempotent, and so is letting go.
            foreach (var source in sources)
            {
                if (watched) source.AddObserver(this);
                else source.RemoveObserver(this);
            }
            _watchChangedWhileRunning = false;
        }
    }

    /// <summary>
    /// Whether the run in progress adds what it reads to what the earlier runs read, rather than taking its place: set by
    /// <see cref="Reaction.RunAlongside"/>, for work whose earlier results stay in use (measurements kept for other
    /// sizes), so that a change to anything any of them read calls back.
    /// </summary>
    private protected bool KeepsEarlierReads;

    /// <summary>Lets go of what the last run read and this one didn't, and puts the reads out of step after the ones that matched.</summary>
    private void LetGoOfUnread()
    {
        var sources = _sources;
        if (_subscribing)
        {
            // What the last run read past the matched part and this one didn't: when everything matched, that is all of
            // it (the lists have no repeats); otherwise the ones the run didn't read later.
            for (var i = _matched; i < sources.Count; i++)
            {
                var old = sources[i];
                if (_diverged && ReadLater(old)) continue;
                old.RemoveObserver(this);
            }
        }
        sources.RemoveRange(_matched, sources.Count - _matched);
        _versions.RemoveRange(_matched, _versions.Count - _matched);
        if (_diverged)
        {
            sources.AddRange(_later);
            _versions.AddRange(_laterVersions);
            _later.Clear();
            _laterVersions.Clear();
        }
    }

    /// <summary>
    /// Keeps what the earlier runs read, subscribed, and adds what this run read besides (the reads out of step that
    /// weren't among them), each once.
    /// </summary>
    private void KeepEarlierReads()
    {
        if (!_diverged) return;
        var sources = _sources;
        var earlier = sources.Count;
        // The earlier reads past the matched part, looked through for each read out of step: in a set when both are many.
        HashSet<SourceNode>? kept = null;
        if ((earlier - _matched) * _later.Count > LinearLookups * LinearLookups)
        {
            kept = new HashSet<SourceNode>(ReferenceEqualityComparer.Instance);
            for (var i = _matched; i < earlier; i++) kept.Add(sources[i]);
        }
        for (var j = 0; j < _later.Count; j++)
        {
            var read = _later[j];
            var at = -1;
            if (kept is null)
            {
                for (var i = _matched; i < earlier; i++)
                {
                    if (ReferenceEquals(sources[i], read))
                    {
                        at = i;
                        break;
                    }
                }
            }
            else if (kept.Contains(read))
            {
                at = sources.IndexOf(read, _matched, earlier - _matched);
            }
            if (at >= 0)
            {
                _versions[at] = _laterVersions[j];
                continue;
            }
            sources.Add(read);
            _versions.Add(_laterVersions[j]);
        }
        _later.Clear();
        _laterVersions.Clear();
    }

    private bool ReadLater(SourceNode source)
    {
        if (_seenInUse) return _seen!.Contains(source);
        foreach (var read in _later)
        {
            if (ReferenceEquals(read, source)) return true;
        }
        return false;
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
        // Disposed by its own run (user code): the run settles its reads first, then lets go of them (see Execute).
        if (!_running) Unsubscribe();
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
        _versions.Clear();
    }

    private sealed class OwnedScope : Owner
    {
        public void AddCleanupInternal(Action cleanup) => AddCleanup(cleanup);

        public void Reset() => ResetOwned();
    }
}
