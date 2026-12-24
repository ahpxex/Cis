using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Text read aloud for a block (<see cref="Speaker"/>), and speech, gamepads and sound through the app.</summary>
public class SpeakerTests
{
    private static AppSession Launch(Action content, HeadlessOptions? options = null) =>
        AppSession.Launch(new Application(() => Window("Speaking", size: new Size(200, 120), content: () => content())),
            new AppSessionOptions { Platform = TestSystemFonts.With(options ?? new HeadlessOptions()) });

    [Fact]
    public void A_text_asked_before_the_window_opens_is_read_and_its_words_are_a_signal()
    {
        const string Text = "Read me aloud";
        Speaker? speaker = null;
        var shown = new Signal<bool>(true);
        using var ui = Launch(() => Show(() => shown.Value, () =>
        {
            speaker = UseSpeaker();
            speaker.Speak(Text);
            Label(() => speaker.Word.Value is { } word ? Text.Substring(word.Start, word.Length) : "-");
        }));
        ui.AdvanceTime(TimeSpan.Zero);
        Assert.True(speaker!.IsSpeaking);
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = "Read" }));
        ui.AdvanceTime(HeadlessSpeech.WordTime);
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = "me" }));
        speaker.Pause();
        Assert.Equal(SpeechState.Paused, speaker.State.Peek());
        speaker.Resume();
        ui.AdvanceTime(HeadlessSpeech.WordTime);
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = "aloud" }));
        ui.AdvanceTime(HeadlessSpeech.WordTime);
        Assert.Equal(SpeechState.Idle, speaker.State.Peek());

        // A voice that isn't there is an error, not an exception; the block going silences it.
        speaker.Speak(Text, new SpeechOptions { Voice = new SpeechVoice("none", "None", "en-US") });
        Assert.Contains("isn't installed", speaker.Error.Peek(), StringComparison.Ordinal);
        speaker.Speak(Text);
        Assert.Null(speaker.Error.Peek());
        shown.Value = false;
        ui.Frames();
        Assert.Empty(ui.Platform.Speech!.Speakers);
    }

    [Fact]
    public void Without_speech_a_speaker_says_so()
    {
        Speaker? speaker = null;
        using var ui = Launch(() => speaker = UseSpeaker(), new HeadlessOptions { HasSpeech = false });
        speaker!.Speak("Hello");
        Assert.Equal(SpeechState.Idle, speaker.State.Peek());
        Assert.NotNull(speaker.Error.Peek());
        Assert.False(ui.Application!.Speech.IsSupported);
        Assert.Empty(ui.Application.Speech.Voices);
        Assert.Throws<NotSupportedException>(() => { _ = ui.Application.Speech.SynthesizeAsync("Hello", cancellation: TestContext.Current.CancellationToken); });
    }

    [Fact]
    public void Speech_can_be_had_as_samples()
    {
        using var ui = Launch(() => { });
        var audio = ui.WaitFor(ui.Application!.Speech.SynthesizeAsync("One two", new SpeechOptions { Rate = 2 }, TestContext.Current.CancellationToken));
        Assert.Equal(HeadlessSpeech.WordTime.TotalSeconds, audio.Duration.TotalSeconds, 0.001);
    }

    [Fact]
    public void Gamepads_come_and_go_as_signals_and_their_presses_are_told()
    {
        var center = new Signal<GamepadCenter?>(null);
        using var ui = Launch(() => Label(() => center.Value?.Connected is [var pad, ..] ? $"{pad.Name}: {pad.State.Value.Buttons}" : "No gamepad"));
        var gamepads = center.Value = ui.Application!.Gamepads;
        ui.Frames();
        var pressed = new List<GamepadButtons>();
        gamepads.Pressed += (_, buttons) => pressed.Add(buttons);
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = "No gamepad" }));
        var held = ui.Platform.Gamepads!.Connect("Pad");
        held.Press(GamepadButtons.South);
        held.Press(GamepadButtons.DPadUp);
        ui.Frames();
        Assert.Equal([GamepadButtons.South, GamepadButtons.DPadUp], pressed);
        Assert.True(gamepads.Connected[0].IsDown(GamepadButtons.South | GamepadButtons.DPadUp));
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = $"Pad: {GamepadButtons.South | GamepadButtons.DPadUp}" }));
        gamepads.Connected[0].Rumble(0, 1, TimeSpan.FromSeconds(1));
        Assert.Equal(1, held.LastRumble?.High);
        held.Disconnect();
        ui.Frames();
        Assert.NotNull(ui.Driver.Find(new NodeQuery { Label = "No gamepad" }));
    }

    [Fact]
    public void A_player_plays_on_the_device_chosen_and_the_list_follows_what_is_plugged_in()
    {
        var speakers = new AudioOutputDevice("speakers", "Speakers", true);
        var headphones = new AudioOutputDevice("headphones", "Headphones", false);
        MediaPlayer? player = null;
        using var ui = Launch(() => player = UseMediaPlayer(), new HeadlessOptions { AudioOutputs = [speakers] });
        var audio = ui.Application!.Audio;
        var counts = new List<int>();
        using var follow = new Effect(() => counts.Add(audio.Outputs.Count));
        ui.Platform.Media!.SetAudioOutputs(speakers, headphones);
        ui.Frames();
        Assert.Equal([1, 2], counts);
        player!.AudioOutput = headphones;
        Assert.Equal(headphones, ui.Platform.Media.Players[0].AudioOutput);
        using var output = audio.Open(AudioFormat.Default, static samples => samples.Clear(), headphones);
        output.Start();
        Assert.Equal(960, ui.Platform.Media.OpenAudioOutputs[0].Pull(480).Length);
    }
}
