using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What the session bus offers the app, as found when it connected: the desktop portal's interfaces (their versions;
/// null for one the portal lacks), and whether the freedesktop services the backend may use besides are there, running
/// or startable by the bus.
/// </summary>
/// <remarks>
/// Read once as the run starts, so that what is decided at once (whether <see cref="IPlatform.Secrets"/> is null, what
/// <see cref="IPlatform.OpenUrl"/> answers) needn't wait on the bus; a service installed while the app runs is found by
/// its next run.
/// </remarks>
internal sealed record DesktopServices
{
    /// <summary>Nothing: no bus, or before it is read.</summary>
    public static DesktopServices None { get; } = new();

    public uint? FileChooser { get; init; }

    public uint? OpenUri { get; init; }

    public uint? Trash { get; init; }

    public uint? Notification { get; init; }

    public uint? Inhibit { get; init; }

    public uint? Background { get; init; }

    public uint? Print { get; init; }

    public uint? Camera { get; init; }

    /// <summary>
    /// Whether the portal's Camera says the system has a camera (<c>IsCameraPresent</c>), which a sandboxed app reaches
    /// only through it; false without the interface.
    /// </summary>
    public bool IsCameraPresent { get; init; }

    /// <summary>Whether a notification server (<c>org.freedesktop.Notifications</c>) is there.</summary>
    public bool HasNotificationServer { get; init; }

    /// <summary>Whether a secret service (<c>org.freedesktop.secrets</c>) is there.</summary>
    public bool HasSecretService { get; init; }

    /// <summary>Whether a file manager that shows items (<c>org.freedesktop.FileManager1</c>) is there.</summary>
    public bool HasFileManager { get; init; }

    /// <summary>Whether the screen saver's inhibition (<c>org.freedesktop.ScreenSaver</c>) is there.</summary>
    public bool HasScreenSaver { get; init; }

    /// <summary>Reads what <paramref name="bus"/> offers; what can't be read counts as not there, said once in the log.</summary>
    public static async Task<DesktopServices> ProbeAsync(DBusConnection bus, Action<string, Exception> log, CancellationToken cancellationToken = default)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var running = bus.ListNamesAsync(cancellationToken);
            var startable = FreedesktopNames.ListActivatableNamesAsync(bus, cancellationToken);
            names.UnionWith(await running.ConfigureAwait(true));
            names.UnionWith(await startable.ConfigureAwait(true));
        }
        catch (DBusException e)
        {
            log("The session bus's services can't be listed", e);
            return None;
        }
        if (!names.Contains(PortalRequest.PortalName))
        {
            return new DesktopServices
            {
                HasNotificationServer = names.Contains(FreedesktopNotifications.ServerName),
                HasSecretService = names.Contains(SecretService.ServiceName),
                HasFileManager = names.Contains(FreedesktopNames.FileManager),
                HasScreenSaver = names.Contains(FreedesktopNames.ScreenSaver),
            };
        }
        var fileChooser = Version(PortalInterfaces.FileChooser);
        var openUri = Version(PortalInterfaces.OpenUri);
        var trash = Version(PortalInterfaces.Trash);
        var notification = Version(PortalInterfaces.Notification);
        var inhibit = Version(PortalInterfaces.Inhibit);
        var background = Version(PortalInterfaces.Background);
        var print = Version(PortalInterfaces.Print);
        var camera = Version(PortalInterfaces.Camera);
        return new DesktopServices
        {
            FileChooser = await fileChooser.ConfigureAwait(true),
            OpenUri = await openUri.ConfigureAwait(true),
            Trash = await trash.ConfigureAwait(true),
            Notification = await notification.ConfigureAwait(true),
            Inhibit = await inhibit.ConfigureAwait(true),
            Background = await background.ConfigureAwait(true),
            Print = await print.ConfigureAwait(true),
            Camera = await camera.ConfigureAwait(true),
            IsCameraPresent = await camera.ConfigureAwait(true) is not null && await CameraPresent().ConfigureAwait(true),
            HasNotificationServer = names.Contains(FreedesktopNotifications.ServerName),
            HasSecretService = names.Contains(SecretService.ServiceName),
            HasFileManager = names.Contains(FreedesktopNames.FileManager),
            HasScreenSaver = names.Contains(FreedesktopNames.ScreenSaver),
        };

        async Task<bool> CameraPresent()
        {
            try
            {
                return await CameraPortal.IsCameraPresentAsync(bus, cancellationToken).ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                log("The desktop portal's camera can't be read", e);
                return false;
            }
        }

        async Task<uint?> Version(string @interface)
        {
            try
            {
                return await PortalRequest.ReadVersionAsync(bus, @interface, cancellationToken).ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                log($"The desktop portal's {@interface} can't be read", e);
                return null;
            }
        }
    }
}
