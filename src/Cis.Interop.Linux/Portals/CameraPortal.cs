using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// The desktop portal's Camera (<c>org.freedesktop.portal.Camera</c>), through which a sandboxed app reaches the
/// cameras: <c>AccessCamera</c> asks the user, and only then does <c>OpenPipeWireRemote</c> give the app a PipeWire
/// connection that shows them (<see cref="OpenPipeWireRemoteAsync"/>).
/// </summary>
/// <remarks>
/// The portal keeps the user's answer in its permission store (table <c>devices</c>, id <c>camera</c>, see
/// <see cref="PermissionStore"/>): once the user answered, <c>AccessCamera</c> answers at once with it, asking nothing.
/// </remarks>
internal static class CameraPortal
{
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

    /// <summary>
    /// A connection to PipeWire (a socket's descriptor, the caller's) that shows the cameras, and nothing else
    /// (<c>OpenPipeWireRemote</c>). It asks the user nothing.
    /// </summary>
    /// <exception cref="DBusException">The portal refused: the user didn't allow the app the camera; or it can't be asked.</exception>
    public static Task<SafeFileHandle> OpenPipeWireRemoteAsync(DBusConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var call = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.Camera, "OpenPipeWireRemote", "a{sv}");
        call.BeginArray();
        call.EndArray();
        return connection.CallAsync(call, static reply =>
        {
            reply.ExpectSignature("h");
            return reply.GetReader().ReadUnixFd();
        }, cancellationToken);
    }
}
