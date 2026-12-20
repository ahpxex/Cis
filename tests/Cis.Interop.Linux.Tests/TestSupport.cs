using System.Collections.Concurrent;
using System.Globalization;

namespace Cis.Interop.Linux.Tests;

internal static class Waits
{
    /// <summary>How long a test waits for something another process or thread does: 10 seconds, times <c>CIS_WAIT_SCALE</c>.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(10 * (double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), CultureInfo.InvariantCulture, out var scale) && scale > 0 ? scale : 1));

    /// <summary>Waits for <paramref name="task"/>, failing the test with a timeout rather than hanging it (or ending with the test run).</summary>
    public static Task<T> Within<T>(this Task<T> task) => task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

    public static Task Within(this Task task) => task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

    /// <summary>
    /// Has <paramref name="from"/> ping <paramref name="to"/> and waits for the answer: the bus keeps the order of one
    /// connection's messages to another, and <paramref name="to"/> handles what it receives in order, so everything
    /// <paramref name="from"/> sent before has been handled (to check that something didn't happen).
    /// </summary>
    public static Task RoundTripAsync(DBusConnection from, DBusConnection to) =>
        from.CallAsync(DBusMessageWriter.MethodCall(to.UniqueName, "/", DBusConnection.PeerInterface, "Ping")).Within();

    /// <summary>Waits until <paramref name="condition"/> holds, checking every few milliseconds, failing after <see cref="Timeout"/>.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Timeout.TotalSeconds:0} seconds for {what}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>A delivery context of the test's own: one thread running what is posted, in order.</summary>
internal sealed class QueueContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly Thread _thread;
    private int _posted;

    public QueueContext()
    {
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
        })
        { IsBackground = true, Name = "Test delivery context" };
        _thread.Start();
    }

    /// <summary>Whether the calling code runs on the context's thread.</summary>
    public bool IsCurrent => Thread.CurrentThread == _thread;

    /// <summary>How many callbacks were posted.</summary>
    public int Posted => Volatile.Read(ref _posted);

    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref _posted);
        _queue.Add((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("A connection only posts.");

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join();
        _queue.Dispose();
    }
}

/// <summary>An interface whose calls go to <paramref name="handle"/> and properties to a dictionary.</summary>
internal sealed class TestInterface(DBusInterfaceInfo info, Func<DBusMethodCall, bool>? handle = null) : DBusInterface(info)
{
    public Dictionary<string, DBusValue> Properties { get; } = [];

    public override bool HandleCall(DBusMethodCall call) => handle?.Invoke(call) ?? false;

    public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
    {
        if (!Properties.TryGetValue(property.Name, out var value)) throw new DBusException(DBusErrors.UnknownProperty, $"No {property.Name}.");
        writer.WriteValue(value);
    }

    public override void SetProperty(string path, DBusPropertyInfo property, DBusValue value) => Properties[property.Name] = value;
}
