using System.Diagnostics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The permissions (<see cref="IPermissions"/>) as Linux's desktops keep them: none for an app outside a sandbox; for a
/// sandboxed one (Flatpak, Snap) the desktop portal's, of which only the camera's is the user's to answer. The media
/// read the camera's and microphone's here before touching a device (<see cref="LinuxMedia"/>), and the screen capture
/// reads screen recording's (<see cref="LinuxScreenCapture"/>).
/// </summary>
/// <remarks>
/// <para>
/// An app that isn't sandboxed is asked nothing: it may open the cameras and microphones the user's account can, and the
/// accessibility bus is every app's, so each reads <see cref="PermissionStatus.Granted"/>; whether a device opens is the
/// device's to say, as the call that opens it fails.
/// </para>
/// <para>
/// A sandboxed app reaches the cameras only through the portal's Camera, which asks the user (<c>AccessCamera</c>) and
/// keeps the answer in its permission store. The status is the store's (read before the launch with the desktop's
/// services, then followed as it changes): granted, denied, or not determined until the user answers. A Flatpak
/// reaches the store only where its manifest lets it talk to it; where it can't, the status is not determined until a
/// request, which the portal answers at once (asking nothing) when the user answered before, and then what it answered.
/// Where the portal has no Camera the sandbox's own devices are all there is, asking nothing: granted. The microphones
/// are the sandbox's audio socket, granted or not by its manifest, which no one asks at run time: granted.
/// </para>
/// <para>
/// Screen recording reads <see cref="PermissionStatus.Granted"/> everywhere: the desktop keeps no permission for it.
/// What the app may record is decided each time, in the portal's ScreenCast chooser, where the user picks the screens
/// and windows to share or cancels (<see cref="LinuxScreenCapture"/>); that choice is the user's consent, made anew for
/// each session, and nothing is shown before the app asks to list what can be captured.
/// </para>
/// <para>
/// The settings that govern a permission (<see cref="OpenSettings"/>) are the desktop's per-app ones, which only a
/// sandboxed app has: GNOME Settings' Apps page of the app, KDE's Flatpak permissions. The sandbox itself keeps the app
/// from running the desktop's programs, though, and no portal opens the desktop's settings, so from inside one nothing
/// opens unless the sandbox lets the program run. Outside a sandbox nothing governs the app, and nothing opens.
/// </para>
/// </remarks>
internal sealed class LinuxPermissions : IPermissions, IDisposable
{
    private readonly DesktopHost _host;
    private readonly string? _appId;
    private PermissionStatus? _camera;
    private IDisposable? _following;
    private bool _followed;
    private bool _disposed;

    /// <param name="host">The desktop's services as the platform has them.</param>
    /// <param name="sandboxAppId">The id the portal knows the sandboxed app by (<see cref="LinuxSandbox.AppId"/>); null outside a sandbox.</param>
    public LinuxPermissions(DesktopHost host, string? sandboxAppId)
    {
        _host = host;
        _appId = sandboxAppId;
    }

    /// <summary>What the services offer now (nothing while they are read).</summary>
    private DesktopServices Services => _host.ServicesAsync() is { IsCompletedSuccessfully: true } read ? read.Result : DesktopServices.None;

    /// <summary>Whether the cameras are the portal's to give: the app is sandboxed and the portal has the Camera interface.</summary>
    private bool CameraIsThePortals => _host.IsSandboxed && Services.Camera is not null;

    /// <summary>
    /// Whether a sandboxed app that sees no camera may have one behind the portal: the portal says the system has one,
    /// and the app reaches it only through the portal's PipeWire connection (see <see cref="LinuxMedia"/>).
    /// </summary>
    public bool CameraBehindPortal => CameraIsThePortals && Services.IsCameraPresent;

    /// <inheritdoc/>
    public PermissionStatus Status(PermissionKind permission)
    {
        _host.Dispatcher.VerifyAccess();
        return Read(permission);
    }

    /// <summary>The status of <paramref name="permission"/> as known now (see the remarks); on the UI thread, asks nothing.</summary>
    internal PermissionStatus Read(PermissionKind permission)
    {
        if (permission != PermissionKind.Camera || !CameraIsThePortals) return PermissionStatus.Granted;
        Follow();
        return _camera ?? Services.CameraPermission ?? PermissionStatus.NotDetermined;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// For a sandboxed app's camera, the portal's <c>AccessCamera</c>: it asks the user unless the user answered before
    /// (the store keeps the answer), and the status is what it answered; the request needs no declared reason, as the
    /// portal names the app itself. Everything else answers at once with its status, asking nothing.
    /// </remarks>
    public Task<PermissionStatus> RequestAsync(PermissionKind permission)
    {
        _host.Dispatcher.VerifyAccess();
        if (permission != PermissionKind.Camera || !CameraIsThePortals || _host.Bus is not { } bus) return Task.FromResult(Read(permission));
        return _host.Dispatcher.Complete(AccessCameraAsync(bus));
    }

    private async Task<PermissionStatus> AccessCameraAsync(DBusConnection bus)
    {
        PortalResponseCode answer;
        try
        {
            answer = await CameraPortal.AccessCameraAsync(bus).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            _host.Log("The desktop portal can't be asked for the camera", e);
            return Read(PermissionKind.Camera);
        }
        // The portal ends a request it can't go on with (its dialog failed) without an answer: nothing is known then.
        if (answer != PortalResponseCode.Ended) _camera = answer == PortalResponseCode.Success ? PermissionStatus.Granted : PermissionStatus.Denied;
        return Read(PermissionKind.Camera);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The desktop's settings for the sandboxed app, where it can run them (see the remarks): GNOME Settings' Apps page
    /// of the app (<c>gnome-control-center applications ID</c>), which shows its camera and microphone, or KDE's Flatpak
    /// permissions (<c>systemsettings kcm_flatpak</c>). Nothing for screen recording and accessibility, which no setting
    /// governs, nor for an app that isn't sandboxed.
    /// </remarks>
    public void OpenSettings(PermissionKind permission)
    {
        _host.Dispatcher.VerifyAccess();
        if (SettingsCommand(permission, _host.IsSandboxed, _appId, LinuxDesktop.IsGnome, LinuxDesktop.IsKde, File.Exists("/.flatpak-info")) is not { } command) return;
        if (LinuxPrograms.Find(command[0]) is not { } program) return;
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (var argument in command.AsSpan(1)) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            _host.Log($"The desktop's settings can't be opened ({command[0]})", e);
        }
    }

    /// <summary>
    /// The program and arguments that open the settings governing <paramref name="permission"/> for the app (see
    /// <see cref="OpenSettings"/>); null where none does.
    /// </summary>
    internal static string[]? SettingsCommand(PermissionKind permission, bool sandboxed, string? appId, bool gnome, bool kde, bool flatpak)
    {
        if (!sandboxed || permission is not (PermissionKind.Camera or PermissionKind.Microphone)) return null;
        if (gnome && appId is not null) return ["gnome-control-center", "applications", appId];
        if (kde && flatpak) return ["systemsettings", "kcm_flatpak"];
        return null;
    }

    /// <summary>
    /// Follows the store's changes of the camera's answer, once, where the store could be read before the launch
    /// (<see cref="DesktopServices.CameraPermission"/>): the user changing it in the desktop's settings is seen.
    /// </summary>
    private void Follow()
    {
        if (_followed || _disposed || _appId is null || Services.CameraPermission is null || _host.Bus is not { } bus) return;
        _followed = true;
        _host.Dispatcher.Observe(FollowAsync(bus, _appId));
    }

    private async Task FollowAsync(DBusConnection bus, string appId)
    {
        var rule = new DBusMatchRule { Sender = PermissionStore.Name, Path = PermissionStore.Path, Interface = PermissionStore.Interface, Member = "Changed" };
        rule.Args[0] = PermissionStore.DevicesTable;
        rule.Args[1] = PermissionStore.CameraEntry;
        IDisposable following;
        try
        {
            following = await bus.AddMatchAsync(rule, signal => OnStoreChanged(signal, appId)).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            _host.Log("The portal's permission store can't be followed", e);
            return;
        }
        if (_disposed) following.Dispose();
        else _following = following;
    }

    // Changed (s table, s id, b deleted, v data, a{sas} permissions): the entry as it is now.
    private void OnStoreChanged(DBusMessage signal, string appId)
    {
        if (_disposed || !signal.HasSignature("ssbva{sas}")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != PermissionStore.DevicesTable || reader.ReadString() != PermissionStore.CameraEntry) return;
        var deleted = reader.ReadBoolean();
        _ = reader.ReadVariant();
        var permissions = reader.ReadValue("a{sas}");
        IReadOnlyList<string>? answer = null;
        if (!deleted && permissions.TryGetValue(appId, out var words))
        {
            var list = new string[words.Count];
            for (var i = 0; i < list.Length; i++) list[i] = words[i].AsString();
            answer = list;
        }
        _camera = DesktopServices.CameraStatusOf(answer);
    }

    /// <summary>Stops following the store, as the run ends.</summary>
    public void Dispose()
    {
        _disposed = true;
        _following?.Dispose();
        _following = null;
    }
}
