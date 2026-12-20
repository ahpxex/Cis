using Cis.Graphics;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// Media through the platform the app runs on (<see cref="IPlatform.Media"/>, GStreamer), on its event loop: the
/// gallery's clip (<c>sample.mp4</c>: 3 s of 320×180 H.264, no audio track, muted besides) opens ready with its first
/// picture, plays into a video surface as a view drawing it would, pauses, seeks while paused bringing in the picture
/// there, and plays to its end; a file that isn't there fails, saying so. What each part does in detail is the unit
/// tests' (<c>MediaTests</c>, on a UI thread of their own); nothing turns a camera or microphone on.
/// </summary>
internal sealed partial class WindowScript
{
    private static readonly TimeSpan s_mediaPatience = TimeSpan.FromSeconds(10 * WaitScale);

    private static string SampleClip => System.IO.Path.Combine(AppContext.BaseDirectory, "sample.mp4");

    private async Task Media()
    {
        Step("media playback");
        if (_platform!.Media is not { } media)
        {
            if (Environment.GetEnvironmentVariable("CIS_REQUIRE_GSTREAMER") == "1") Fail("the platform has media (GStreamer)");
            else NotChecked("media playback: GStreamer isn't installed");
            return;
        }
        using var player = media.CreatePlayer();
        player.IsMuted = true;
        var changes = 0;
        player.Changed += () => changes++;

        player.Open(new Uri(SampleClip));
        Check(player.State == MediaState.Loading, $"opening, the player loads: {player.State}");
        await UntilMedia(() => player.State is not MediaState.Loading);
        Check(player.State == MediaState.Ready, $"the clip opens ready: {Describe(player)}");
        Check(player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 3) < 0.05, $"it lasts three seconds: {player.Duration}");
        Check(player.VideoSize == (320, 180), $"its pictures are 320×180: {player.VideoSize}");
        await UntilMedia(() => changes > 0 && player.Video.HasFrame);
        Check(changes > 0, "the app was told the player became ready");
        if (player.Video.Acquire() is { } first)
        {
            // The clip's first frame: a dark background, the blue circle at the right (as SampleVideo draws it).
            var background = first.GetPixel(4, 4);
            var circle = first.GetPixel(230, 80);
            Check(background is { IsOpaque: true, R: < 0.3f, G: < 0.3f, B: < 0.35f }, $"the background is dark: {background}");
            Check(circle.IsOpaque && circle.B > 0.7f && circle.B > circle.R + 0.25f, $"the circle is blue: {circle}");
            ReleaseFrame(first);
        }
        else
        {
            Fail("the first picture comes before it plays");
        }

        player.Rate = 0.5f;
        player.Play();
        var version = player.Video.Version;
        // As a view drawing the video does: each frame brings the surface up to the picture due.
        await UntilMedia(() =>
        {
            player.UpdateVideo();
            return player.Video.Version >= version + 3;
        });
        Check(player.Video.Version >= version + 3 && player.State == MediaState.Playing, $"pictures follow as it plays: {player.Video.Version - version} came, {Describe(player)}");

        player.Pause();
        var paused = player.Position;
        await Frames(5);
        Check(player.State == MediaState.Paused && player.Position == paused, $"paused, it stays where it was: {player.Position}, paused at {paused}");

        changes = 0;
        player.Seek(TimeSpan.FromSeconds(2.5));
        await UntilMedia(() => changes > 0 && player.Video.Acquire() is { } frame && Release(frame, frame.Timestamp.TotalSeconds > 2.4));
        Check(changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05, $"a seek lands where it was asked, its picture shown while paused: {Describe(player)}");

        player.Play();
        await UntilMedia(() =>
        {
            player.UpdateVideo();
            return player.State != MediaState.Playing;
        });
        Check(player.State == MediaState.Ended && player.Duration is { } end && Math.Abs((player.Position - end).TotalSeconds) < 0.05,
            $"it plays to the end, and ends there: {Describe(player)}");

        var missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}-missing.mp4");
        player.Open(new Uri(missing));
        await UntilMedia(() => player.State is not MediaState.Loading);
        Check(player.State == MediaState.Failed && player.Error == $"There's no file at {missing}.", $"a file that isn't there fails, saying so: {Describe(player)}");

        player.Close();
        Check(player.State == MediaState.Idle && player.Source is null && !player.Video.HasFrame, $"closed, it is idle, without a picture: {player.State}");
    }

    /// <summary>Completes once <paramref name="condition"/> holds, checked every few milliseconds, or after <see cref="s_mediaPatience"/>.</summary>
    private async Task UntilMedia(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < s_mediaPatience) await Delay(TimeSpan.FromMilliseconds(10));
        Volatile.Write(ref _progress, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private static string Describe(IMediaPlayer player) =>
        $"{player.State} at {player.Position} of {player.Duration}{(player.Error is { } error ? $" ({error})" : "")}";

    // A picture taken to look at, let go without a scene: no renderer holds it.
    private static void ReleaseFrame(VideoFrame frame)
    {
        var recycler = new Recycler();
        new DrawingContext(recycler).Release(frame);
        recycler.NextFrame();
    }

    private static bool Release(VideoFrame frame, bool result)
    {
        ReleaseFrame(frame);
        return result;
    }
}
