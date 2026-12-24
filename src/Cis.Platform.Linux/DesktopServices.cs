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

    public uint? Location { get; init; }

    public uint? ScreenCast { get; init; }

    /// <summary>
    /// What the portal's permission store says the user answered for the sandboxed app's camera: granted, denied, or
    /// not determined where the user wasn't asked; null outside a sandbox, without the portal's Camera, or where the
    /// store can't be read (a Flatpak reaches it only where its manifest lets it, see <see cref="PermissionStore"/>).
    /// </summary>
    public PermissionStatus? CameraPermission { get; init; }

    /// <summary>What it says the user answered for the sandboxed app's knowing the location, as <see cref="CameraPermission"/> says the camera's.</summary>
    public PermissionStatus? LocationPermission { get; init; }

    /// <summary>Whether a notification server (<c>org.freedesktop.Notifications</c>) is there.</summary>
    public bool HasNotificationServer { get; init; }

    /// <summary>Whether a secret service (<c>org.freedesktop.secrets</c>) is there.</summary>
    public bool HasSecretService { get; init; }

    /// <summary>Whether a file manager that shows items (<c>org.freedesktop.FileManager1</c>) is there.</summary>
    public bool HasFileManager { get; init; }

    /// <summary>Whether the screen saver's inhibition (<c>org.freedesktop.ScreenSaver</c>) is there.</summary>
    public bool HasScreenSaver { get; init; }

    /// <summary>
    /// Reads what <paramref name="bus"/> offers, and for a sandboxed app (<paramref name="sandboxAppId"/>, the id the
    /// portal knows it by) what the user answered for its camera and location; what can't be read counts as not there, said once in
    /// the log (but for a permission store the sandbox doesn't reach, which is how a Flatpak is made).
    /// </summary>
    public static async Task<DesktopServices> ProbeAsync(DBusConnection bus, Action<string, Exception> log, string? sandboxAppId = null,
        CancellationToken cancellationToken = default)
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
        var location = Version(PortalInterfaces.Location);
        var screenCast = Version(PortalInterfaces.ScreenCast);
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
            ScreenCast = await screenCast.ConfigureAwait(true),
            Location = await location.ConfigureAwait(true),
            CameraPermission = await Permission(camera, PermissionStore.DevicesTable, PermissionStore.CameraEntry, CameraStatusOf).ConfigureAwait(true),
            LocationPermission = await Permission(location, PermissionStore.LocationTable, PermissionStore.LocationEntry, LocationStatusOf).ConfigureAwait(true),
            HasNotificationServer = names.Contains(FreedesktopNotifications.ServerName),
            HasSecretService = names.Contains(SecretService.ServiceName),
            HasFileManager = names.Contains(FreedesktopNames.FileManager),
            HasScreenSaver = names.Contains(FreedesktopNames.ScreenSaver),
        };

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

        async Task<PermissionStatus?> Permission(Task<uint?> version, string table, string entry, Func<IReadOnlyList<string>?, PermissionStatus> statusOf) =>
            sandboxAppId is not null && await version.ConfigureAwait(true) is not null
                ? await ReadPermissionAsync(bus, table, entry, sandboxAppId, statusOf, cancellationToken).ConfigureAwait(true)
                : null;
    }

    /// <summary>
    /// What the permission store says of <paramref name="appId"/> in <paramref name="entry"/> of
    /// <paramref name="table"/>, as <paramref name="statusOf"/> reads it; null where the store can't be read.
    /// </summary>
    private static async Task<PermissionStatus?> ReadPermissionAsync(DBusConnection bus, string table, string entry, string appId,
        Func<IReadOnlyList<string>?, PermissionStatus> statusOf, CancellationToken cancellationToken)
    {
        try
        {
            return statusOf(await PermissionStore.LookupAsync(bus, table, entry, appId, cancellationToken).ConfigureAwait(true));
        }
        catch (DBusException)
        {
            // The sandbox keeps the store from the app (or there is none): the portal knows, and a request asks it.
            return null;
        }
    }

    /// <summary>
    /// The camera's status the store's permissions of the app make: the portal's <c>yes</c> and <c>no</c> (its first
    /// word, as the portal reads it); not determined for none.
    /// </summary>
    internal static PermissionStatus CameraStatusOf(IReadOnlyList<string>? permissions) => permissions is [var answer, ..] ? answer switch
    {
        "yes" => PermissionStatus.Granted,
        "no" => PermissionStatus.Denied,
        _ => PermissionStatus.NotDetermined,
    } : PermissionStatus.NotDetermined;

    /// <summary>
    /// The location's status the store's permissions of the app make: how exactly it may know and when it last did, the
    /// first <see cref="PermissionStore.LocationNone"/> where the user refused; not determined for anything less, as the
    /// portal reads it, which asks then.
    /// </summary>
    internal static PermissionStatus LocationStatusOf(IReadOnlyList<string>? permissions) => permissions is [var accuracy, _, ..]
        ? accuracy == PermissionStore.LocationNone ? PermissionStatus.Denied : PermissionStatus.Granted
        : PermissionStatus.NotDetermined;
}
