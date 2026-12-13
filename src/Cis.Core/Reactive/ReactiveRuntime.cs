namespace Cis.Reactive;

/// <summary>
/// Per-thread state of the reactive graph: the computation currently tracking reads, the active owner,
/// batching depth and the queue of effects waiting to run.
/// </summary>
/// <remarks>
/// The graph is single-threaded by design. Every node remembers the thread that created it and rejects
/// access from other threads, the same affinity rule UI toolkits apply to their element trees.
/// </remarks>
internal sealed class ReactiveRuntime
{
    private const int MaxFlushIterations = 100_000;

    [ThreadStatic] private static ReactiveRuntime? s_current;

    public static ReactiveRuntime Current => s_current ??= new ReactiveRuntime();

    public Computation? Observer;
    public Owner? Owner;
    public int BatchDepth;

    /// <summary>
    /// Goes up whenever any value on this thread changes: a computed nobody watches that last made sure of its value at
    /// this version needn't look at its sources again.
    /// </summary>
    public int Version;
    private readonly Queue<Effect> _pendingEffects = new();
    private bool _flushing;
    // Buffers observers are copied into while they are marked stale, one per level of nesting (a computed going stale
    // marks its own observers), kept and grown rather than taken from ArrayPool<T>.Shared: the shared pool empties
    // itself on a full collection under memory pressure, and the next mark would allocate again.
    private readonly List<Computation[]> _snapshots = new();
    private int _snapshotDepth;

    /// <summary>A buffer for <paramref name="count"/> observers, for this level of marking; give it back with <see cref="ReturnSnapshot"/>.</summary>
    public Computation[] RentSnapshot(int count)
    {
        if (_snapshotDepth == _snapshots.Count) _snapshots.Add(new Computation[Math.Max(count, 8)]);
        var buffer = _snapshots[_snapshotDepth];
        if (buffer.Length < count) _snapshots[_snapshotDepth] = buffer = new Computation[Math.Max(count, buffer.Length * 2)];
        _snapshotDepth++;
        return buffer;
    }

    /// <summary>Gives back the buffer of the innermost marking, clearing the <paramref name="count"/> observers it held.</summary>
    public void ReturnSnapshot(Computation[] buffer, int count)
    {
        Array.Clear(buffer, 0, count);
        _snapshotDepth--;
    }

    public void Track(SourceNode source)
    {
        Observer?.AddSource(source);
    }

    public void EnqueueEffect(Effect effect) => _pendingEffects.Enqueue(effect);

    /// <summary>Runs queued effects unless a batch, a flush or a computation's evaluation is in progress.</summary>
    public void FlushIfIdle()
    {
        if (BatchDepth > 0 || _flushing || Observer is not null) return;
        _flushing = true;
        try
        {
            var iterations = 0;
            while (_pendingEffects.TryDequeue(out var effect))
            {
                if (++iterations > MaxFlushIterations)
                {
                    _pendingEffects.Clear();
                    throw new InvalidOperationException(
                        "Reactive effects did not settle: an effect keeps re-triggering itself (possible cycle).");
                }
                effect.RunIfStale();
            }
        }
        finally
        {
            _flushing = false;
        }
    }
}
