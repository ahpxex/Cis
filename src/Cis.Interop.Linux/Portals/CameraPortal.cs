namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's Camera (<c>org.freedesktop.portal.Camera</c>), through which a sandboxed app reaches the
/// cameras: <c>AccessCamera</c> asks the user, and only then does <c>OpenPipeWireRemote</c> give the app a PipeWire
/// connection that shows them. Only whether there is a camera is read here, which asks nothing.
/// </summary>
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
}
