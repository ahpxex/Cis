using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The media (<see cref="IMedia"/>) through GStreamer 1.x, loaded as the platform first offers them: <c>playbin</c>
/// plays (<see cref="LinuxMediaPlayer"/>), a camera's source into an <c>appsink</c> shows a camera
/// (<see cref="LinuxCameraSession"/>), the system's audio source through an AAC encoder into <c>mp4mux</c> records the
/// microphone (<see cref="LinuxAudioRecorder"/>). Where GStreamer isn't installed there are none
/// (<see cref="LinuxPlatform.Media"/> is null).
/// </summary>
/// <remarks>
/// <para>
/// The camera and microphone are used only once the permission reads granted (<see cref="LinuxPermissions"/>, the
/// platform's <see cref="IPermissions"/>), which nothing here asks for: an app that isn't sandboxed is granted them and
/// opens the devices the user's account can. A sandboxed app reaches the camera only through the desktop portal's
/// Camera, whose <c>AccessCamera</c> asks the user (<see cref="IPermissions.RequestAsync"/>); until the user allowed it,
/// starting a camera throws. Once allowed, the portal shows the cameras only on a PipeWire connection of its own
/// (<c>OpenPipeWireRemote</c>), which the device monitor doesn't read: a sandboxed app that sees no camera where the
/// portal says the system has one throws <see cref="UnauthorizedAccessException"/>, saying so, rather than that there is
/// none.
/// </para>
/// </remarks>
internal sealed class LinuxMedia : IMedia
{
    private readonly Func<Dispatcher> _dispatcher;
    private readonly Func<bool> _cameraBehindPortal;

    /// <param name="dispatcher">The UI thread's dispatcher, the platform's run's.</param>
    /// <param name="readPermission">Reads whether the user allowed the app a device (<see cref="LinuxPermissions.Read"/>).</param>
    /// <param name="cameraBehindPortal">Whether the app is sandboxed and the desktop portal says the system has a camera (<see cref="LinuxPermissions.CameraBehindPortal"/>).</param>
    private LinuxMedia(Func<Dispatcher> dispatcher, Func<PermissionKind, PermissionStatus> readPermission, Func<bool> cameraBehindPortal)
    {
        _dispatcher = dispatcher;
        _cameraBehindPortal = cameraBehindPortal;
        ReadPermission = readPermission;
    }

    /// <summary>The media, or null where GStreamer can't be loaded (<paramref name="why"/> says why).</summary>
    public static LinuxMedia? TryCreate(Func<Dispatcher> dispatcher, Func<PermissionKind, PermissionStatus> readPermission, Func<bool> cameraBehindPortal, out string? why) =>
        GStreamer.TryInitialize(out why) ? new LinuxMedia(dispatcher, readPermission, cameraBehindPortal) : null;

    /// <summary>
    /// Reads whether the user allowed the app a device, on the UI thread: the platform's permissions, unless a test sets
    /// another reading, to check what happens when not allowed.
    /// </summary>
    internal Func<PermissionKind, PermissionStatus> ReadPermission { get; set; }

    /// <summary>
    /// The source a camera session reads from, as a <c>gst-launch</c> description, for the camera given; the device's
    /// unless a test sets another (a file's), as a machine without a camera can't check the session otherwise.
    /// </summary>
    internal Func<CameraDevice, string>? CameraSource { get; set; }

    /// <summary>
    /// The source a recorder records, as a single <c>gst-launch</c> element: the default microphone's unless a test sets
    /// another (a live test tone), as a machine without a microphone can't check a recording otherwise. It is live, as a
    /// microphone is: it gives nothing until the pipeline plays.
    /// </summary>
    internal string? MicrophoneSource { get; set; }

    /// <inheritdoc/>
    public IMediaPlayer CreatePlayer()
    {
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        return new LinuxMediaPlayer(dispatcher);
    }

    /// <inheritdoc/>
    public IReadOnlyList<CameraDevice> Cameras => LinuxCameras.Discover();

    /// <inheritdoc/>
    public ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        // Before the camera is touched.
        Authorize(ReadPermission(PermissionKind.Camera), PermissionKind.Camera);
        if (camera is null)
        {
            var cameras = Cameras;
            if (cameras.Count == 0)
            {
                throw _cameraBehindPortal()
                    ? new UnauthorizedAccessException(
                        "The sandbox shows the camera only on the desktop portal's own PipeWire connection, which the camera sessions don't read.")
                    : new InvalidOperationException("There is no camera.");
            }
            camera = cameras[0];
        }
        return LinuxCameraSession.Start(dispatcher, target, camera, CameraSource);
    }

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder()
    {
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        return new LinuxAudioRecorder(dispatcher, permission => ReadPermission(permission), () => MicrophoneSource);
    }

    /// <summary>Throws unless <paramref name="status"/> is granted: the camera or microphone may be used only then.</summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed it, turned it off, or a policy keeps the app from it.</exception>
    internal static void Authorize(PermissionStatus status, PermissionKind permission)
    {
        var what = permission == PermissionKind.Camera ? "camera" : "microphone";
        switch (status)
        {
            case PermissionStatus.Granted:
                return;
            case PermissionStatus.NotDetermined:
                throw new UnauthorizedAccessException(
                    $"The user hasn't allowed the app the {what}: ask first (IPermissions.RequestAsync), which nothing here does.");
            case PermissionStatus.Denied:
                throw new UnauthorizedAccessException($"The user didn't allow the app the {what}; only the user can allow it, in the desktop's settings.");
            default:
                throw new UnauthorizedAccessException($"A policy on this computer keeps the app from the {what}.");
        }
    }
}
