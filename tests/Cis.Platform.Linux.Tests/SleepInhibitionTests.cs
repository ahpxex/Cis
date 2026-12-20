using System.IO.Pipes;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>Keeping the computer awake (<see cref="SleepInhibition"/>) through a portal, logind and a screen saver of the tests' own.</summary>
public class SleepInhibitionTests
{
    private static FakePortalInterface InhibitPortal() => new(PortalInterfaces.Inhibit, 3, new FakePortalMethod("Inhibit", "sua{sv}"));

    private static async Task WaitUntilAsync(Func<bool> condition, DBusConnection from, DBusConnection to)
    {
        var deadline = DateTime.UtcNow + Waits.Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The condition didn't come true.");
            await Waits.RoundTripAsync(from, to);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(SleepPrevention.System, 4u)]
    [InlineData(SleepPrevention.Display, 12u)]
    public async Task In_a_sandbox_the_portal_keeps_it_awake_until_disposed(SleepPrevention what, uint flags)
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, InhibitPortal());
        var host = await desktop.HostAsync(sandboxed: true);
        var systemBusAsked = 0;
        var inhibition = await desktop.Ui.Run(() => SleepInhibition.Start(host, () =>
        {
            systemBusAsked++;
            return Task.FromResult<DBusConnection?>(null);
        }, what, "Playing a film"));
        await inhibition.Started.Within();
        var call = await portal.NextCallAsync();
        Assert.Equal("Inhibit", call.Method);
        Assert.Equal("", call.Arguments[0].AsString());
        Assert.Equal(flags, call.Arguments[1].AsUInt32());
        Assert.Equal("Playing a film", call.Options["reason"].AsString());
        Assert.False(portal.WasClosed(call));

        await desktop.Ui.Run(() => inhibition.Dispose());
        await WaitUntilAsync(() => portal.WasClosed(call), desktop.App, portal.Connection);
        // A sandbox reaches nothing else.
        Assert.Equal(0, systemBusAsked);
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task One_disposed_before_the_portal_answered_closes_the_request_as_it_comes()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, InhibitPortal());
        var host = await desktop.HostAsync(sandboxed: true);
        var inhibition = await desktop.Ui.Run(() =>
        {
            var started = SleepInhibition.Start(host, () => Task.FromResult<DBusConnection?>(null), SleepPrevention.System, "Exporting");
            started.Dispose();
            return started;
        });
        await inhibition.Started.Within();
        var call = await portal.NextCallAsync();
        await WaitUntilAsync(() => portal.WasClosed(call), desktop.App, portal.Connection);
    }

    [Fact]
    public async Task Outside_one_logind_holds_an_idle_lock_and_the_screen_saver_is_kept_off_until_disposed()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var system = new PrivateBus();
        system.Require();
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In);
        using var login = await FakeService.StartAsync(system, FreedesktopNames.Login, FreedesktopNames.LoginPath,
            new DBusInterfaceInfo(FreedesktopNames.LoginManagerInterface,
                [new DBusMethodInfo("Inhibit", [new("what", "s"), new("who", "s"), new("why", "s"), new("mode", "s")], [new("pipe_fd", "h")])]),
            call =>
            {
                var reply = call.CreateReply("h");
                reply.WriteUnixFd(pipe.ClientSafePipeHandle);
                call.Reply(reply);
                // The app holds the lock's only other end now.
                pipe.DisposeLocalCopyOfClientHandle();
            });
        using var screenSaver = await FakeService.StartAsync(desktop.Bus, FreedesktopNames.ScreenSaver, FreedesktopNames.ScreenSaverPath,
            new DBusInterfaceInfo(FreedesktopNames.ScreenSaver,
            [
                new DBusMethodInfo("Inhibit", [new("application_name", "s"), new("reason_for_inhibit", "s")], [new("cookie", "u")]),
                new DBusMethodInfo("UnInhibit", [new("cookie", "u")]),
            ]),
            call =>
            {
                if (call.Member == "Inhibit")
                {
                    var reply = call.CreateReply("u");
                    reply.WriteUInt32(42);
                    call.Reply(reply);
                }
                else
                {
                    call.ReplyEmpty();
                }
            });
        using var systemConnection = await system.ConnectAsync().Within();
        var host = await desktop.HostAsync();
        Assert.True((await host.ServicesAsync()).HasScreenSaver);

        var inhibition = await desktop.Ui.Run(() => SleepInhibition.Start(host, () => Task.FromResult<DBusConnection?>(systemConnection), SleepPrevention.Display, "Presenting"));
        await inhibition.Started.Within();
        var (member, arguments) = login.NextCall();
        Assert.Equal("Inhibit", member);
        Assert.Equal(new[] { "idle", LinuxPlatform.Identity.Name, "Presenting", "block" }, arguments.Select(a => a.AsString()));
        (member, arguments) = screenSaver.NextCall();
        Assert.Equal("Inhibit", member);
        Assert.Equal(new[] { LinuxPlatform.Identity.Name, "Presenting" }, arguments.Select(a => a.AsString()));

        // Held: nothing comes through the lock's pipe until it closes.
        var read = Task.Run(() => pipe.Read(new byte[1], 0, 1), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(read.IsCompleted);

        await desktop.Ui.Run(() => inhibition.Dispose());
        Assert.Equal(0, await read.Within());
        (member, arguments) = screenSaver.NextCall();
        Assert.Equal("UnInhibit", member);
        Assert.Equal(42u, arguments[0].AsUInt32());
        Assert.Empty(desktop.Logged);
    }

    [Fact]
    public async Task What_refuses_is_logged_and_the_rest_still_asked()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var system = new PrivateBus();
        system.Require();
        using var systemConnection = await system.ConnectAsync().Within();
        using var screenSaver = await FakeService.StartAsync(desktop.Bus, FreedesktopNames.ScreenSaver, FreedesktopNames.ScreenSaverPath,
            new DBusInterfaceInfo(FreedesktopNames.ScreenSaver, [new DBusMethodInfo("Inhibit", [new("a", "s"), new("b", "s")], [new("cookie", "u")])]),
            call => call.ReplyError("org.freedesktop.DBus.Error.AccessDenied", "No."));
        var host = await desktop.HostAsync();
        var inhibition = await desktop.Ui.Run(() => SleepInhibition.Start(host, () => Task.FromResult<DBusConnection?>(systemConnection), SleepPrevention.Display, "Presenting"));
        await inhibition.Started.Within();
        // No logind on that bus, and the screen saver said no: both said in the log, nothing thrown.
        Assert.Equal(2, desktop.Logged.Count);
        Assert.Contains(desktop.Logged, l => l.What.Contains("logind", StringComparison.Ordinal));
        Assert.Contains(desktop.Logged, l => l.What.Contains("screen saver", StringComparison.Ordinal));
        await desktop.Ui.Run(() => inhibition.Dispose());
    }
}
