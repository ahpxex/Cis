using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>The names of the desktop portal's interfaces the Linux backend uses, at <see cref="PortalRequest.PortalPath"/>.</summary>
internal static class PortalInterfaces
{
    public const string FileChooser = "org.freedesktop.portal.FileChooser";
    public const string OpenUri = "org.freedesktop.portal.OpenURI";
    public const string Trash = "org.freedesktop.portal.Trash";
    public const string Notification = "org.freedesktop.portal.Notification";
    public const string Inhibit = "org.freedesktop.portal.Inhibit";
    public const string Background = "org.freedesktop.portal.Background";
    public const string Print = "org.freedesktop.portal.Print";
    public const string GlobalShortcuts = "org.freedesktop.portal.GlobalShortcuts";
    public const string Camera = "org.freedesktop.portal.Camera";
    public const string Location = "org.freedesktop.portal.Location";
    public const string PowerProfileMonitor = "org.freedesktop.portal.PowerProfileMonitor";
    public const string ScreenCast = "org.freedesktop.portal.ScreenCast";
}

/// <summary>Well-known names of the freedesktop services on the session bus that the Linux backend may use besides the portal.</summary>
internal static class FreedesktopNames
{
    /// <summary>The file manager's interface for showing items (Nautilus, Dolphin, Nemo, Thunar...).</summary>
    public const string FileManager = "org.freedesktop.FileManager1";

    public const string FileManagerPath = "/org/freedesktop/FileManager1";

    /// <summary>The screen saver's inhibition (KDE, Xfce, and others; GNOME's own session manager besides).</summary>
    public const string ScreenSaver = "org.freedesktop.ScreenSaver";

    public const string ScreenSaverPath = "/org/freedesktop/ScreenSaver";

    /// <summary>systemd's login manager on the system bus, which takes inhibitor locks.</summary>
    public const string Login = "org.freedesktop.login1";

    public const string LoginPath = "/org/freedesktop/login1";

    public const string LoginManagerInterface = "org.freedesktop.login1.Manager";

    /// <summary>
    /// Takes an inhibitor lock of systemd-logind (<c>Inhibit</c>) on <paramref name="systemBus"/>: of
    /// <paramref name="what"/> (<c>sleep</c>, <c>idle</c>...), for <paramref name="who"/> because of
    /// <paramref name="why"/>, in <paramref name="mode"/> (<c>block</c> or <c>delay</c>). The lock holds while the
    /// descriptor it returns is open.
    /// </summary>
    /// <exception cref="DBusException">logind refused it (polkit said no), or isn't there.</exception>
    public static Task<SafeFileHandle> InhibitLoginAsync(DBusConnection systemBus, string what, string who, string why, string mode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(systemBus);
        var call = DBusMessageWriter.MethodCall(Login, LoginPath, LoginManagerInterface, "Inhibit", "ssss");
        call.WriteString(what);
        call.WriteString(who);
        call.WriteString(why);
        call.WriteString(mode);
        return systemBus.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("h");
            return reply.GetReader().ReadUnixFd();
        }, cancellationToken);
    }

    /// <summary>The names on the bus that can be started when called (<c>ListActivatableNames</c>).</summary>
    public static Task<string[]> ListActivatableNamesAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "ListActivatableNames");
        return connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("as");
            var reader = reply.GetReader();
            var names = new List<string>();
            var end = reader.BeginArray(DBusType.String);
            while (reader.HasNext(end)) names.Add(reader.ReadString());
            return names.ToArray();
        }, cancellationToken);
    }
}
