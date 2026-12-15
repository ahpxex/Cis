using System.Globalization;
using Cis.Graphics;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Plays the gallery's clip (<c>sample.mp4</c>: 3 s of 320×180 H.264, no audio track, muted besides) through
    /// AVFoundation into a video surface, as a view drawing it would: the first picture comes in before it plays, the
    /// pictures follow as frames pull them, a seek lands, the end is told; a file that isn't media fails with the
    /// system's reason; a system sound, sound alone, plays muted to its end without a picture. Nothing records or asks
    /// for a permission.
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

        // A quarter of the speed: the three seconds last twelve, so that a machine busy enough to give the script few
        // frames still sees pictures come and pauses before the end.
        player.Rate = 0.25f;
        player.Play();
        Check(player.State == MediaState.Playing, $"playing: {player.State}");
        var version = player.Video.Version;
        // As a view drawing the video does: each frame brings the surface up to the picture due.
        Check(await WithinTime(limit, () =>
        {
            player.UpdateVideo();
            return player.Video.Version >= version + 3;
        }), $"pictures follow as it plays: {player.Video.Version - version} came, {Describe(player)}");
        Check(player.State == MediaState.Playing, $"still playing at a quarter of the speed: {Describe(player)}");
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
        player.Open(new Uri(notMedia));
        await WithinTime(limit, () => player.State is not MediaState.Loading);
        Check(player.State == MediaState.Failed && player.Error == $"There's no file at {notMedia}.", $"a file that isn't there fails, saying so: {Describe(player)}");

        // Sound alone, still muted: one of the system's own sounds (read, never changed), which has no pictures.
        const string Sound = "/System/Library/Sounds/Tink.aiff";
        if (File.Exists(Sound))
        {
            player.Open(new Uri(Sound));
            await WithinTime(limit, () => player.State is not MediaState.Loading);
            Check(player.State == MediaState.Ready && player.VideoSize is null && player.Duration > TimeSpan.Zero,
                $"a sound opens ready, without pictures: {Describe(player)}");
            player.Play();
            Check(await WithinTime(limit, () =>
            {
                player.UpdateVideo();
                return player.State != MediaState.Playing;
            }), $"the sound plays to its end: {Describe(player)}");
            Check(player.State == MediaState.Ended && !player.Video.HasFrame, $"the sound ended, with no picture: {Describe(player)}");
        }
        else
        {
            NotChecked($"playing sound alone: {Sound} isn't on this system");
        }

        player.Close();
        Check(player.State == MediaState.Idle && player.Source is null, $"closed, it is idle: {player.State}");

        Cameras((MacMedia)media);
        Recorder((MacMedia)media);
    }

    /// <summary>
    /// A recorder doesn't record the microphone the user hasn't allowed, whatever the system would say: the status read
    /// is forced, so nothing records and nothing asks, and no file is made.
    /// </summary>
    private void Recorder(MacMedia media)
    {
        Step("recorder without permission");
        var system = MacPermissions.Read(PermissionKind.Microphone);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}.m4a");
        using var recorder = media.CreateAudioRecorder();
        try
        {
            foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
            {
                media.ReadPermission = _ => status;
                try
                {
                    recorder.Start(path);
                    Check(false, $"a microphone {status} doesn't record");
                    recorder.Stop();
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        finally
        {
            media.ReadPermission = MacPermissions.Read;
            File.Delete(path);
        }
        Check(recorder.State == RecorderState.Stopped && recorder.Path is null && recorder.Level == AudioLevel.Silence,
            $"it stays stopped, silent and without a file: {recorder.State}, {recorder.Path}");
        Check(MacPermissions.Read(PermissionKind.Microphone) == system, $"nothing was asked: the microphone's permission reads {system} as before");
    }

    /// <summary>
    /// The cameras are listed, and one the user hasn't allowed doesn't start, whatever the system would say: the status
    /// read is forced, so that no camera turns on and nothing asks, and the system's own status stays as it was.
    /// </summary>
    private void Cameras(MacMedia media)
    {
        Step("cameras without permission");
        var system = MacPermissions.Read(PermissionKind.Camera);
        var cameras = media.Cameras;
        Check(cameras.Select(camera => camera.Id).Distinct().Count() == cameras.Count, $"each camera listed once: {string.Join(", ", cameras)}");
        var surface = new VideoSurface();
        try
        {
            foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
            {
                media.ReadPermission = _ => status;
                try
                {
                    using var session = media.StartCamera(surface);
                    Check(false, $"a camera {status} doesn't start");
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        finally
        {
            media.ReadPermission = MacPermissions.Read;
        }
        Check(!surface.HasFrame, "no picture came");
        Check(MacPermissions.Read(PermissionKind.Camera) == system, $"nothing was asked: the camera's permission reads {system} as before");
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
