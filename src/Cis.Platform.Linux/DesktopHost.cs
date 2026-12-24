using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// What the Linux backend's desktop services (notifications, secrets, the file dialogs, opening and trashing files...)
/// need of the platform: the platform gives its own, a test one of its own over a private bus.
/// </summary>
internal sealed class DesktopHost
{
    /// <summary>The UI thread's dispatcher, on which the services run and their tasks complete.</summary>
    public required Dispatcher Dispatcher { get; init; }

    /// <summary>The session bus, its messages delivered on the UI thread; null without one (or before it is connected).</summary>
    public required Func<DBusConnection?> SessionBus { get; init; }

    /// <summary>What the session bus offers, once read (<see cref="DesktopServices.None"/> without a bus).</summary>
    public required Func<Task<DesktopServices>> Services { get; init; }

    /// <summary>Whether the app runs in a sandbox (<see cref="LinuxSandbox.IsSandboxed"/>).</summary>
    public bool IsSandboxed { get; init; }

    /// <summary>Says what failed, once, where the platform logs.</summary>
    public required Action<string, Exception> Logger { get; init; }

    /// <summary>Tells the application a response to one of its notifications, with the activation token that came with it.</summary>
    public Action<NotificationResponse, string?> NotificationResponded { get; init; } = static (_, _) => { };

    /// <summary>Tells the application the user dismissed one of its notifications.</summary>
    public Action<string> NotificationDismissed { get; init; } = static _ => { };

    /// <summary>An activation token for what the app opens (<see cref="ActivationToken"/>); null where there is none.</summary>
    public Func<Task<string?>> ActivationToken { get; init; } = static () => Task.FromResult<string?>(null);

    /// <summary>
    /// The app's active window as the portal names a parent window (<c>wayland:HANDLE</c>, <see cref="WindowExport"/>),
    /// for what the portal shows on its behalf (an app chooser); empty for none.
    /// </summary>
    public Func<Task<string>> ActiveParentWindow { get; init; } = static () => Task.FromResult("");

    public DBusConnection? Bus => SessionBus();

    public Task<DesktopServices> ServicesAsync() => Services();

    public void Log(string what, Exception exception) => Logger(what, exception);

    public void RespondToNotification(NotificationResponse response, string? activationToken) => NotificationResponded(response, activationToken);

    public void DismissNotification(string id) => NotificationDismissed(id);
}
