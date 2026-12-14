using System.Globalization;
using Cis.Graphics;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Plays the gallery's clip (<c>sample.mp4</c>: 3 s of 320×180 H.264, no audio track, muted besides) through
    /// AVFoundation into a video surface, as a view drawing it would: the first picture comes in before it plays, the
    /// pictures follow as frames pull them, a seek lands, the end is told; a file that isn't media fails with the
    /// system's reason. Nothing records or asks for a permission.
    /// </summary>
    private async Task Media()
    {
        Step("media playback");
        var media = _platform!.Media;
        Check(media is not null, "the platform has media");
        if (media is null) return;
        using var player = media.CreatePlayer();
        player.IsMuted = true;
        player.Volume = 0;
        var changes = 0;
        player.Changed += () => changes++;
        var limit = TimeSpan.FromSeconds(10 * WaitScale);

        player.Open(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "sample.mp4")));
        Check(player.State == MediaState.Loading && player.Source is not null, $"opening, the player loads: {player.State}");
        await WithinTime(limit, () => player.State is not MediaState.Loading);
        Check(player.State == MediaState.Ready, $"the clip opens ready: {Describe(player)}");
        Check(player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 3) < 0.05, $"it lasts three seconds: {player.Duration}");
        Check(player.VideoSize == (320, 180), $"its pictures are 320×180: {player.VideoSize}");
        Check(changes > 0, "the app was told the player became ready");

        // Before it plays, the first picture is brought in by the player itself.
        Check(await WithinTime(limit, () => player.Video.HasFrame), $"the first picture comes before it plays: {Describe(player)}");
        if (player.Video.Acquire() is { } first)
        {
            // The clip's first frame: a dark background, the blue circle at the right (as SampleVideo draws it).
            var background = first.GetPixel(4, 4);
            var circle = first.GetPixel(230, 80);
            Check(first.Width == 320 && first.Height == 180, $"the picture is the clip's size: {first.Width}×{first.Height}");
            Check(background is { IsOpaque: true, R: < 0.3f, G: < 0.3f, B: < 0.35f }, $"the background is dark: {background}");
            Check(circle.IsOpaque && circle.B > 0.7f && circle.B > circle.R + 0.25f, $"the circle is blue: {circle}");
            ReleaseFrame(first);
        }

        player.Play();
        Check(player.State == MediaState.Playing, $"playing: {player.State}");
        var version = player.Video.Version;
        // As a view drawing the video does: each frame brings the surface up to the picture due.
        Check(await WithinTime(limit, () =>
        {
            player.UpdateVideo();
            return player.Video.Version >= version + 10;
        }), $"pictures follow as it plays: {player.Video.Version - version} came, {Describe(player)}");
        Check(player.Position > TimeSpan.Zero, $"the position advances: {player.Position}");

        player.Pause();
        var paused = player.Position;
        await Frames(10);
        Check(player.State == MediaState.Paused && player.Position == paused, $"paused, it stays where it was: {player.Position}, paused at {paused}");

        changes = 0;
        player.Seek(TimeSpan.FromSeconds(2.5));
        Check(await WithinTime(limit, () => changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05),
            $"a seek lands where it was asked: {player.Position}, {Describe(player)}");
        // Paused, the picture there is brought in: the bar along the bottom is long by then.
        Check(await WithinTime(limit, () => player.Video.Acquire() is { } frame && Release(frame, frame.Timestamp.TotalSeconds > 2.4)),
            $"the picture at the seek comes while paused: {Describe(player)}");

        player.Play();
        Check(await WithinTime(limit, () =>
        {
            player.UpdateVideo();
            return player.State != MediaState.Playing;
        }), $"it plays to the end: {Describe(player)}");
        Check(player.State == MediaState.Ended && player.Duration is { } end && Math.Abs((player.Position - end).TotalSeconds) < 0.05,
            $"ended at the end: {Describe(player)}");

        var notMedia = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}.mp4");
        await File.WriteAllTextAsync(notMedia, "not a movie");
        try
        {
            player.Open(new Uri(notMedia));
            Check(!player.Video.HasFrame, "opening another clears the picture");
            await WithinTime(limit, () => player.State is not MediaState.Loading);
            Check(player.State == MediaState.Failed && !string.IsNullOrEmpty(player.Error), $"a file that isn't media fails, with the system's reason: {Describe(player)}");
        }
        finally
        {
            File.Delete(notMedia);
        }

        player.Close();
        Check(player.State == MediaState.Idle && player.Source is null, $"closed, it is idle: {player.State}");
    }

    private static double WaitScale =>
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && scale >= 1 ? scale : 1;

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
