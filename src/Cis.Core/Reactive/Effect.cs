namespace Cis.Reactive;

/// <summary>
/// A side effect that runs immediately and re-runs whenever a reactive value it read changes.
/// Cleanups registered with <see cref="Reactive.OnCleanup"/> during a run execute before the next run and on disposal.
/// </summary>
public sealed class Effect : Computation
{
    private readonly Action _action;

    public Effect(Action action)
        : this(action, null)
    {
    }

    /// <param name="label">What the effect is for, as code wrote it, for tools to name it (<see cref="Computation.Label"/>).</param>
    internal Effect(Action action, string? label)
    {
        _action = action;
        Label = label;
        Execute();
    }

    private protected override void OnBecameStale() => ReactiveRuntime.Current.EnqueueEffect(this);

    internal void RunIfStale() => UpdateIfNecessary();

    private protected override void Evaluate() => _action();
}
