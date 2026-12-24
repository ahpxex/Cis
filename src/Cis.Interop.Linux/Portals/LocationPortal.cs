namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's Location (<c>org.freedesktop.portal.Location</c>), through which a sandboxed app learns where the
/// computer is: a session says how exactly, starting it asks the user unless they answered before, and the portal then
/// signals each new location (<c>LocationUpdated</c>, on its own object, with the session's path).
/// </summary>
/// <remarks>
/// The portal keeps the user's answer in its permission store (table <see cref="PermissionStore.LocationTable"/>, id
/// <see cref="PermissionStore.LocationEntry"/>): how exactly the app may know, <see cref="PermissionStore.LocationNone"/>
/// for not at all, and when it last did.
/// </remarks>
internal static class LocationPortal
{
    /// <summary>The portal's error where the user turned the location off for every app, or the system keeps it from apps.</summary>
    public const string NotAllowedError = "org.freedesktop.portal.Error.NotAllowed";

    // The interface's accuracy levels, which aren't GeoClue's.
    public const uint CityLevel = 2;
    public const uint StreetLevel = 4;
    public const uint ExactLevel = 5;

    /// <summary>
    /// Makes a session (<c>CreateSession</c>) that tells the location as exactly as <paramref name="level"/>, each
    /// <paramref name="distance"/> meters apart; its path, to <see cref="CloseSession"/> when done.
    /// </summary>
    /// <exception cref="DBusException">The portal refused, or hasn't the interface.</exception>
    public static Task<string> CreateSessionAsync(DBusConnection connection, uint level, uint distance)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.Location, "CreateSession", "a{sv}");
        call.WriteValue(DBusValue.Dictionary(
            KeyValuePair.Create("session_handle_token", DBusValue.String(PortalRequest.NewToken())),
            KeyValuePair.Create("distance-threshold", DBusValue.UInt32(distance)),
            KeyValuePair.Create("accuracy", DBusValue.UInt32(level))));
        // The one portal method that answers with the session itself, making no request.
        return connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("o");
            return reply.GetReader().ReadObjectPath();
        });
    }

    /// <summary>
    /// Starts <paramref name="session"/>, for which the portal asks the user the first time, its dialog attached to
    /// <paramref name="parentWindow"/> (a portal's window identifier, or empty): how the request ended,
    /// <see cref="PortalResponseCode.Cancelled"/> where the user doesn't allow it. Canceled, the portal takes its dialog
    /// away.
    /// </summary>
    /// <exception cref="DBusException">The portal refused the call.</exception>
    public static async Task<PortalResponseCode> StartAsync(DBusConnection connection, string session, string parentWindow, CancellationToken cancellationToken = default)
    {
        using var request = await PortalRequest.StartAsync(connection, PortalInterfaces.Location, "Start", "osa{sv}", call =>
        {
            call.WriteObjectPath(session);
            call.WriteString(parentWindow);
        }, null, cancellationToken).ConfigureAwait(false);
        try
        {
            return (await request.Response.WaitAsync(cancellationToken).ConfigureAwait(false)).Code;
        }
        catch (OperationCanceledException)
        {
            request.Close();
            throw;
        }
    }

    /// <summary>Closes <paramref name="session"/>: the portal tells it nothing more, and takes its dialog away. No answer is waited for.</summary>
    public static void CloseSession(DBusConnection connection, string session) =>
        connection.TrySend(DBusMessageWriter.MethodCall(PortalRequest.PortalName, session, GlobalShortcutsPortal.SessionInterface, "Close"));

    /// <summary>What a <c>LocationUpdated</c> signal says: the session told, and the place (null where it tells none).</summary>
    public static (string Session, GeoPosition? Position)? ReadUpdate(DBusMessage signal)
    {
        if (!signal.HasSignature("oa{sv}")) return null;
        var reader = signal.GetReader();
        return (reader.ReadObjectPath(), GeoPosition.Read(reader.ReadValue("a{sv}")));
    }
}
