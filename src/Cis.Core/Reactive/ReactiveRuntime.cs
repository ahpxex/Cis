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
    private readonly Queue<Effect> _pendingEffects = new();
    private bool _flushing;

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
            int iterations = 0;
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
