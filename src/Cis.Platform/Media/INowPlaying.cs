using Cis.Graphics;

namespace Cis.Platform;

/// <summary>Whether what the system shows as playing (<see cref="NowPlayingInfo"/>) plays.</summary>
public enum NowPlayingState : byte
{
    /// <summary>It plays: the system moves the position on by itself, at <see cref="NowPlayingInfo.Rate"/>.</summary>
    Playing,

    /// <summary>It is paused where <see cref="NowPlayingInfo.Position"/> says.</summary>
    Paused,

    /// <summary>It is stopped, or ended.</summary>
    Stopped,
}

/// <summary>What the system can ask of the app that plays (<see cref="INowPlaying.Commands"/>), as a set.</summary>
[Flags]
public enum MediaCommands : byte
{
    None = 0,
    Play = 1 << 0,
    Pause = 1 << 1,
    Stop = 1 << 2,
    Next = 1 << 3,
    Previous = 1 << 4,

    /// <summary>Going to a position in what plays, as dragging the system's slider asks for.</summary>
    Seek = 1 << 5,
}

/// <summary>One thing the system asked of the app that plays (<see cref="INowPlaying.CommandReceived"/>).</summary>
/// <param name="Command">What is asked: one of the commands, never a combination.</param>
/// <param name="Position">Where to go, for <see cref="MediaCommands.Seek"/>, within the duration shown; else null.</param>
public readonly record struct MediaCommandRequest(MediaCommands Command, TimeSpan? Position = null);

/// <summary>
/// What the app plays, as the system shows it to the user outside the app's windows (<see cref="INowPlaying.Show"/>).
/// </summary>
public sealed record NowPlayingInfo
{
    /// <summary>What plays: the track, the episode, the video.</summary>
    public required string Title { get; init; }

    /// <summary>Who plays it, or made it; empty when there is none to name.</summary>
    public string Artist { get; init; } = "";

    /// <summary>What it is part of: the album, the series; empty when nothing.</summary>
    public string Album { get; init; } = "";

    /// <summary>The cover, best square and at least 512 pixels wide; null for none. The system scales it.</summary>
    public Bitmap? Artwork { get; init; }

    /// <summary>How long it is; null for one without an end (a live stream).</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>
    /// Where it is as this is shown. The system counts on from there itself while it plays, so the app shows the
    /// information again only as something changes (another track, a pause, a seek), not as time goes by.
    /// </summary>
    public TimeSpan Position { get; init; }

    /// <summary>How fast it plays; 1 is normal speed.</summary>
    public float Rate { get; init; } = 1;

    /// <summary>Whether it plays now.</summary>
    public NowPlayingState State { get; init; }

    /// <summary>Checks the values, as the platforms do when shown.</summary>
    /// <exception cref="ArgumentException">There is no title, a time is negative, or the rate isn't positive.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Title)) throw new ArgumentException("What plays is shown by its title: give it one.");
        if (Duration is { } duration && duration <= TimeSpan.Zero) throw new ArgumentException("A duration is positive; one without an end has none.");
        if (Position < TimeSpan.Zero) throw new ArgumentException("A position isn't before the start.");
        if (!(Rate > 0 && float.IsFinite(Rate))) throw new ArgumentException("A rate is positive: what is paused says so in its state.");
        if (!Enum.IsDefined(State)) throw new ArgumentException("The state is playing, paused or stopped.");
    }
}

/// <summary>
/// What the app plays, shown by the system outside the app's windows, and the system's media controls asking things of
/// the app (<see cref="IPlatform.NowPlaying"/>): the media keys of the keyboard, headphones' buttons, Control Center's
/// player on macOS (<c>MPNowPlayingInfoCenter</c>, <c>MPRemoteCommandCenter</c>), the volume flyout's and the lock
/// screen's on Windows (<c>SystemMediaTransportControls</c>), the desktop's on Linux (MPRIS on the session bus, which
/// <c>playerctl</c> reads too). On the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// It is the app's own doing: nothing a media player plays shows here unless the app shows it. The systems give their
/// controls to one app at a time, the one that last played, so showing something as playing takes them from another app;
/// an app shows what the user started, not a clip in passing.
/// </para>
/// <para>
/// The controls offer what <see cref="Commands"/> has, and nothing else is asked of the app. A key that both plays and
/// pauses is asked as whichever turns the state shown (<see cref="NowPlayingInfo.State"/>) around, so the app shows a
/// change as soon as it made it.
/// </para>
/// </remarks>
public interface INowPlaying
{
    /// <summary>Shows <paramref name="info"/> in place of what was shown; null takes it away, and the controls with it.</summary>
    /// <exception cref="ArgumentException">The information isn't valid (<see cref="NowPlayingInfo.Validate"/>).</exception>
    void Show(NowPlayingInfo? info);

    /// <summary>What the app does when asked; none at first.</summary>
    MediaCommands Commands { get; set; }

    /// <summary>
    /// The user asked something through the system's controls. Raised on the UI thread, only for what
    /// <see cref="Commands"/> has and while something is shown. The app does it and shows the change (<see cref="Show"/>).
    /// </summary>
    event Action<MediaCommandRequest>? CommandReceived;
}
