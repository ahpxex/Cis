namespace Cis.Threading;

/// <summary>Routes <c>await</c> continuations back onto the UI thread through its <see cref="Dispatcher"/>.</summary>
public sealed class DispatcherSynchronizationContext(Dispatcher dispatcher) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => dispatcher.Post(() => d(state));

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (dispatcher.CheckAccess())
        {
            d(state);
            return;
        }
        dispatcher.InvokeAsync(() => d(state)).GetAwaiter().GetResult();
    }

    public override SynchronizationContext CreateCopy() => new DispatcherSynchronizationContext(dispatcher);
}
