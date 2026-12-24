using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// Playing audio and video, recording the microphone and showing the cameras (<see cref="IPlatform.Media"/>), with the
/// system's own media frameworks: on macOS AVFoundation, on Windows Media Foundation (<c>IMFMediaEngine</c>,
/// <c>IMFSourceReader</c> and <c>IMFSinkWriter</c>), on Linux GStreamer (<c>playbin</c>, a camera's source and the
/// default audio source into <c>appsink</c> and <c>mp4mux</c>).
/// </summary>
/// <remarks>
/// <para>
/// Video goes into a <see cref="VideoSurface"/> the app draws (premultiplied BGRA; on Windows <c>MFVideoFormat_RGB32</c>,
/// on Linux GStreamer's <c>BGRA</c> caps), the latest picture winning. The camera and the microphone need the user's
/// permission (<see cref="PermissionKind.Camera"/>, <see cref="PermissionKind.Microphone"/>), which nothing here asks
/// for: starting one the user hasn't allowed throws <see cref="UnauthorizedAccessException"/>, and the app asks first
/// (<see cref="IPermissions.RequestAsync"/>). Called on the UI thread; what the media tell (a player's state, a
/// recording's end) is posted to it.
/// </para>
/// </remarks>
public interface IMedia
{
    /// <summary>A player with nothing open (<see cref="MediaState.Idle"/>). Dispose it when done.</summary>
    IMediaPlayer CreatePlayer();

    /// <summary>
    /// The cameras the system has now, the built-in one first; reading them asks nothing (on macOS an
    /// <c>AVCaptureDeviceDiscoverySession</c>, on Windows <c>MFEnumDeviceSources</c>, on Linux GStreamer's device monitor:
    /// PipeWire's video sources, else Video4Linux's).
    /// </summary>
    IReadOnlyList<CameraDevice> Cameras { get; }

    /// <summary>
    /// Starts showing <paramref name="camera"/> (the first of <see cref="Cameras"/> when null) in
    /// <paramref name="target"/>, a picture at a time as the camera takes them, written from the system's capture thread.
    /// Stop it by disposing the session. Opening a camera may take a while: where the system opens it in its own time
    /// (Linux), a camera that can't be opened stops the session (<see cref="ICameraSession.Stopped"/>) rather than throws.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed the app the camera (<see cref="PermissionKind.Camera"/>).</exception>
    /// <exception cref="InvalidOperationException">There is no camera, or the system says at once that it can't be opened (another app holds it).</exception>
    ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null);

    /// <summary>A recorder of the microphone, not recording yet. Dispose it when done.</summary>
    IAudioRecorder CreateAudioRecorder();

    /// <summary>
    /// What sound can be played on now (<see cref="IMediaPlayer.AudioOutput"/>, <see cref="OpenAudioOutput"/>), the default
    /// first; empty without any. Reading them asks nothing.
    /// </summary>
    IReadOnlyList<AudioOutputDevice> AudioOutputs { get; }

    /// <summary>One of <see cref="AudioOutputs"/> came or went, or the user chose another default. Raised on the UI thread.</summary>
    event Action? AudioOutputsChanged;

    /// <summary>
    /// Opens a stream of sound the app makes, stopped: once started, <paramref name="fill"/> is called for the samples as
    /// they are needed.
    /// </summary>
    /// <param name="format">The samples' format, converted to the device's as needed.</param>
    /// <param name="fill">Gives the samples, on the system's audio thread.</param>
    /// <param name="device">Where it plays; null for the default device, whichever that is by then.</param>
    /// <exception cref="InvalidOperationException">There is no such device, or it can't be opened.</exception>
    IAudioOutput OpenAudioOutput(AudioFormat format, AudioFill fill, AudioOutputDevice? device = null);

    /// <summary>
    /// Listens to the system's default microphone, giving <paramref name="heard"/> its samples as they come, until disposed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed the app the microphone (<see cref="PermissionKind.Microphone"/>).</exception>
    /// <exception cref="InvalidOperationException">There is no microphone, or it can't be opened.</exception>
    IAudioInput OpenMicrophone(AudioFormat format, AudioHeard heard);

    /// <summary>
    /// Starts writing a video into <paramref name="path"/>, an <c>.mp4</c> file, replaced if it exists.
    /// </summary>
    /// <exception cref="ArgumentException">The path isn't a full path, or the options aren't valid (<see cref="VideoWriterOptions.Validate"/>).</exception>
    /// <exception cref="InvalidOperationException">The system can't encode it (it has no H.264 encoder), or the file can't be written.</exception>
    IVideoWriter CreateVideoWriter(string path, VideoWriterOptions options);
}

/// <summary>A camera the system has (<see cref="IMedia.Cameras"/>).</summary>
/// <param name="Id">The system's identifier for it, which stays the same while it is connected.</param>
/// <param name="Name">Its name as the system shows it ("FaceTime HD Camera").</param>
/// <param name="IsExternal">Whether it is plugged in rather than built in (a USB camera, a phone used as a camera).</param>
public sealed record CameraDevice(string Id, string Name, bool IsExternal);

/// <summary>A camera showing in a <see cref="VideoSurface"/> (<see cref="IMedia.StartCamera"/>); disposing it stops the camera.</summary>
public interface ICameraSession : IDisposable
{
    /// <summary>The camera shown.</summary>
    CameraDevice Camera { get; }

    /// <summary>Where its pictures go.</summary>
    VideoSurface Target { get; }

    /// <summary>Whether the camera runs, or is on its way to: false once stopped, or once the system stopped it (<see cref="Error"/>).</summary>
    bool IsRunning { get; }

    /// <summary>Why the system stopped the camera (it couldn't be opened, it was unplugged, another app took it); null while it runs or was stopped by the app.</summary>
    string? Error { get; }

    /// <summary>The camera stopped running on its own (see <see cref="Error"/>). Raised on the UI thread.</summary>
    event Action? Stopped;
}
