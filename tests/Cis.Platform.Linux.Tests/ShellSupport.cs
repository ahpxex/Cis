using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Cis.Threading;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A UI thread of the tests' own: a thread running a <see cref="Dispatcher"/>'s posted work, with its synchronization
/// context, as the platform's event loop does, so that awaits on it come back to it. Exceptions the work throws are
/// kept (<see cref="Failures"/>, <see cref="ThrowIfFailed"/>) rather than ending the thread.
/// </summary>
internal sealed class UiThread : IDisposable
{
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Lock _gate = new();
    private volatile bool _stopping;
    private bool _disposed;

    public UiThread()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            var dispatcher = new Dispatcher(Wake);
            dispatcher.UnhandledException += (_, e) =>
            {
                Failures.Add(e.Exception);
                e.Handled = true;
            };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.SetResult(dispatcher);
            while (!_stopping)
            {
                dispatcher.RunPending();
                _wake.WaitOne(20);
            }
            dispatcher.RunPending();
        })
        { IsBackground = true, Name = "Test UI thread" };
        _thread.Start();
        Dispatcher = ready.Task.GetAwaiter().GetResult();
        Context = new DispatcherSynchronizationContext(Dispatcher);
    }

    public Dispatcher Dispatcher { get; }

    /// <summary>The thread's synchronization context, for a connection to deliver on it.</summary>
    public SynchronizationContext Context { get; }

    /// <summary>What the posted work threw, as the application's bugs do.</summary>
    public Recorder<Exception> Failures { get; } = new();

    /// <summary>Runs <paramref name="action"/> on the thread, waiting for it within the tests' timeout.</summary>
    public Task Run(Action action) => Dispatcher.InvokeAsync(action).Within();

    public Task<T> Run<T>(Func<T> func) => Dispatcher.InvokeAsync(func).Within();

    /// <summary>Runs <paramref name="start"/> on the thread and waits for the task it starts, whose continuations run there.</summary>
    public Task Run(Func<Task> start) => Dispatcher.InvokeAsync(start).Unwrap().Within();

    public Task<T> Run<T>(Func<Task<T>> start) => Dispatcher.InvokeAsync(start).Unwrap().Within();

    /// <summary>Fails the test with what the posted work threw.</summary>
    public void ThrowIfFailed()
    {
        if (Failures.Items is { Count: > 0 } thrown) throw new AggregateException("The UI thread's work threw.", thrown);
    }

    /// <summary>
    /// Stops the thread. Work posted later (a continuation of something the test left under way) never runs, as on
    /// an event loop that ended.
    /// </summary>
    public void Dispose()
    {
        _stopping = true;
        Wake();
        _thread.Join();
        lock (_gate)
        {
            _disposed = true;
            _wake.Dispose();
        }
    }

    private void Wake()
    {
        lock (_gate)
        {
            if (!_disposed) _wake.Set();
        }
    }
}

/// <summary>An application that records what the platform tells it.</summary>
internal sealed class RecordingApp : IApplication
{
    public List<string> Told { get; } = [];

    public List<SystemEvent> SystemEvents { get; } = [];

    public List<IReadOnlyList<PickedFile>> OpenedFiles { get; } = [];

    public List<IReadOnlyList<Uri>> OpenedUrls { get; } = [];

    public List<SecondInstance> SecondInstances { get; } = [];

    public IPlatform? Platform { get; private set; }

    public void OnLaunched(IPlatform platform)
    {
        Platform = platform;
        Told.Add("launched");
    }

    public void OnSuspended() => Told.Add("suspended");

    public void OnResumed() => Told.Add("resumed");

    public void OnLowMemory() => Told.Add("low memory");

    public void OnExiting() => Told.Add("exiting");

    public void OnUnhandledException(Exception exception) => Told.Add("failed: " + exception.Message);

    public void OnNotificationResponse(NotificationResponse response) => Told.Add("notification");

    public void OnNotificationDismissed(string notificationId) => Told.Add("dismissed");

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => OpenedFiles.Add(files);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => OpenedUrls.Add(urls);

    public void OnSecondInstance(SecondInstance instance) => SecondInstances.Add(instance);

    public void OnSystemEvent(SystemEvent e) => SystemEvents.Add(e);
}

/// <summary>
/// A platform running only what it does over D-Bus (<see cref="LinuxPlatform.ForShell"/>) on a private session bus
/// (and a private system bus), on a UI thread of the test's own.
/// </summary>
internal sealed class ShellSession : IAsyncDisposable
{
    private bool _stopped;

    private ShellSession(PrivateBus bus, PrivateBus? systemBus)
    {
        Bus = bus;
        SystemBus = systemBus;
        Ui = new UiThread();
        Platform = LinuxPlatform.ForShell(App, Ui.Dispatcher, bus.Address, systemBus?.Address);
    }

    public PrivateBus Bus { get; }

    public PrivateBus? SystemBus { get; }

    public UiThread Ui { get; }

    public RecordingApp App { get; } = new();

    public LinuxPlatform Platform { get; }

    /// <summary>Starts the platform's shell on <paramref name="bus"/>, before the launch; a test that wants it launched calls <see cref="LaunchAsync"/>.</summary>
    public static async Task<ShellSession> StartAsync(PrivateBus bus, PrivateBus? systemBus = null)
    {
        var session = new ShellSession(bus, systemBus);
        await session.Ui.Run(session.Platform.StartShellOnlyAsync);
        return session;
    }

    public Task LaunchAsync() => Ui.Run(Platform.LaunchShellOnly);

    public Task StopAsync()
    {
        if (_stopped) return Task.CompletedTask;
        _stopped = true;
        return Ui.Run(Platform.StopShellOnly);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        Ui.Dispose();
        Ui.ThrowIfFailed();
    }
}

/// <summary>Waiting for what another connection does, and reading what is served on the bus.</summary>
internal static class BusChecks
{
    /// <summary>Waits until <paramref name="condition"/> holds, checking every few milliseconds, failing after the tests' timeout.</summary>
    public static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Waits.Timeout.TotalSeconds:0} seconds for {what}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>As <see cref="Until(Func{bool}, string)"/>, for a condition read elsewhere (on a UI thread).</summary>
    public static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Waits.Timeout.TotalSeconds:0} seconds for {what}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Reads the property <paramref name="name"/> of <paramref name="interface"/> at <paramref name="path"/> of <paramref name="service"/>.</summary>
    public static Task<DBusValue> GetPropertyAsync(this DBusConnection connection, string service, string path, string @interface, string name)
    {
        var call = DBusMessageWriter.MethodCall(service, path, "org.freedesktop.DBus.Properties", "Get", "ss");
        call.WriteString(@interface);
        call.WriteString(name);
        return connection.CallAsync(call, static reply =>
        {
            var reader = reply.GetReader();
            return reader.ReadVariant();
        }).Within();
    }

    /// <summary>A template icon: a filled square in the middle of an otherwise clear bitmap, the size given.</summary>
    public static Bitmap SquareTemplate(int size)
    {
        var pixels = new byte[size * size * 4];
        for (var y = size / 4; y < size - (size / 4); y++)
        {
            for (var x = size / 4; x < size - (size / 4); x++)
            {
                var i = ((y * size) + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
                pixels[i + 3] = 255;
            }
        }
        return new Bitmap(size, size, pixels);
    }
}
