using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The media (<see cref="IMedia"/>) through GStreamer 1.x, loaded as the platform first offers them: <c>playbin</c>
/// plays (<see cref="LinuxMediaPlayer"/>), a camera's source into an <c>appsink</c> shows a camera
/// (<see cref="LinuxCameraSession"/>), the system's audio source through an AAC encoder into <c>mp4mux</c> records the
/// microphone (<see cref="LinuxAudioRecorder"/>), and pipelines the app feeds or reads carry its own sound
/// (<see cref="LinuxAudioOutput"/>, <see cref="LinuxAudioInput"/>) and videos (<see cref="LinuxVideoWriter"/>). Where GStreamer isn't installed there are none
/// (<see cref="LinuxPlatform.Media"/> is null).
/// </summary>
/// <remarks>
/// <para>
/// The camera and microphone are used only once the permission reads granted (<see cref="LinuxPermissions"/>, the
/// platform's <see cref="IPermissions"/>), which nothing here asks for: an app that isn't sandboxed is granted them and
/// opens the devices the user's account can. A sandboxed app reaches the camera only through the desktop portal's
/// Camera, whose <c>AccessCamera</c> asks the user (<see cref="IPermissions.RequestAsync"/>); until the user allowed it,
/// starting a camera throws and none is listed. Once allowed, the cameras are those on the PipeWire connection the
/// portal opens for the app (<see cref="PortalCameras"/>).
/// </para>
/// </remarks>
internal sealed class LinuxMedia : IMedia, IDisposable
{
    private readonly Func<Dispatcher> _dispatcher;
    private readonly Func<bool> _hasPortalCameras;
    private readonly PortalCameras _portalCameras;
    private readonly LinuxAudioDevices _outputs;

    /// <param name="dispatcher">The UI thread's dispatcher, the platform's run's.</param>
    /// <param name="readPermission">Reads whether the user allowed the app a device (<see cref="LinuxPermissions.Read"/>).</param>
    /// <param name="hasPortalCameras">Whether the app reaches the cameras through the desktop portal (<see cref="LinuxPermissions.HasPortalCameras"/>).</param>
    /// <param name="portalCameras">The cameras the portal shows it.</param>
    private LinuxMedia(Func<Dispatcher> dispatcher, Func<PermissionKind, PermissionStatus> readPermission, Func<bool> hasPortalCameras, PortalCameras portalCameras)
    {
        _dispatcher = dispatcher;
        _hasPortalCameras = hasPortalCameras;
        _portalCameras = portalCameras;
        _outputs = new LinuxAudioDevices(dispatcher);
        ReadPermission = readPermission;
    }

    /// <summary>The media, or null where GStreamer can't be loaded (<paramref name="why"/> says why).</summary>
    public static LinuxMedia? TryCreate(Func<Dispatcher> dispatcher, Func<PermissionKind, PermissionStatus> readPermission, Func<bool> hasPortalCameras, PortalCameras portalCameras, out string? why) =>
        GStreamer.TryInitialize(out why) ? new LinuxMedia(dispatcher, readPermission, hasPortalCameras, portalCameras) : null;

    /// <summary>Lets go of the portal's connection and the watching of outputs, as the platform's run ends.</summary>
    public void Dispose()
    {
        _portalCameras.Dispose();
        _outputs.Dispose();
    }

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
    public IReadOnlyList<CameraDevice> Cameras => ListCameras(out _);

    // The cameras, and why the portal's couldn't be read.
    private IReadOnlyList<CameraDevice> ListCameras(out string? why) => LinuxCameras.Discover(_hasPortalCameras() ? _portalCameras : null, out why);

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
            var cameras = ListCameras(out var why);
            if (cameras.Count == 0) throw new InvalidOperationException(why is null ? "There is no camera." : $"The desktop portal's cameras can't be read: {why}");
            camera = cameras[0];
        }
        return LinuxCameraSession.Start(dispatcher, target, camera, _hasPortalCameras() ? _portalCameras : null, CameraSource);
    }

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder()
    {
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        return new LinuxAudioRecorder(dispatcher, permission => ReadPermission(permission), () => MicrophoneSource);
    }

    /// <inheritdoc/>
    public IReadOnlyList<AudioOutputDevice> AudioOutputs => LinuxAudioDevices.Outputs;

    /// <inheritdoc/>
    public event Action? AudioOutputsChanged
    {
        add => _outputs.Changed += value;
        remove => _outputs.Changed -= value;
    }

    /// <inheritdoc/>
    public IAudioOutput OpenAudioOutput(AudioFormat format, AudioFill fill, AudioOutputDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(fill);
        CheckFormat(format);
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        return new LinuxAudioOutput(dispatcher, format, fill, device);
    }

    /// <inheritdoc/>
    public IAudioInput OpenMicrophone(AudioFormat format, AudioHeard heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        CheckFormat(format);
        var dispatcher = _dispatcher();
        dispatcher.VerifyAccess();
        // Before the microphone is touched.
        Authorize(ReadPermission(PermissionKind.Microphone), PermissionKind.Microphone);
        if (MicrophoneSource is null && !LinuxMicrophones.Any()) throw new InvalidOperationException("There is no microphone.");
        return new LinuxAudioInput(dispatcher, format, heard, MicrophoneSource ?? "autoaudiosrc");
    }

    /// <inheritdoc/>
    public IVideoWriter CreateVideoWriter(string path, VideoWriterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A video goes to a full path.", nameof(path));
        options.Validate();
        return new LinuxVideoWriter(path, options);
    }

    private static void CheckFormat(AudioFormat format)
    {
        if (format.Channels == 0) throw new ArgumentException("The format is empty: use AudioFormat.Default, or a rate and channels.", nameof(format));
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
