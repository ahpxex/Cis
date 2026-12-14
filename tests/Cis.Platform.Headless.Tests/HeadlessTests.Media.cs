using Cis.Graphics;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static (HeadlessPlatform Platform, HeadlessMedia Media) LaunchWithMedia(HeadlessOptions? options = null)
    {
        var platform = new HeadlessPlatform(options ?? new HeadlessOptions());
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        return (platform, platform.Media!);
    }

    private static string TempFile(string extension)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-media-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, [0]);
        return path;
    }

    [Fact]
    public void A_player_opens_in_posted_work_plays_as_the_clock_advances_and_ends_when_due()
    {
        var (platform, media) = LaunchWithMedia();
        var file = TempFile(".mp4");
        try
        {
            var player = media.CreatePlayer();
            Assert.Same(player, Assert.Single(media.Players));
            var changes = 0;
            player.Changed += () => changes++;
            Assert.Equal(MediaState.Idle, player.State);

            player.Open(new Uri(file));
            Assert.Equal(MediaState.Loading, player.State);
            Assert.Null(player.Duration);
            platform.RunPending();
            Assert.Equal(MediaState.Ready, player.State);
            Assert.Equal(TimeSpan.FromSeconds(2), player.Duration);
            Assert.Equal((160, 90), player.VideoSize);
            Assert.Equal(1, changes);

            // The first picture is brought in before playing, by the player itself.
            Assert.True(player.Video.HasFrame);
            Assert.False(player.UpdateVideo());
            var frame = player.Video.Acquire()!;
            var first = HeadlessMediaPlayer.PictureColor(0);
            Assert.Equal(Color.FromRgb(first.R, first.G, first.B), frame.GetPixel(159, 89));

            player.Rate = 2;
            player.Play();
            Assert.Equal(MediaState.Playing, player.State);
            platform.AdvanceTime(TimeSpan.FromMilliseconds(500));
            Assert.Equal(TimeSpan.FromSeconds(1), player.Position);
            Assert.True(player.UpdateVideo());
            Assert.Equal(TimeSpan.FromSeconds(1), player.Video.Acquire()!.Timestamp);

            player.Pause();
            platform.AdvanceTime(TimeSpan.FromSeconds(5));
            Assert.Equal(MediaState.Paused, player.State);
            Assert.Equal(TimeSpan.FromSeconds(1), player.Position);

            player.Play();
            platform.AdvanceTime(TimeSpan.FromMilliseconds(499));
            Assert.Equal(MediaState.Playing, player.State);
            platform.AdvanceTime(TimeSpan.FromMilliseconds(1));
            Assert.Equal(MediaState.Ended, player.State);
            Assert.Equal(TimeSpan.FromSeconds(2), player.Position);

            // Playing again starts over.
            player.Play();
            Assert.Equal(TimeSpan.Zero, player.Position);
            platform.RunPending();
            Assert.True(changes >= 5, $"Changed was raised {changes} times.");
            player.Dispose();
            Assert.Empty(media.Players);
            Assert.False(player.Video.HasFrame);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_seek_moves_the_position_at_once_and_is_told_when_it_finishes()
    {
        var (platform, media) = LaunchWithMedia(new HeadlessOptions
        {
            MediaSources = new Dictionary<Uri, HeadlessMediaSource> { [new Uri("https://example.com/talk.mp4")] = new(TimeSpan.FromMinutes(3), 640, 360) },
        });
        var player = media.CreatePlayer();
        player.Open(new Uri("https://example.com/talk.mp4"));
        platform.RunPending();
        Assert.Equal(TimeSpan.FromMinutes(3), player.Duration);
        var changes = 0;
        player.Changed += () => changes++;
        player.Seek(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(1), player.Position);
        Assert.Equal(0, changes);
        platform.RunPending();
        Assert.Equal(1, changes);
        // Paused, the picture where it landed is brought in by the player.
        Assert.Equal(TimeSpan.FromMinutes(1), player.Video.Acquire()!.Timestamp);
        player.Seek(TimeSpan.FromHours(1));
        Assert.Equal(TimeSpan.FromMinutes(3), player.Position);
        player.Seek(TimeSpan.FromSeconds(-4));
        Assert.Equal(TimeSpan.Zero, player.Position);
    }

    [Fact]
    public void Played_while_loading_a_player_plays_once_ready_unless_paused_meanwhile()
    {
        var (platform, media) = LaunchWithMedia();
        var file = TempFile(".mp4");
        try
        {
            var player = media.CreatePlayer();
            player.Open(new Uri(file));
            player.Play();
            Assert.Equal(MediaState.Loading, player.State);
            platform.RunPending();
            Assert.Equal(MediaState.Playing, player.State);

            player.Open(new Uri(file));
            player.Play();
            player.Pause();
            platform.RunPending();
            Assert.Equal(MediaState.Ready, player.State);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_looping_player_starts_over_instead_of_ending()
    {
        var (platform, media) = LaunchWithMedia();
        var file = TempFile(".mov");
        try
        {
            var player = media.CreatePlayer();
            player.IsLooping = true;
            player.Open(new Uri(file));
            platform.RunPending();
            player.Play();
            platform.AdvanceTime(TimeSpan.FromSeconds(2.5));
            Assert.Equal(MediaState.Playing, player.State);
            Assert.Equal(TimeSpan.FromSeconds(0.5), player.Position);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Sources_that_cannot_be_opened_fail_with_a_reason_and_a_player_can_be_made_to_fail()
    {
        var (platform, media) = LaunchWithMedia();
        var player = media.CreatePlayer();
        Assert.Throws<ArgumentException>(() => player.Open(new Uri("http://example.com/plain.mp4")));
        Assert.Throws<ArgumentException>(() => player.Open(new Uri("ftp://example.com/a.mp4")));

        player.Open(new Uri(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cis-no-such-file.mp4")));
        platform.RunPending();
        Assert.Equal(MediaState.Failed, player.State);
        Assert.Equal("The file doesn't exist.", player.Error);
        player.Play();
        Assert.Equal(MediaState.Failed, player.State);
        Assert.False(player.UpdateVideo());

        player.Open(new Uri("https://example.com/offline.mp4"));
        platform.RunPending();
        Assert.Contains("offline", player.Error, StringComparison.Ordinal);

        var file = TempFile(".mp4");
        try
        {
            player.Open(new Uri(file));
            platform.RunPending();
            Assert.Null(player.Error);
            player.Play();
            var headless = Assert.Single(media.Players);
            headless.Fail("The decoder gave up.");
            Assert.Equal(MediaState.Failed, player.State);
            Assert.Equal("The decoder gave up.", player.Error);
            player.Close();
            Assert.Equal(MediaState.Idle, player.State);
            Assert.Null(player.Source);
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => player.Volume = 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => player.Rate = 0);
    }

    [Fact]
    public void A_camera_starts_only_with_the_users_permission_and_shows_the_pictures_it_takes()
    {
        var (platform, media) = LaunchWithMedia();
        var surface = new VideoSurface();
        Assert.Equal("Headless Camera", Assert.Single(media.Cameras).Name);
        // Never asked: no prompt, a clear failure.
        var refused = Assert.Throws<UnauthorizedAccessException>(() => media.StartCamera(surface));
        Assert.Contains("NotDetermined", refused.Message, StringComparison.Ordinal);
        Assert.Empty(platform.Permissions!.Prompts);

        platform.Permissions.SetStatus(PermissionKind.Camera, PermissionStatus.Granted);
        var session = media.StartCamera(surface);
        Assert.True(session.IsRunning);
        var camera = Assert.Single(media.CameraSessions);
        Assert.True(camera.Deliver(2, 1, [10, 20, 30, 255, 40, 50, 60, 255]));
        Assert.Equal(Color.FromRgb(30, 20, 10), surface.Acquire()!.GetPixel(0, 0));

        var stopped = 0;
        session.Stopped += () => stopped++;
        camera.Fail("The camera was unplugged.");
        Assert.False(session.IsRunning);
        Assert.False(camera.Deliver(2, 1, [0, 0, 0, 255, 0, 0, 0, 255]));
        platform.RunPending();
        Assert.Equal(1, stopped);
        Assert.Equal("The camera was unplugged.", session.Error);
        Assert.Empty(media.CameraSessions);

        session = media.StartCamera(surface, media.Cameras[0]);
        session.Dispose();
        Assert.False(session.IsRunning);
        Assert.Throws<InvalidOperationException>(() => media.StartCamera(surface, new CameraDevice("other", "Other", true)));
    }

    [Fact]
    public void A_recording_needs_the_microphone_writes_its_file_when_stopped_and_leaves_pauses_out()
    {
        var (platform, media) = LaunchWithMedia(new HeadlessOptions
        {
            PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.Microphone] = PermissionStatus.Denied },
        });
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-recording-{Guid.NewGuid():N}.m4a");
        var recorder = media.CreateAudioRecorder();
        Assert.Throws<UnauthorizedAccessException>(() => recorder.Start(path));
        Assert.Equal(AudioLevel.Silence, recorder.Level);
        platform.Permissions!.SetStatus(PermissionKind.Microphone, PermissionStatus.Granted);
        try
        {
            recorder.Start(path);
            Assert.Equal(RecorderState.Recording, recorder.State);
            Assert.Throws<InvalidOperationException>(() => recorder.Start(path));
            var headless = Assert.Single(media.Recorders);
            headless.SetLevel(new AudioLevel(-12, -3));
            Assert.Equal(new AudioLevel(-12, -3), recorder.Level);
            platform.AdvanceTime(TimeSpan.FromSeconds(2));
            recorder.Pause();
            platform.AdvanceTime(TimeSpan.FromSeconds(10));
            Assert.Equal(AudioLevel.Silence, recorder.Level);
            recorder.Resume();
            platform.AdvanceTime(TimeSpan.FromSeconds(1));
            recorder.Stop();
            Assert.Equal(RecorderState.Stopped, recorder.State);
            Assert.Equal(TimeSpan.FromSeconds(3), recorder.Duration);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal("ftypM4A ", System.Text.Encoding.ASCII.GetString(bytes, 4, 8));

            recorder.Start(path);
            var changes = 0;
            recorder.Changed += () => changes++;
            headless.Fail("The microphone went away.");
            Assert.False(File.Exists(path));
            platform.RunPending();
            Assert.Equal(1, changes);
            Assert.Equal("The microphone went away.", recorder.Error);
            recorder.Dispose();
            Assert.Empty(media.Recorders);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
