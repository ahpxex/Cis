namespace Cis.UI;

// Playing media in a block.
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
}
