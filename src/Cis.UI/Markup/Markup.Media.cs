using Cis.Platform;

namespace Cis.UI;

// Playing media and showing a camera in a block.
public static partial class Markup
{
    /// <summary>
    /// A player of audio and video for the block (<see cref="MediaPlayer"/>): <c>var player = UseMediaPlayer(new
    /// Uri(path), loop: true); VideoView(player: player, width: 320); Button(text: () =&gt; player.IsPlaying ? "Pause" :
    /// "Play", onClick: () =&gt; { if (player.IsPlaying) player.Pause(); else player.Play(); })</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, it stops and is disposed. It comes to life when the
    /// window opens (before its first frame), opening <paramref name="source"/> then, and playing it once ready with
    /// <paramref name="autoPlay"/>; till then its state reads loading (or idle without a source).
    /// </remarks>
    /// <param name="source">What to open, a file or an HTTPS URL; null to open something later (<see cref="MediaPlayer.Open"/>).</param>
    /// <param name="autoPlay">Whether it plays as soon as it can.</param>
    /// <param name="loop">Whether it starts over at the end rather than ending.</param>
    /// <param name="muted">Whether its sound is off.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static MediaPlayer UseMediaPlayer(Uri? source = null, bool autoPlay = false, bool loop = false, bool muted = false)
    {
        var window = UseWindow();
        var player = new MediaPlayer { IsLooping = loop, IsMuted = muted };
        if (source is not null) player.Open(source);
        if (autoPlay) player.Play();
        OnCleanup(player.Dispose);
        window.WhenOpened(_ => player.Attach(window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return player;
    }

    /// <summary>
    /// A camera's pictures for the block (<see cref="CameraFeed"/>): <c>var camera = UseCamera(); VideoView(source:
    /// camera.Video); Button("Start", onClick: () =&gt; camera.Start())</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, the camera stops. It comes to life when the window
    /// opens; with <paramref name="start"/> the camera starts then, which needs the user's permission
    /// (<see cref="PermissionKind.Camera"/>) asked for before: the feed asks nothing.
    /// </remarks>
    /// <param name="start">Whether the camera starts as soon as the window is open.</param>
    /// <param name="camera">Which camera <paramref name="start"/> starts; the system's first when null.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static CameraFeed UseCamera(bool start = false, CameraDevice? camera = null)
    {
        var window = UseWindow();
        var feed = new CameraFeed();
        if (start) feed.Start(camera);
        OnCleanup(feed.Dispose);
        window.WhenOpened(_ => feed.Attach(window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return feed;
    }

    /// <summary>
    /// A recorder of the microphone for the block (<see cref="AudioRecorder"/>): <c>var recorder = UseAudioRecorder();
    /// Button(text: () =&gt; recorder.IsRecording ? "Stop" : "Record", onClick: () =&gt; { if (recorder.IsRecording)
    /// recorder.Stop(); else recorder.Start(path); }); ProgressBar(value: () =&gt; (recorder.Level.Value.Average + 60) / 60)</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, a recording going on is finished and the recorder
    /// disposed. It comes to life when the window opens. Recording needs the user's permission
    /// (<see cref="PermissionKind.Microphone"/>) asked for before: the recorder asks nothing.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static AudioRecorder UseAudioRecorder()
    {
        var window = UseWindow();
        var recorder = new AudioRecorder();
        OnCleanup(recorder.Dispose);
        window.WhenOpened(_ => recorder.Attach(window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return recorder;
    }

    /// <summary>
    /// A recorder of video for the block (<see cref="VideoRecorder"/>): <c>var camera = UseCamera(); var recorder =
    /// UseVideoRecorder(); Button(text: () =&gt; recorder.IsRecording ? "Stop" : "Record", onClick: () =&gt; { if
    /// (recorder.IsRecording) _ = recorder.StopAsync(); else recorder.Start(path, camera.Video, microphone: true); })</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, a recording going on is finished, which the app's end waits
    /// for. It comes to life when the window opens, and asks for no permission: the app asks before.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static VideoRecorder UseVideoRecorder()
    {
        var window = UseWindow();
        var recorder = new VideoRecorder();
        OnCleanup(recorder.Dispose);
        window.WhenOpened(_ => recorder.Attach(window.Application ?? throw new InvalidOperationException("An open window has an application.")));
        return recorder;
    }

    /// <summary>
    /// What reads text aloud for the block (<see cref="Speaker"/>): <c>var speaker = UseSpeaker(); Button("Read", onClick:
    /// () =&gt; speaker.Speak(article))</c>.
    /// </summary>
    /// <remarks>It belongs to the block: when what the block built goes, it falls silent. It comes to life when the window opens.</remarks>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static Speaker UseSpeaker()
    {
        var window = UseWindow();
        var speaker = new Speaker();
        OnCleanup(speaker.Dispose);
        window.WhenOpened(_ => speaker.Attach(window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return speaker;
    }
}
