namespace Cis.Platform.Headless.Tests;

// What plays as the system shows it, speech, gamepads, streams of sound and videos written.
public partial class HeadlessTests
{
    [Fact]
    public void What_plays_is_shown_and_the_system_asks_only_what_the_app_does()
    {
        var (platform, _) = LaunchWithMedia();
        var playing = platform.NowPlaying!;
        var asked = new List<MediaCommandRequest>();
        playing.CommandReceived += asked.Add;
        Assert.Throws<InvalidOperationException>(() => playing.Press(MediaCommands.Pause));

        playing.Commands = MediaCommands.Play | MediaCommands.Pause | MediaCommands.Seek;
        playing.Show(new NowPlayingInfo { Title = "Prelude", Duration = TimeSpan.FromSeconds(60), Position = TimeSpan.FromSeconds(10), State = NowPlayingState.Playing });
        platform.AdvanceTime(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(15), playing.Position);

        // Asked in posted work; a key that does both asks for the one that turns it around; a seek stays within the length.
        playing.Press(MediaCommands.Pause);
        Assert.Empty(asked);
        platform.RunPending();
        playing.PressPlayPause();
        playing.Press(MediaCommands.Seek, TimeSpan.FromSeconds(90));
        Assert.Throws<InvalidOperationException>(() => playing.Press(MediaCommands.Next));
        platform.RunPending();
        Assert.Equal([new(MediaCommands.Pause), new(MediaCommands.Pause), new(MediaCommands.Seek, TimeSpan.FromSeconds(60))], asked);

        // Other commands leave the position where it got to.
        playing.Commands |= MediaCommands.Next;
        Assert.Equal(TimeSpan.FromSeconds(15), playing.Shown!.Position);
        Assert.Equal(playing.Commands, playing.Offered);

        asked.Clear();
        playing.Press(MediaCommands.Next);
        playing.Show(null);
        platform.RunPending();
        Assert.Empty(asked);
        Assert.Equal(MediaCommands.None, playing.Offered);
        Assert.Throws<ArgumentException>(() => playing.Show(new NowPlayingInfo { Title = "x", Position = TimeSpan.FromSeconds(-1) }));
    }

    [Fact]
    public async Task A_text_is_read_a_word_at_a_time_as_the_clock_advances()
    {
        var (platform, _) = LaunchWithMedia();
        var speech = platform.Speech!;
        var speaker = speech.CreateSpeaker();
        var words = new List<SpokenWord?>();
        speaker.Changed += () => words.Add(speaker.Word);
        speaker.Speak("One  two three", new SpeechOptions { Rate = 2 });
        Assert.Equal(SpeechState.Speaking, speaker.State);
        platform.AdvanceTime(HeadlessSpeech.WordTime);
        Assert.Equal([new(0, 3), new(5, 3), new(9, 5)], words);

        speaker.Pause();
        platform.AdvanceTime(TimeSpan.FromSeconds(5));
        Assert.Equal(SpeechState.Paused, speaker.State);
        speaker.Resume();
        platform.AdvanceTime(HeadlessSpeech.WordTime);
        Assert.Equal(SpeechState.Idle, speaker.State);
        Assert.Null(speaker.Word);
        Assert.Null(platform.NextTimerDue);

        speaker.Speak("Again");
        speech.Speakers[0].Fail("The voice was removed.");
        Assert.Equal(SpeechState.Idle, speaker.State);
        Assert.Equal("The voice was removed.", speaker.Error);
        speaker.Dispose();
        Assert.Empty(speech.Speakers);

        var audio = await speech.SynthesizeAsync("One two", cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(2 * HeadlessSpeech.WordTime, audio.Duration);
    }

    [Fact]
    public void A_gamepads_presses_reach_the_app_in_order_and_a_sticks_steps_only_where_it_got_to()
    {
        var (platform, _) = LaunchWithMedia();
        var gamepads = platform.Gamepads!;
        var told = new List<bool>();
        gamepads.ConnectionChanged += pad => told.Add(pad.IsConnected);
        var held = gamepads.Connect("Pad");
        var pad = Assert.Single(gamepads.Connected);
        Assert.Equal("Pad", pad.Name);
        var states = new List<GamepadState>();
        pad.Changed += () => states.Add(pad.State);

        held.Press(GamepadButtons.South);
        held.Release(GamepadButtons.South);
        Assert.Equal(default, pad.State);
        for (var i = 1; i <= 10; i++) held.Move(new Point(i / 10f, 0));
        platform.RunPending();
        Assert.Equal([GamepadButtons.South, 0], states.Select(state => state.Buttons));
        Assert.Equal(new Point(1, 0), pad.State.LeftStick);

        pad.Rumble(0.25f, 1, TimeSpan.FromMilliseconds(200));
        Assert.Equal((0.25f, 1f, TimeSpan.FromMilliseconds(200)), held.LastRumble);
        Assert.Throws<ArgumentOutOfRangeException>(() => pad.Rumble(2, 0, TimeSpan.Zero));

        held.Disconnect();
        Assert.Equal([true, false], told);
        Assert.Empty(gamepads.Connected);
        Assert.Equal(default, pad.State);
        Assert.Equal(3, states.Count);
    }

    [Fact]
    public void A_stream_asks_for_sound_only_while_it_plays_and_stops_when_its_device_goes()
    {
        var headphones = new AudioOutputDevice("headphones", "Headphones", false);
        var speakers = new AudioOutputDevice("speakers", "Speakers", true);
        var (platform, media) = LaunchWithMedia(new HeadlessOptions { AudioOutputs = [speakers, headphones] });
        var changes = 0;
        media.AudioOutputsChanged += () => changes++;
        var output = media.OpenAudioOutput(new AudioFormat(48000, 1), static samples => samples.Fill(0.5f), headphones);
        var stream = Assert.Single(media.OpenAudioOutputs);
        Assert.Throws<InvalidOperationException>(() => stream.Pull(480));
        output.Start();
        Assert.All(stream.Pull(480), static sample => Assert.Equal(0.5f, sample));
        Assert.Equal(TimeSpan.FromMilliseconds(10), output.Filled);

        var stops = 0;
        output.Stopped += () => stops++;
        media.SetAudioOutputs(speakers);
        platform.RunPending();
        Assert.Equal((1, 1), (changes, stops));
        Assert.False(output.IsPlaying);
        Assert.Contains("Headphones", output.Error, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => media.OpenAudioOutput(AudioFormat.Default, static _ => { }, headphones));
        output.Dispose();
        Assert.Empty(media.OpenAudioOutputs);
    }

    [Fact]
    public void A_microphone_stream_needs_the_permission_and_asks_nothing()
    {
        var (platform, media) = LaunchWithMedia();
        Assert.Throws<UnauthorizedAccessException>(() => media.OpenMicrophone(AudioFormat.Default, static (_, _) => { }));
        Assert.Empty(platform.Permissions!.Asking);
        platform.Permissions.SetStatus(PermissionKind.Microphone, PermissionStatus.Granted);
        var times = new List<TimeSpan>();
        var input = media.OpenMicrophone(new AudioFormat(8000, 1), (samples, time) => times.Add(time));
        var microphone = Assert.Single(media.Microphones);
        Assert.True(microphone.Hear(new float[800]));
        Assert.True(microphone.Hear(new float[800]));
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromMilliseconds(100)], times);
        input.Dispose();
        Assert.False(microphone.Hear(new float[800]));
        Assert.Empty(media.Microphones);
    }

    [Fact]
    public void A_video_is_a_file_once_finished_and_none_otherwise()
    {
        var (_, media) = LaunchWithMedia();
        var path = TempFile(".mp4");
        try
        {
            var options = new VideoWriterOptions { Width = 33, Height = 20, Audio = new AudioFormat(48000, 1) };
            var pixels = new byte[33 * 20 * 4];
            var writer = media.CreateVideoWriter(path, options);
            Assert.Equal((32, 20), (writer.Width, writer.Height));
            Assert.True(writer.WritePicture(pixels, 33 * 4, TimeSpan.Zero));
            Assert.False(writer.WritePicture(pixels, 33 * 4, TimeSpan.Zero));
            writer.WriteSound(new float[480]);
            Assert.Equal((1, 1), (writer.FramesWritten, writer.FramesDropped));
            Assert.True(writer.FinishAsync(TimeSpan.FromSeconds(1)).IsCompletedSuccessfully);
            writer.Dispose();
            Assert.True(File.Exists(path));
            Assert.Equal(TimeSpan.FromSeconds(1), media.VideoWriters[0].Length);

            media.CreateVideoWriter(path, options).Dispose();
            Assert.False(File.Exists(path));

            var failing = media.CreateVideoWriter(path, options);
            media.VideoWriters[^1].Fail("The disk is full.");
            Assert.Equal("The disk is full.", Assert.IsType<IOException>(failing.FinishAsync(TimeSpan.Zero).Exception!.InnerException).Message);
            Assert.False(File.Exists(path));
            Assert.Throws<ArgumentException>(() => media.CreateVideoWriter("clip.mp4", options));
            Assert.Throws<ArgumentException>(() => media.CreateVideoWriter(path, options with { Audio = new AudioFormat(8000, 1) }));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
