using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The session and power from logind and UPower on the system bus (<see cref="LinuxPlatform"/>'s), against doubles of
/// both on a private bus standing for the system bus.
/// </summary>
public sealed class SessionPowerTests : IDisposable
{
    private const string SessionPath = "/org/freedesktop/login1/session/_31";

    private readonly PrivateBus _sessionBus = new();
    private readonly PrivateBus _systemBus = new();

    public void Dispose()
    {
        _sessionBus.Dispose();
        _systemBus.Dispose();
    }

    [Fact]
    public async Task Without_logind_or_upower_the_session_is_unlocked_and_the_power_unknown()
    {
        _systemBus.Require();
        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        Assert.False(await session.Ui.Run(() => session.Platform.IsSessionLocked));
        Assert.Equal(default, await session.Ui.Run(() => session.Platform.Power));
        Assert.Null(session.Platform.LoginSession);
    }

    [Fact]
    public async Task The_session_locks_and_unlocks_with_logind_and_counts_as_locked_while_inactive()
    {
        _systemBus.Require();
        await using var login = await Login.StartAsync(_systemBus, locked: true);
        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        Assert.Equal(SessionPath, session.Platform.LoginSession);
        // Read before the launch: what the app starts with, told nothing.
        Assert.True(await session.Ui.Run(() => session.Platform.IsSessionLocked));
        await session.LaunchAsync();
        Assert.Empty(session.App.SystemEvents);

        login.Set(("LockedHint", DBusValue.Boolean(false)));
        await BusChecks.Until(() => Events(session).Contains(SystemEvent.SessionUnlocked), "the unlock to be told");
        Assert.False(await session.Ui.Run(() => session.Platform.IsSessionLocked));

        // Switched away from: locked as far as the app goes; and back.
        login.Set(("Active", DBusValue.Boolean(false)));
        await BusChecks.Until(() => Events(session).Count(e => e == SystemEvent.SessionLocked) == 1, "the switch away to be told");
        login.Set(("LockedHint", DBusValue.Boolean(true)));
        login.Set(("Active", DBusValue.Boolean(true)));
        login.Set(("LockedHint", DBusValue.Boolean(false)));
        await BusChecks.Until(() => Events(session).Count(e => e == SystemEvent.SessionUnlocked) == 2, "the return to be told");
        // Staying locked through the switch back said nothing more.
        Assert.Equal([SystemEvent.SessionUnlocked, SystemEvent.SessionLocked, SystemEvent.SessionUnlocked], Events(session));
    }

    [Fact]
    public async Task Sleep_is_told_with_time_held_for_the_app_and_waking_takes_the_hold_again()
    {
        _systemBus.Require();
        await using var login = await Login.StartAsync(_systemBus, locked: false);
        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        await session.LaunchAsync();
        var first = await login.Inhibitors.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();
        Assert.Equal(("sleep:shutdown", "delay"), (first.What, first.Mode));
        Assert.True(session.Platform.HoldsSleepDelay);

        login.PrepareForSleep(true);
        await BusChecks.Until(() => Events(session).Contains(SystemEvent.WillSleep), "the sleep to be told");
        // Let go once told: logind sees the lock's descriptor close.
        await first.Released.Within();
        Assert.False(await session.Ui.Run(() => session.Platform.HoldsSleepDelay));

        login.PrepareForSleep(false);
        await BusChecks.Until(() => Events(session).Contains(SystemEvent.Woke), "the wake to be told");
        var second = await login.Inhibitors.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();
        await BusChecks.Until(() => session.Platform.HoldsSleepDelay, "the hold to be taken again");

        await session.StopAsync();
        await second.Released.Within();
    }

    [Fact]
    public async Task Shutting_down_is_told_with_time_held_for_the_app_and_calling_it_off_takes_the_hold_again()
    {
        _systemBus.Require();
        await using var login = await Login.StartAsync(_systemBus, locked: false);
        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        await session.LaunchAsync();
        var first = await login.Inhibitors.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();

        login.PrepareForShutdown(true);
        await first.Released.Within();
        Assert.Equal([SystemEvent.SessionEnding], Events(session));

        login.PrepareForShutdown(false);
        _ = await login.Inhibitors.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().Within();
        await BusChecks.Until(() => session.Platform.HoldsSleepDelay, "the hold to be taken again");
        // A later shutdown is told anew.
        login.PrepareForShutdown(true);
        await BusChecks.Until(() => Events(session).Count == 2, "the second shutdown to be told");
        Assert.Equal([SystemEvent.SessionEnding, SystemEvent.SessionEnding], Events(session));
    }

    [Fact]
    public async Task The_power_follows_upower_and_its_display_device()
    {
        _systemBus.Require();
        await using var upower = await UPower.StartAsync(_systemBus, onBattery: false, percentage: 80, state: 1);
        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        Assert.Equal(new PowerState(PowerSource.External, 0.8, true), await session.Ui.Run(() => session.Platform.Power));
        await session.LaunchAsync();

        upower.SetDaemon(("OnBattery", DBusValue.Boolean(true)));
        upower.SetDevice(("State", DBusValue.UInt32(2)), ("Percentage", DBusValue.Double(79)));
        await BusChecks.Until(() => session.Ui.Run(() => session.Platform.Power).Result == new PowerState(PowerSource.Battery, 0.79, false), "the battery to be followed");
        Assert.Contains(SystemEvent.PowerChanged, Events(session));
    }

    [Fact]
    public void Power_from_upowers_properties()
    {
        static Dictionary<string, DBusValue> Map(params (string Name, DBusValue Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value);
        var battery = Map(("Type", DBusValue.UInt32(2)), ("IsPresent", DBusValue.Boolean(true)), ("Percentage", DBusValue.Double(50)), ("State", DBusValue.UInt32(1)));
        Assert.Equal(new PowerState(PowerSource.External, 0.5, true), LinuxPlatform.PowerOf(Map(("OnBattery", DBusValue.Boolean(false))), battery));
        Assert.Equal(new PowerState(PowerSource.Battery, 0.5, false), LinuxPlatform.PowerOf(Map(("OnBattery", DBusValue.Boolean(true))), battery));
        // A desktop: no battery there.
        var none = Map(("Type", DBusValue.UInt32(0)), ("IsPresent", DBusValue.Boolean(false)), ("Percentage", DBusValue.Double(0)), ("State", DBusValue.UInt32(0)));
        Assert.Equal(new PowerState(PowerSource.External, null, false), LinuxPlatform.PowerOf(Map(("OnBattery", DBusValue.Boolean(false))), none));
        // On a UPS after the mains failed.
        var ups = Map(("Type", DBusValue.UInt32(3)), ("IsPresent", DBusValue.Boolean(true)), ("Percentage", DBusValue.Double(90)), ("State", DBusValue.UInt32(2)));
        Assert.Equal(new PowerState(PowerSource.Ups, null, false), LinuxPlatform.PowerOf(Map(("OnBattery", DBusValue.Boolean(true))), ups));
        Assert.Equal(default, LinuxPlatform.PowerOf(Map(), Map()));
    }

    private static List<SystemEvent> Events(ShellSession session) => session.Ui.Run(() => session.App.SystemEvents.ToList()).Result;

    /// <summary>A logind of the test's own: a manager that finds the session and hands out inhibitor locks, and the session's properties.</summary>
    private sealed class Login : IAsyncDisposable
    {
        private readonly List<IDisposable> _objects = [];
        private readonly TestInterface _session;

        private Login(DBusConnection connection, TestInterface session)
        {
            Connection = connection;
            _session = session;
        }

        public DBusConnection Connection { get; }

        public System.Threading.Channels.Channel<Inhibitor> Inhibitors { get; } = System.Threading.Channels.Channel.CreateUnbounded<Inhibitor>();

        public static async Task<Login> StartAsync(PrivateBus bus, bool locked)
        {
            var connection = await bus.ConnectAsync().Within();
            var session = new TestInterface(new DBusInterfaceInfo("org.freedesktop.login1.Session",
                properties: [new("LockedHint", "b"), new("Active", "b"), new("Id", "s")]));
            session.Properties["LockedHint"] = DBusValue.Boolean(locked);
            session.Properties["Active"] = DBusValue.Boolean(true);
            session.Properties["Id"] = DBusValue.String("31");
            var login = new Login(connection, session);
            var manager = new TestInterface(new DBusInterfaceInfo("org.freedesktop.login1.Manager",
                methods:
                [
                    new("GetSessionByPID", [new("pid", "u")], [new("session", "o")]),
                    new("Inhibit", [new("what", "s"), new("who", "s"), new("why", "s"), new("mode", "s")], [new("fd", "h")]),
                ],
                signals: [new("PrepareForSleep", [new("start", "b")]), new("PrepareForShutdown", [new("start", "b")])]), login.HandleManager);
            login._objects.Add(connection.RegisterObject("/org/freedesktop/login1", DBusObject.Of(manager)));
            login._objects.Add(connection.RegisterObject(SessionPath, DBusObject.Of(session)));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await connection.RequestNameAsync("org.freedesktop.login1").Within());
            return login;
        }

        private bool HandleManager(DBusMethodCall call)
        {
            switch (call.Member)
            {
                case "GetSessionByPID":
                    {
                        var reply = call.CreateReply("o");
                        reply.WriteObjectPath(SessionPath);
                        call.Reply(reply);
                        return true;
                    }
                case "Inhibit":
                    {
                        var reader = call.GetReader();
                        var what = reader.ReadString();
                        _ = reader.ReadString();
                        _ = reader.ReadString();
                        var mode = reader.ReadString();
                        var (read, write) = Pipe();
                        using (write)
                        {
                            var reply = call.CreateReply("h");
                            reply.WriteUnixFd(write);
                            call.Reply(reply);
                        }
                        Inhibitors.Writer.TryWrite(new Inhibitor(what, mode, WaitForEndAsync(read)));
                        return true;
                    }
                default:
                    return false;
            }
        }

        /// <summary>Completes when every copy of the lock's write end has closed.</summary>
        private static Task WaitForEndAsync(SafeFileHandle read) => Task.Run(() =>
        {
            using (read)
            using (var stream = new FileStream(read, FileAccess.Read, 1))
            {
                var buffer = new byte[1];
                while (stream.Read(buffer) > 0)
                {
                }
            }
        });

        public void Set(params (string Name, DBusValue Value)[] changes)
        {
            foreach (var (name, value) in changes) _session.Properties[name] = value;
            Connection.EmitPropertiesChanged(SessionPath, "org.freedesktop.login1.Session", [.. changes.Select(c => new KeyValuePair<string, DBusValue>(c.Name, c.Value))]);
        }

        public void PrepareForSleep(bool start) => Prepare("PrepareForSleep", start);

        public void PrepareForShutdown(bool start) => Prepare("PrepareForShutdown", start);

        private void Prepare(string member, bool start)
        {
            var signal = DBusMessageWriter.Signal("/org/freedesktop/login1", "org.freedesktop.login1.Manager", member, "b");
            signal.WriteBoolean(start);
            Connection.Send(signal);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var registered in _objects) registered.Dispose();
            Connection.Dispose();
            await Task.CompletedTask;
        }

        private static (SafeFileHandle Read, SafeFileHandle Write) Pipe()
        {
            Span<int> fds = stackalloc int[2];
            unsafe
            {
                fixed (int* pointer = fds)
                    if (Libc.pipe2(pointer, Libc.O_CLOEXEC) != 0) throw new InvalidOperationException("pipe2 failed: " + Libc.Describe(Libc.Errno));
            }
            return (new SafeFileHandle(fds[0], ownsHandle: true), new SafeFileHandle(fds[1], ownsHandle: true));
        }
    }

    /// <summary>An inhibitor lock handed out: what and how it inhibits, and when it was let go.</summary>
    private sealed record Inhibitor(string What, string Mode, Task Released);

    /// <summary>A UPower of the test's own: the daemon's OnBattery and a display device that is a battery.</summary>
    private sealed class UPower : IAsyncDisposable
    {
        private readonly List<IDisposable> _objects = [];
        private readonly TestInterface _daemon;
        private readonly TestInterface _device;

        private UPower(DBusConnection connection, TestInterface daemon, TestInterface device)
        {
            Connection = connection;
            _daemon = daemon;
            _device = device;
        }

        public DBusConnection Connection { get; }

        public static async Task<UPower> StartAsync(PrivateBus bus, bool onBattery, double percentage, uint state)
        {
            var connection = await bus.ConnectAsync().Within();
            var daemon = new TestInterface(new DBusInterfaceInfo("org.freedesktop.UPower", properties: [new("OnBattery", "b")]));
            daemon.Properties["OnBattery"] = DBusValue.Boolean(onBattery);
            var device = new TestInterface(new DBusInterfaceInfo("org.freedesktop.UPower.Device",
                properties: [new("Type", "u"), new("IsPresent", "b"), new("Percentage", "d"), new("State", "u")]));
            device.Properties["Type"] = DBusValue.UInt32(2);
            device.Properties["IsPresent"] = DBusValue.Boolean(true);
            device.Properties["Percentage"] = DBusValue.Double(percentage);
            device.Properties["State"] = DBusValue.UInt32(state);
            var upower = new UPower(connection, daemon, device);
            upower._objects.Add(connection.RegisterObject("/org/freedesktop/UPower", DBusObject.Of(daemon)));
            upower._objects.Add(connection.RegisterObject("/org/freedesktop/UPower/devices/DisplayDevice", DBusObject.Of(device)));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await connection.RequestNameAsync("org.freedesktop.UPower").Within());
            return upower;
        }

        public void SetDaemon(params (string Name, DBusValue Value)[] changes) => Set(_daemon, "/org/freedesktop/UPower", "org.freedesktop.UPower", changes);

        public void SetDevice(params (string Name, DBusValue Value)[] changes) =>
            Set(_device, "/org/freedesktop/UPower/devices/DisplayDevice", "org.freedesktop.UPower.Device", changes);

        private void Set(TestInterface target, string path, string @interface, (string Name, DBusValue Value)[] changes)
        {
            foreach (var (name, value) in changes) target.Properties[name] = value;
            Connection.EmitPropertiesChanged(path, @interface, [.. changes.Select(c => new KeyValuePair<string, DBusValue>(c.Name, c.Value))]);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var registered in _objects) registered.Dispose();
            Connection.Dispose();
            await Task.CompletedTask;
        }
    }
}
