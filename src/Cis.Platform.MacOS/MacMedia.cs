using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The media (<see cref="IMedia"/>) through AVFoundation: <c>AVPlayer</c> plays (<see cref="MacMediaPlayer"/>).
/// </summary>
internal sealed class MacMedia(MacPlatform platform) : IMedia
{
    /// <inheritdoc/>
    public IMediaPlayer CreatePlayer()
    {
        platform.Dispatcher.VerifyAccess();
        return new MacMediaPlayer(platform);
    }

    /// <inheritdoc/>
    public IReadOnlyList<CameraDevice> Cameras => throw new NotSupportedException("The cameras come with a later change.");

    /// <inheritdoc/>
    public ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null) =>
        throw new NotSupportedException("The cameras come with a later change.");

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder() => throw new NotSupportedException("The recorder comes with a later change.");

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
