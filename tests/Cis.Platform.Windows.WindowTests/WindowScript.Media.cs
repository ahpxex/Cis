using System.Globalization;
using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Media through Media Foundation: the gallery's clip (<c>sample.mp4</c>: 3 s of 320×180 H.264, no audio track, muted
/// besides) plays into a video surface as a view drawing it would, on the video device and again in software; a file
/// that isn't media fails with the system's reason; a system sound plays muted to its end without a picture. A camera
/// session and a recording are checked on files read as the device would be (nothing turns a camera or microphone on),
/// and refused while the permission read is forced to anything but granted. Nothing asks for a permission or changes
/// one.
/// </summary>
internal sealed partial class WindowScript
{
    private static readonly TimeSpan s_mediaPatience = TimeSpan.FromSeconds(10 * WaitScale);

    private static string SampleClip => System.IO.Path.Combine(AppContext.BaseDirectory, "sample.mp4");

    private async Task Media()
    {
        Step("media playback");
        if (_platform!.Media is not WinMedia media)
        {
            Fail("the platform has media");
            return;
        }
        await Playback(media, "on the video device");
        media.UsesVideoDevice = false;
        try
        {
            await Playback(media, "in software");
        }
        finally
        {
            media.UsesVideoDevice = true;
        }
        await OtherMedia(media);
        await CameraSession(media);
        await Recording(media);
        Cameras(media);
        Recorder(media);
    }

    private async Task Playback(WinMedia media, string how)
    {
        Step($"media playback {how}");
        using var player = media.CreatePlayer();
        player.IsMuted = true;
        player.Volume = 0;
        var changes = 0;
        player.Changed += () => changes++;

        player.Open(new Uri(SampleClip));
        Check(player.State == MediaState.Loading && player.Source is not null, $"opening, the player loads: {player.State}");
        await Until(() => player.State is not MediaState.Loading, s_mediaPatience);
        Check(player.State == MediaState.Ready, $"the clip opens ready: {Describe(player)}");
        Check(player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 3) < 0.05, $"it lasts three seconds: {player.Duration}");
        Check(player.VideoSize == (320, 180), $"its pictures are 320×180: {player.VideoSize}");
        await Until(() => changes > 0, s_mediaPatience);
        Check(changes > 0, "the app was told the player became ready");

        // Before it plays, the first picture is brought in by the player itself.
        await Until(() => player.Video.HasFrame, s_mediaPatience);
        Check(player.Video.HasFrame, $"the first picture comes before it plays: {Describe(player)}");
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
        await Until(() =>
        {
            player.UpdateVideo();
            return player.Video.Version >= version + 3;
        }, s_mediaPatience);
        Check(player.Video.Version >= version + 3, $"pictures follow as it plays: {player.Video.Version - version} came, {Describe(player)}");
        Check(player.State == MediaState.Playing, $"still playing at a quarter of the speed: {Describe(player)}");
        Check(player.Position > TimeSpan.Zero, $"the position advances: {player.Position}");

        player.Pause();
        var paused = player.Position;
        await Frames(10);
        Check(player.State == MediaState.Paused && player.Position == paused, $"paused, it stays where it was: {player.Position}, paused at {paused}");

        changes = 0;
        player.Seek(TimeSpan.FromSeconds(2.5));
        await Until(() => changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05, s_mediaPatience);
        Check(changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05, $"a seek lands where it was asked: {player.Position}, {Describe(player)}");
        // Paused, the picture there is brought in: the bar along the bottom is long by then.
        var seekPicture = false;
        await Until(() => seekPicture = player.Video.Acquire() is { } frame && Release(frame, frame.Timestamp.TotalSeconds > 2.4), s_mediaPatience);
        Check(seekPicture, $"the picture at the seek comes while paused: {Describe(player)}");

        player.Play();
        await Until(() =>
        {
            player.UpdateVideo();
            return player.State != MediaState.Playing;
        }, s_mediaPatience);
        Check(player.State == MediaState.Ended && player.Duration is { } end && Math.Abs((player.Position - end).TotalSeconds) < 0.05,
            $"it plays to the end, and ends there: {Describe(player)}");

        player.Close();
        Check(player.State == MediaState.Idle && player.Source is null && !player.Video.HasFrame, $"closed, it is idle, without a picture: {player.State}");
    }

    private async Task OtherMedia(WinMedia media)
    {
        Step("media that isn't a clip");
        using var player = media.CreatePlayer();
        player.IsMuted = true;
        var notMedia = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}.mp4");
        await File.WriteAllTextAsync(notMedia, "not a movie");
        try
        {
            player.Open(new Uri(notMedia));
            await Until(() => player.State is not MediaState.Loading, s_mediaPatience);
            Check(player.State == MediaState.Failed && !string.IsNullOrEmpty(player.Error), $"a file that isn't media fails, with the system's reason: {Describe(player)}");
        }
        finally
        {
            File.Delete(notMedia);
        }
        player.Open(new Uri(notMedia));
        await Until(() => player.State is not MediaState.Loading, s_mediaPatience);
        Check(player.State == MediaState.Failed && player.Error == $"There's no file at {notMedia}.", $"a file that isn't there fails, saying so: {Describe(player)}");

        // Sound alone, still muted: one of the system's own sounds (read, never changed), which has no pictures.
        var sound = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Ding.wav");
        if (File.Exists(sound))
        {
            player.Open(new Uri(sound));
            await Until(() => player.State is not MediaState.Loading, s_mediaPatience);
            if (player.State == MediaState.Failed && player.Error?.StartsWith("There's nothing to play the sound through", StringComparison.Ordinal) == true)
            {
                // A machine without any audio output (a virtual machine's, a CI runner's): the engine can't load sound.
                NotChecked($"playing sound alone: {player.Error}");
                return;
            }
            Check(player.State == MediaState.Ready && player.VideoSize is null && player.Duration > TimeSpan.Zero,
                $"a sound opens ready, without pictures: {Describe(player)}");
            player.Play();
            await Until(() =>
            {
                player.UpdateVideo();
                return player.State != MediaState.Playing;
            }, s_mediaPatience);
            Check(player.State == MediaState.Ended && !player.Video.HasFrame, $"the sound plays to its end, with no picture: {Describe(player)}");
        }
        else
        {
            NotChecked($"playing sound alone: {sound} isn't on this system");
        }
    }

    /// <summary>
    /// A camera session, its device replaced by a reader of the clip (which reads as fast as it decodes, as a camera
    /// gives its pictures as it takes them): the pictures come into the surface, converted to BGRA, and the stream's end
    /// stops the session as a camera unplugged would, telling the app why; disposing one stops its writes at once.
    /// </summary>
    private async Task CameraSession(WinMedia media)
    {
        Step("camera session (of a file)");
        var camera = new CameraDevice("cis-window-tests", "The gallery's clip", IsExternal: true);
        media.OpenCameraReader = OpenClip;
        try
        {
            var surface = new VideoSurface();
            using var session = media.StartCamera(surface, camera);
            var stopped = 0;
            session.Stopped += () => stopped++;
            Check(session.Camera == camera && session.Target == surface, "the session shows the camera asked in the surface given");
            await Until(() => stopped > 0, s_mediaPatience);
            Check(surface.Acquire() is { } frame && Release(frame, frame.Width == 320 && frame.Height == 180 && frame.GetPixel(4, 4).IsOpaque),
                "its pictures came, the clip's size and opaque");
            Check(stopped == 1 && !session.IsRunning && !string.IsNullOrEmpty(session.Error), $"the stream's end stops it, telling why: {stopped}, {session.Error}");

            var second = new VideoSurface();
            var disposed = media.StartCamera(second, camera);
            await Until(() => second.HasFrame, s_mediaPatience);
            disposed.Dispose();
            var version = second.Version;
            await Frames(5);
            Check(second.HasFrame && second.Version == version && !disposed.IsRunning, $"disposed, it writes no more: {version} then {second.Version}");
        }
        finally
        {
            media.OpenCameraReader = null;
        }
    }

    /// <summary>
    /// A recording, the microphone replaced by a reader of a system sound (stereo or not, at its own rate: the reader
    /// converts it to 16-bit mono at 44.1 kHz): it is encoded as it is read, measured, and its stream's end stops it as a
    /// microphone that went away would, removing its file and telling the app why.
    /// </summary>
    private async Task Recording(WinMedia media)
    {
        Step("recording (of a file)");
        var sound = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Ding.wav");
        if (!File.Exists(sound))
        {
            NotChecked($"recording: {sound} isn't on this system");
            return;
        }
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}.m4a");
        media.OpenMicrophoneReader = attributes => OpenFile(sound, attributes);
        try
        {
            using var recorder = media.CreateAudioRecorder();
            var changes = 0;
            recorder.Changed += () => changes++;
            recorder.Start(path);
            Check(recorder.State == RecorderState.Recording && recorder.Path == path, $"recording into the file: {recorder.State}, {recorder.Path}");
            await Until(() => changes > 0, s_mediaPatience);
            Check(changes == 1 && recorder.State == RecorderState.Stopped && !string.IsNullOrEmpty(recorder.Error),
                $"the stream's end stops it, telling why: {changes}, {recorder.State}, {recorder.Error}");
            Check(recorder.Duration > TimeSpan.FromSeconds(0.5), $"what it read was written: {recorder.Duration}");
            Check(!File.Exists(path), "the recording that failed was removed");
            Check(recorder.Level == AudioLevel.Silence, $"stopped, it is silent: {recorder.Level}");
        }
        finally
        {
            media.OpenMicrophoneReader = null;
            File.Delete(path);
        }
    }

    /// <summary>
    /// A recorder doesn't record the microphone the user hasn't allowed, whatever Settings say: the status read is
    /// forced, so nothing records, and no file is made.
    /// </summary>
    private void Recorder(WinMedia media)
    {
        Step("recorder without permission");
        var system = WinPermissions.Read(PermissionKind.Microphone);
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
            media.ReadPermission = WinPermissions.Read;
        }
        Check(!File.Exists(path), "no file was made");
        Check(recorder.State == RecorderState.Stopped && recorder.Path is null && recorder.Level == AudioLevel.Silence,
            $"it stays stopped, silent and without a file: {recorder.State}, {recorder.Path}");
        Check(WinPermissions.Read(PermissionKind.Microphone) == system, $"nothing changed: the microphone's permission reads {system} as before");
    }

    /// <summary>
    /// The cameras are listed, and one the user hasn't allowed doesn't start, whatever Settings say: the status read is
    /// forced, so that no camera turns on.
    /// </summary>
    private void Cameras(WinMedia media)
    {
        Step("cameras without permission");
        var system = WinPermissions.Read(PermissionKind.Camera);
        var cameras = media.Cameras;
        Check(cameras.Select(camera => camera.Id).Distinct().Count() == cameras.Count, $"each camera listed once: {string.Join(", ", cameras)}");
        Check(cameras.SkipWhile(camera => !camera.IsExternal).All(camera => camera.IsExternal), $"built-in cameras first: {string.Join(", ", cameras)}");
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
            media.ReadPermission = WinPermissions.Read;
        }
        Check(!surface.HasFrame, "no picture came");
        Check(WinPermissions.Read(PermissionKind.Camera) == system, $"nothing changed: the camera's permission reads {system} as before");
    }

    private static nint OpenClip(CameraDevice camera, nint attributes) => OpenFile(SampleClip, attributes);

    // A source reader of a file, with the attributes a session or recording gives it (its callback, its processing).
    private static unsafe nint OpenFile(string path, nint attributes)
    {
        IMFSourceReader* reader = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateSourceReaderFromURL(path, (IMFAttributes*)attributes, &reader), "MFCreateSourceReaderFromURL");
        return (nint)reader;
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
