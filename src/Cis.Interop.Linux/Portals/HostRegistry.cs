namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's registry of apps that aren't sandboxed (<c>org.freedesktop.host.portal.Registry</c>): an app
/// that isn't in a Flatpak or Snap tells the portal its id for a connection, so the portal names it in its dialogs and
/// keeps its permissions under that id.
/// </summary>
/// <remarks>
/// The registration holds for the connection, and only as its first call to the portal: the portal decides who a
/// connection is the first time it hears from it. The portal looks the id up among the desktop entries, so an app that
/// writes its own as it starts registers once it is written.
/// </remarks>
internal static class HostRegistry
{
    public const string Interface = "org.freedesktop.host.portal.Registry";

    /// <summary>
    /// Registers <paramref name="appId"/> (nothing for an empty one) for <paramref name="connection"/> where the portal
    /// keeps a registry. A portal before the registry (before 1.19), or one that knows the app already (sandboxed, or
    /// registered), or that finds no desktop entry of the id (a development build's), answers with an error that is let
    /// go of: it tells the app by other means (its systemd unit, or not at all). Fails with other
    /// <see cref="DBusException"/>s.
    /// </summary>
    public static async Task RegisterAsync(DBusConnection connection, string? appId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrEmpty(appId)) return;
        var register = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, Interface, "Register", "sa{sv}");
        register.WriteString(appId);
        register.BeginArray();
        register.EndArray();
        try
        {
            await connection.CallAsync(register, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.IsAbsence || exception.ErrorName is DBusErrors.AccessDenied or DBusErrors.InvalidArgs or DBusErrors.Failed
            || exception.ErrorName.StartsWith(PortalRequest.ErrorPrefix, StringComparison.Ordinal))
        {
        }
    }
}
