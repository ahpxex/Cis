using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Keeps the computer, or its screens too, from sleeping for want of the user (<see cref="IPlatform.PreventSleep"/>),
/// by what the desktop honors, until disposed.
/// </summary>
/// <remarks>
/// <para>
/// In a sandbox it asks the desktop portal (<c>Inhibit</c>, flags suspend, and idle for the screens), which only a
/// sandbox may reach the desktop through. Outside one it asks the portal too where its backend carries the request to
/// the desktop's own session manager (GNOME's and KDE's do; others accept it and do nothing, without saying so).
/// Elsewhere it asks systemd-logind on the system bus for an <c>idle</c> lock in block mode, which keeps the system
/// from acting on the user's absence (logind's own <c>IdleAction</c>, and desktops that follow its idle state) while
/// the user can still suspend it; for the screens also the screen saver (<c>org.freedesktop.ScreenSaver</c>, where
/// the desktop has one).
/// </para>
/// <para>
/// For the screens it also puts a Wayland idle inhibitor (<c>zwp_idle_inhibitor_v1</c>) on each of the app's windows,
/// those opened later too: the compositor then doesn't go idle while one of them shows, which is what compositors that
/// blank and suspend by their own idle timers (sway's swayidle, and the others built on wlroots) honor.
/// </para>
/// <para>
/// The request is made as the inhibition is made and is under way when it returns: what fails is said in the log, as
/// the contract leaves the app nothing to do about it. Disposing releases each lock as it comes, made or still on its
/// way.
/// </para>
/// </remarks>
internal sealed class SleepInhibition : IDisposable
{
    private const uint InhibitSuspend = 4;
    private const uint InhibitIdle = 8;

    private readonly DesktopHost _host;
    private readonly Func<Task<DBusConnection?>> _systemBus;
    private readonly Action<SleepInhibition>? _released;
    private PortalRequest? _portal;
    private Microsoft.Win32.SafeHandles.SafeFileHandle? _login;
    private uint? _screenSaver;
    private bool _disposed;

    private SleepInhibition(DesktopHost host, Func<Task<DBusConnection?>> systemBus, SleepPrevention what, string reason, Action<SleepInhibition>? released)
    {
        _host = host;
        _systemBus = systemBus;
        What = what;
        Reason = reason;
        _released = released;
    }

    /// <summary>What it keeps awake.</summary>
    public SleepPrevention What { get; }

    /// <summary>Why, as the user is shown.</summary>
    public string Reason { get; }

    /// <summary>The session-level requests, made and under way; for tests to wait on.</summary>
    internal Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts keeping <paramref name="what"/> awake for <paramref name="reason"/>; on the UI thread.
    /// <paramref name="released"/> is told as it is disposed (the platform drops its window inhibitors then).
    /// </summary>
    public static SleepInhibition Start(DesktopHost host, Func<Task<DBusConnection?>> systemBus, SleepPrevention what, string reason, Action<SleepInhibition>? released = null)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var inhibition = new SleepInhibition(host, systemBus, what, reason, released);
        inhibition.Started = host.Dispatcher.Observe(inhibition.StartAsync());
        return inhibition;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        _released?.Invoke(this);
    }

    private async Task StartAsync()
    {
        var services = await _host.ServicesAsync().ConfigureAwait(true);
        if (_disposed) return;
        if (services.Inhibit is not null && _host.Bus is { } bus && (_host.IsSandboxed || LinuxDesktop.IsGnome || LinuxDesktop.IsKde))
        {
            if (await InhibitWithPortalAsync(bus).ConfigureAwait(true)) return;
        }
        if (_host.IsSandboxed) return;
        await InhibitWithLoginAsync().ConfigureAwait(true);
        if (What == SleepPrevention.Display && services.HasScreenSaver && _host.Bus is { } session)
            await InhibitScreenSaverAsync(session).ConfigureAwait(true);
    }

    private async Task<bool> InhibitWithPortalAsync(DBusConnection bus)
    {
        var flags = What == SleepPrevention.Display ? InhibitSuspend | InhibitIdle : InhibitSuspend;
        try
        {
            var request = await PortalRequest.StartAsync(bus, PortalInterfaces.Inhibit, "Inhibit", "sua{sv}", writer =>
            {
                writer.WriteString("");
                writer.WriteUInt32(flags);
            }, [KeyValuePair.Create("reason", DBusValue.String(Reason))]).ConfigureAwait(true);
            if (_disposed) request.Close();
            else _portal = request;
            // The request stays as long as the inhibition does; a response says the desktop refused it.
            _ = request.Response.ContinueWith(answered =>
            {
                if (answered.Result.Code == PortalResponseCode.Ended && !_disposed && _portal == request)
                    _host.Log("The desktop ended keeping the computer awake", new InvalidOperationException($"The portal's Inhibit request ended ({Reason})."));
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return true;
        }
        catch (DBusException e)
        {
            _host.Log("The desktop portal can't keep the computer awake", e);
            return false;
        }
    }

    private async Task InhibitWithLoginAsync()
    {
        try
        {
            if (await _systemBus().ConfigureAwait(true) is not { } system) return;
            var call = DBusMessageWriter.MethodCall(FreedesktopNames.Login, FreedesktopNames.LoginPath, FreedesktopNames.LoginManagerInterface, "Inhibit", "ssss");
            call.WriteString("idle");
            call.WriteString(LinuxPlatform.Identity.Name);
            call.WriteString(Reason);
            call.WriteString("block");
            var handle = await system.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("h");
                return reply.GetReader().ReadUnixFd();
            }).ConfigureAwait(true);
            if (_disposed) handle.Dispose();
            else _login = handle;
        }
        catch (DBusException e)
        {
            _host.Log("systemd-logind can't keep the computer awake", e);
        }
    }

    private async Task InhibitScreenSaverAsync(DBusConnection bus)
    {
        try
        {
            var call = DBusMessageWriter.MethodCall(FreedesktopNames.ScreenSaver, FreedesktopNames.ScreenSaverPath, FreedesktopNames.ScreenSaver, "Inhibit", "ss");
            call.WriteString(LinuxPlatform.Identity.Name);
            call.WriteString(Reason);
            var cookie = await bus.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("u");
                return reply.GetReader().ReadUInt32();
            }).ConfigureAwait(true);
            if (_disposed) UnInhibit(bus, cookie);
            else _screenSaver = cookie;
        }
        catch (DBusException e)
        {
            _host.Log("The screen saver can't be kept off", e);
        }
    }

    private void Release()
    {
        _portal?.Close();
        _portal?.Dispose();
        _portal = null;
        _login?.Dispose();
        _login = null;
        if (_screenSaver is { } cookie && _host.Bus is { } bus) UnInhibit(bus, cookie);
        _screenSaver = null;
    }

    private static void UnInhibit(DBusConnection bus, uint cookie)
    {
        var call = DBusMessageWriter.MethodCall(FreedesktopNames.ScreenSaver, FreedesktopNames.ScreenSaverPath, FreedesktopNames.ScreenSaver, "UnInhibit", "u");
        call.WriteUInt32(cookie);
        _ = bus.TrySend(call);
    }
}
