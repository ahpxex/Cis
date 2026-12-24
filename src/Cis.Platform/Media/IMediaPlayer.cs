using Cis.Graphics;

namespace Cis.Platform;

/// <summary>Where a <see cref="IMediaPlayer"/> is with what it plays.</summary>
public enum MediaState
{
    /// <summary>Nothing is open.</summary>
    Idle,

    /// <summary>Opening the source: reading the file or the first of the download, finding its tracks and length.</summary>
    Loading,

    /// <summary>Opened and at its start, not played yet: <see cref="IMediaPlayer.Duration"/> and the video's size are known.</summary>
    Ready,

    /// <summary>Playing: the position advances at <see cref="IMediaPlayer.Rate"/>.</summary>
    Playing,

    /// <summary>Paused where the app paused it, or where it seeked to while paused.</summary>
    Paused,

    /// <summary>Played to the end; playing again starts over.</summary>
    Ended,

    /// <summary>Couldn't be opened or played on (see <see cref="IMediaPlayer.Error"/>); open another source to go on.</summary>
    Failed,
}

/// <summary>
/// Plays one audio or video source at a time (<see cref="IMedia.CreatePlayer"/>): on macOS an <c>AVPlayer</c> with an
/// <c>AVPlayerItemVideoOutput</c>, on Windows Media Foundation's <c>IMFMediaEngine</c> in frame-server mode
/// (<c>TransferVideoFrame</c>), on Linux a GStreamer <c>playbin</c> with an <c>appsink</c> of BGRA video. Called on the UI
/// thread.
/// </summary>
/// <remarks>
/// <para>
/// Video pictures go into <see cref="Video"/>, a picture at a time: while it plays, the one drawing the video asks the
/// player each frame it draws to bring the surface up to the picture due now (<see cref="UpdateVideo"/>), so a picture
/// is copied only when it is shown and at the display's pace, and nothing is copied while nobody shows the video. While
/// it doesn't play (ready, paused, after a seek) the player brings in the picture where it stands itself, once decoded,
/// and tells <see cref="Changed"/>, as no frame may come to ask. Audio plays through the system's output by itself.
/// </para>
/// <para>
/// What changes on its own — the state, the duration, the video's size, an error, a seek that finished — is posted to the
/// UI thread and told by <see cref="Changed"/>; the position advances continuously while playing and is read when
/// needed. Sources are files (<c>file:</c>) and HTTPS URLs; the system's decoders decide what plays (H.264, HEVC, AAC, MP3 on
/// every platform; others where the system has them).
/// </para>
/// </remarks>
public interface IMediaPlayer : IDisposable
{
    /// <summary>
    /// Opens <paramref name="source"/>, closing what was open: the state goes to <see cref="MediaState.Loading"/> at once,
    /// then to <see cref="MediaState.Ready"/> or <see cref="MediaState.Failed"/> (told by <see cref="Changed"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The source is neither a file nor an HTTPS URL.</exception>
    void Open(Uri source);

    /// <summary>Closes what is open: the player goes back to <see cref="MediaState.Idle"/> and its video surface is cleared.</summary>
    void Close();

    /// <summary>The source open now; null when <see cref="MediaState.Idle"/>.</summary>
    Uri? Source { get; }

    /// <summary>
    /// Plays from the position (from the start when it had ended); while loading, it plays once ready. Does nothing while
    /// idle or failed.
    /// </summary>
    void Play();

    /// <summary>Pauses where it is. Does nothing unless playing (or loading, when it then won't start playing on its own).</summary>
    void Pause();

    /// <summary>
    /// Goes to <paramref name="position"/> (kept within the media), as exactly as the system can; <see cref="Changed"/>
    /// is raised once it is there. Playing goes on from there; paused, the picture there is shown.
    /// </summary>
    void Seek(TimeSpan position);

    /// <summary>Where it plays now, from the start of the media.</summary>
    TimeSpan Position { get; }

    /// <summary>How long the media is; null until known, or for a stream without an end.</summary>
    TimeSpan? Duration { get; }

    /// <summary>The state; <see cref="Changed"/> tells when it changes.</summary>
    MediaState State { get; }

    /// <summary>Why it failed, as the system says, while <see cref="MediaState.Failed"/>; else null.</summary>
    string? Error { get; }

    /// <summary>How fast it plays while playing: 1 is normal speed; from 0.25 to 4. Kept while paused.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside 0.25 to 4.</exception>
    float Rate { get; set; }

    /// <summary>How loud, from 0 (silent) to 1 (the media's own level).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside 0 to 1.</exception>
    float Volume { get; set; }

    /// <summary>Whether its audio is silenced, whatever <see cref="Volume"/> says.</summary>
    bool IsMuted { get; set; }

    /// <summary>
    /// Where its audio plays, one of <see cref="IMedia.AudioOutputs"/>; null, as at first, for the system's default, whichever
    /// that is as time goes by. Kept from one source to the next. A device that went away since is the default's again, or
    /// silence, as the system has it.
    /// </summary>
    AudioOutputDevice? AudioOutput { get; set; }

    /// <summary>Whether it starts over at the end rather than ending.</summary>
    bool IsLooping { get; set; }

    /// <summary>The video's size in pixels, as shown (rotation and pixel aspect applied); null for audio alone or until known.</summary>
    (int Width, int Height)? VideoSize { get; }

    /// <summary>Where the video's pictures go (premultiplied BGRA), cleared when another source opens.</summary>
    VideoSurface Video { get; }

    /// <summary>
    /// Brings <see cref="Video"/> up to the picture due now, if it isn't there yet: call it as a frame that draws the video
    /// is produced. Returns whether it wrote a picture. Cheap when there is none (paused, or between two pictures).
    /// </summary>
    bool UpdateVideo();

    /// <summary>
    /// The state, the duration, the video's size or the error changed, a seek finished, or the picture where it stands
    /// came in while it doesn't play. Raised on the UI thread.
    /// </summary>
    event Action? Changed;
}
