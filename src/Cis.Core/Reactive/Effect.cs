namespace Cis.Reactive;

/// <summary>
/// A side effect that runs immediately and re-runs whenever a reactive value it read changes.
/// Cleanups registered with <see cref="Reactive.OnCleanup"/> during a run execute before the next run and on disposal.
/// </summary>
public sealed class Effect : Computation
{
    private readonly Action _action;

    public Effect(Action action)
    {
        _action = action;
        Execute();
    }

    private protected override void OnBecameStale() => ReactiveRuntime.Current.EnqueueEffect(this);

    internal void RunIfStale() => UpdateIfNecessary();

    private protected override void Evaluate() => _action();
}
