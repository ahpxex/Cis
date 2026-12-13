namespace Cis.Reactive;

/// <summary>
/// A computation that runs only when asked: <see cref="Run"/> runs an action and records the reactive values it reads,
/// and when one of them changes the reaction calls back once (until it runs again), rather than running by itself.
/// </summary>
/// <remarks>
/// <para>
/// It is how work that happens at its own time, such as measuring and drawing in a frame, follows the values it read:
/// the callback marks the work to do again and asks for a frame, and the frame runs it.
/// </para>
/// <para>
/// What a run creates (an element built while measuring) belongs to the owner current when <see cref="Run"/> was
/// called, not to the run: the reaction runs again whenever its values change, which would dispose them. Cleanups
/// registered during a run (<see cref="Reactive.OnCleanup"/>) run before the next run and on disposal.
/// </para>
/// </remarks>
public sealed class Reaction : Computation
{
    private readonly Action _invalidated;
    private Action? _action;

    /// <param name="invalidated">
    /// Called when a value the last run read changes (or one an earlier run read, see <see cref="RunAlongside"/>); once
    /// until the reaction runs again.
    /// </param>
    public Reaction(Action invalidated)
        : this(invalidated, null)
    {
    }

    /// <param name="label">What the reaction follows, for tools to name it (<see cref="Computation.Label"/>).</param>
    internal Reaction(Action invalidated, string? label)
    {
        ArgumentNullException.ThrowIfNull(invalidated);
        _invalidated = invalidated;
        Label = label;
    }

    /// <summary>
    /// Whether a value read by the last run (or by an earlier one, see <see cref="RunAlongside"/>) has changed since, or the
    /// reaction hasn't run yet.
    /// </summary>
    public bool IsInvalidated => State != NodeState.Clean;

    /// <summary>Runs <paramref name="action"/>, tracking what it reads in place of what the last run read.</summary>
    public void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        VerifyAccess();
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _action = action;
        try
        {
            Execute();
        }
        finally
        {
            _action = null;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/>, tracking what it reads alongside what the runs since the reaction was last
    /// invalidated read: the reaction calls back when any of them changes. For work that keeps the results of earlier
    /// runs and uses them again (measurements kept for each size measured in): each result read its own values, and the
    /// reaction must call back when any of those change. Invalidated (or not run yet), it runs as <see cref="Run"/> does,
    /// starting the reads afresh.
    /// </summary>
    public void RunAlongside(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        VerifyAccess();
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _action = action;
        KeepsEarlierReads = State == NodeState.Clean;
        try
        {
            Execute();
        }
        finally
        {
            _action = null;
            KeepsEarlierReads = false;
        }
    }

    private protected override bool OwnsWhatItCreates => false;

    private protected override void OnBecameStale() => _invalidated();

    private protected override void Evaluate() => _action!();
}
