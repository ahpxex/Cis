using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The media (<see cref="IMedia"/>) through AVFoundation: <c>AVPlayer</c> plays (<see cref="MacMediaPlayer"/>), an
/// <c>AVCaptureSession</c> shows a camera (<see cref="MacCameraSession"/>), <c>AVAudioRecorder</c> records the
/// microphone (<see cref="MacAudioRecorder"/>).
/// </summary>
/// <remarks>
/// The camera's and microphone's permissions are read from the system (<see cref="MacPermissions.Read"/>) before
/// anything opens the device, which would make the system ask the user: one the user hasn't allowed throws instead,
/// and nothing asks.
/// </remarks>
internal sealed class MacMedia(MacPlatform platform) : IMedia
{
    /// <summary>
    /// Reads whether the user allowed the app a device; the system's answer unless a test sets another, so that it can
    /// check what happens when not allowed without the system asking (or the camera turning on).
    /// </summary>
    internal Func<PermissionKind, PermissionStatus> ReadPermission { get; set; } = MacPermissions.Read;

    /// <inheritdoc/>
    public IMediaPlayer CreatePlayer()
    {
        platform.Dispatcher.VerifyAccess();
        return new MacMediaPlayer(platform);
    }

    /// <inheritdoc/>
    public IReadOnlyList<CameraDevice> Cameras => MacCameraSession.Discover();

    /// <inheritdoc/>
    public ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        platform.Dispatcher.VerifyAccess();
        // Before the camera is touched: opening a device input is what makes the system ask.
        Authorize(ReadPermission(PermissionKind.Camera), PermissionKind.Camera);
        if (camera is null)
        {
            var cameras = Cameras;
            camera = cameras.Count > 0 ? cameras[0] : throw new InvalidOperationException("There is no camera.");
        }
        return MacCameraSession.Start(platform, target, camera);
    }

    /// <summary>Throws unless <paramref name="status"/> is granted: the camera or microphone may be used only then.</summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed it, refused it, or a policy keeps the app from it.</exception>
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
                throw new UnauthorizedAccessException($"The user refused the app the {what}; only they can allow it, in System Settings.");
            default:
                throw new UnauthorizedAccessException($"A policy on this Mac keeps the app from the {what}.");
        }
    }

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder()
    {
        platform.Dispatcher.VerifyAccess();
        return new MacAudioRecorder(platform, permission => ReadPermission(permission));
    }

    /// <summary>
    /// What an <c>NSError</c> says went wrong, for the app to show: its description and, when it has one that adds to it,
    /// the reason ("Cannot Open: This media format is not supported."); <paramref name="fallback"/> without an error.
    /// </summary>
    internal static string Describe(nint error, string fallback)
    {
        if (error == 0) return fallback;
        using var pool = AutoreleasePool.Push();
        var description = Text(Msg.Send(error, Sel.Get("localizedDescription")));
        var reason = Text(Msg.Send(error, Sel.Get("localizedFailureReason")));
        return Join(description, reason) ?? fallback;
    }

    /// <summary>A description and a reason joined as the app shows them; either may be missing or the same as the other.</summary>
    internal static string? Join(string? description, string? reason)
    {
        if (string.IsNullOrWhiteSpace(description)) return string.IsNullOrWhiteSpace(reason) ? null : reason;
        if (string.IsNullOrWhiteSpace(reason) || description.Contains(reason, StringComparison.Ordinal)) return description;
        return $"{description.TrimEnd('.')}: {reason}";
    }

    private static string? Text(nint value) => value == 0 ? null : NSString.ToManaged(value);
}
