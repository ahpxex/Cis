using System.Collections.Concurrent;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The desktop as the services see it, of the test's own: a private session bus (and, if asked, a system bus), the
/// app's connection to it delivered on a UI thread of its own, and a <see cref="DesktopHost"/> made of them, with
/// what was logged kept.
/// </summary>
internal sealed class DesktopFixture : IDisposable
{
    private DesktopFixture(PrivateBus bus, UiThread ui, DBusConnection app)
    {
        Bus = bus;
        Ui = ui;
        App = app;
    }

    public PrivateBus Bus { get; }

    public UiThread Ui { get; }

    /// <summary>The app's session bus connection, delivering on <see cref="Ui"/>.</summary>
    public DBusConnection App { get; }

    /// <summary>What the services logged: what, and the exception.</summary>
    public ConcurrentQueue<(string What, Exception Exception)> Logged { get; } = new();

    /// <summary>The responses to notifications told, with their tokens.</summary>
    public ConcurrentQueue<(NotificationResponse Response, string? Token)> Responses { get; } = new();

    /// <summary>The notifications told as dismissed.</summary>
    public ConcurrentQueue<string> Dismissed { get; } = new();

    /// <summary>The activation token the host hands out; null for none.</summary>
    public string? Token { get; set; }

    public static async Task<DesktopFixture> StartAsync()
    {
        var bus = new PrivateBus();
        bus.Require();
        var ui = new UiThread();
        var app = await bus.ConnectAsync(ui.Context).Within();
        return new DesktopFixture(bus, ui, app);
    }

    /// <summary>
    /// A host on the app's connection, with what the bus offers read now (or as given); a sandboxed app's
    /// (<paramref name="sandboxAppId"/>) camera permission is read too.
    /// </summary>
    public async Task<DesktopHost> HostAsync(bool sandboxed = false, DesktopServices? services = null, string? sandboxAppId = null)
    {
        var known = services ?? await Ui.Run(() => DesktopServices.ProbeAsync(App, (what, e) => Logged.Enqueue((what, e)), sandboxAppId));
        return new DesktopHost
        {
            Dispatcher = Ui.Dispatcher,
            SessionBus = () => App,
            Services = () => Task.FromResult(known),
            IsSandboxed = sandboxed,
            Logger = (what, e) => Logged.Enqueue((what, e)),
            NotificationResponded = (response, token) => Responses.Enqueue((response, token)),
            NotificationDismissed = Dismissed.Enqueue,
            ActivationToken = () => Task.FromResult(Token),
            ActiveParentWindow = () => Task.FromResult("wayland:test-window"),
        };
    }

    public void Dispose()
    {
        App.Dispose();
        Ui.Dispose();
        Bus.Dispose();
        Ui.ThrowIfFailed();
    }
}

/// <summary>A service of the test's own on the private bus: an object at a path with one interface, owning a name.</summary>
internal sealed class FakeService : IDisposable
{
    private readonly IDisposable _registration;

    private FakeService(DBusConnection connection, IDisposable registration, TestInterface implementation)
    {
        Connection = connection;
        _registration = registration;
        Implementation = implementation;
    }

    public DBusConnection Connection { get; }

    public TestInterface Implementation { get; }

    /// <summary>The calls made of it: their member and arguments, in order.</summary>
    public BlockingCollection<(string Member, IReadOnlyList<DBusValue> Arguments)> Calls { get; } = [];

    /// <summary>
    /// Starts a service owning <paramref name="name"/> with <paramref name="info"/> at <paramref name="path"/>:
    /// <paramref name="answer"/> replies to each call (after it is recorded), or an empty reply without it. What else it
    /// has on the bus <paramref name="register"/> registers, before it owns the name: who follows the name calls it
    /// as soon as it is owned.
    /// </summary>
    public static async Task<FakeService> StartAsync(PrivateBus bus, string name, string path, DBusInterfaceInfo info, Action<DBusMethodCall>? answer = null, Action<DBusConnection>? register = null)
    {
        var connection = await bus.ConnectAsync().Within();
        FakeService? service = null;
        var implementation = new TestInterface(info, call =>
        {
            var method = info.Methods.FirstOrDefault(m => m.Name == call.Member);
            if (method is null) return false;
            var reader = call.GetReader();
            var arguments = new List<DBusValue>();
            foreach (var argument in method.InArgs)
                arguments.Add(argument.Signature == "h" ? DBusValue.UnixFd(reader.ReadUnixFd()) : reader.ReadValue(argument.Signature));
            service!.Calls.Add((call.Member, arguments));
            if (answer is not null) answer(call);
            else call.ReplyEmpty();
            return true;
        });
        var registration = connection.RegisterObject(path, DBusObject.Of(implementation));
        register?.Invoke(connection);
        service = new FakeService(connection, registration, implementation);
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await connection.RequestNameAsync(name).Within());
        return service;
    }

    /// <summary>The next call made of it.</summary>
    public (string Member, IReadOnlyList<DBusValue> Arguments) NextCall() =>
        Calls.TryTake(out var call, Waits.Timeout) ? call : throw new TimeoutException("No call came.");

    /// <summary>Sends a signal of the service's interface from its path to everyone.</summary>
    public void Signal(string path, string @interface, string member, string signature, Action<DBusMessageWriter> write)
    {
        var signal = DBusMessageWriter.Signal(path, @interface, member, signature);
        write(signal);
        Connection.Send(signal);
    }

    public void Dispose()
    {
        _registration.Dispose();
        Connection.Dispose();
        Calls.Dispose();
    }
}
