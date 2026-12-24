using System.Diagnostics;
using System.Globalization;
using Cis.Threading;

namespace Cis.Platform.Windows.Tests;

/// <summary>The test's thread as the UI thread: a dispatcher whose work runs as <see cref="Until"/> waits.</summary>
internal sealed class UiThread : IDisposable
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10 * (double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), CultureInfo.InvariantCulture, out var scale) && scale > 0 ? scale : 1));

    private readonly SynchronizationContext? _previous = SynchronizationContext.Current;

    public UiThread()
    {
        Dispatcher = new Dispatcher(() => { });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
    }

    public Dispatcher Dispatcher { get; }

    /// <summary>Runs the posted work until <paramref name="condition"/> holds.</summary>
    public void Until(Func<bool> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            _ = Dispatcher.RunPending();
            if (condition()) return;
            if (clock.Elapsed > s_timeout) Assert.Fail($"Waited {s_timeout.TotalSeconds:0} seconds for {what}.");
            Thread.Sleep(1);
        }
    }

    /// <summary>The result of <paramref name="task"/>, once it has completed here.</summary>
    public T Wait<T>(Task<T> task, string what)
    {
        Until(() => task.IsCompleted, what);
        return task.GetAwaiter().GetResult();
    }

    public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
}
