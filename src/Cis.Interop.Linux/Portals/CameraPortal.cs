namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's Camera (<c>org.freedesktop.portal.Camera</c>), through which a sandboxed app reaches the
/// cameras: <c>AccessCamera</c> asks the user, and only then does <c>OpenPipeWireRemote</c> give the app a PipeWire
/// connection that shows them. Whether there is a camera is read without asking anything; <see cref="AccessCameraAsync"/>
/// asks.
/// </summary>
/// <remarks>
/// The portal keeps the user's answer in its permission store (table <c>devices</c>, id <c>camera</c>, see
/// <see cref="PermissionStore"/>): once the user answered, <c>AccessCamera</c> answers at once with it, asking nothing.
/// </remarks>
internal static class CameraPortal
{
    /// <summary>
    /// Whether the system has a camera the portal would give access to (<c>IsCameraPresent</c>); false where the portal
    /// hasn't the interface.
    /// </summary>
    /// <exception cref="DBusException">The portal couldn't be asked.</exception>
    public static async Task<bool> IsCameraPresentAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, DBusConnection.PropertiesInterface, "Get", "ss");
        call.WriteString(PortalInterfaces.Camera);
        call.WriteString("IsCameraPresent");
        try
        {
            return await connection.CallAsync(call, static reply =>
            {
                reply.ExpectSignature("v");
                var value = reply.GetReader().ReadVariant();
                return value.Type == DBusType.Boolean && value.AsBoolean();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException exception) when (exception.IsAbsence || exception.ErrorName is DBusErrors.InvalidArgs or DBusErrors.UnknownProperty)
        {
            return false;
        }
    }

    /// <summary>
    /// Asks for the cameras (<c>AccessCamera</c>): the portal asks the user, unless the user answered before, and
    /// completes with how the request ended, <see cref="PortalResponseCode.Success"/> when the app may use them.
    /// </summary>
    /// <exception cref="DBusException">The portal refused the call, or hasn't the interface (<see cref="DBusException.IsAbsence"/>).</exception>
    public static async Task<PortalResponseCode> AccessCameraAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var request = await PortalRequest.StartAsync(connection, PortalInterfaces.Camera, "AccessCamera", "a{sv}", null, null, cancellationToken).ConfigureAwait(false);
        return (await request.Response.WaitAsync(cancellationToken).ConfigureAwait(false)).Code;
    }
}
