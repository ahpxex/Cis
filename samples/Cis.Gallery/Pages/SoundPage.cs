using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Sound without a file: a text read aloud with the system's voices, the word being read shown, and a tone the app makes
/// sample by sample, on the device the user chooses. Nothing sounds until the user asks (the scripted runs never do).
/// </summary>
public static class SoundPage
{
    private const string Sample = "Cis draws every letter of this page itself. Reading it aloud is the system's work: it says which word it is at, and the page shows it.";

    /// <summary>The width of the names before the controls, the same in every row so that their controls line up.</summary>
    private const float NameWidth = 80;

    private const float ControlWidth = 260;

    public static void Build() =>
        Page(GalleryPage.Sound, () =>
        {
            Example("Reading aloud", ReadingAloud);
            Example("A tone the app makes", AppTone);
            Keyboard(
                ("Tab", "Moves through the text, the voice, the sliders and the buttons."),
                ("Space, Enter", "Read, pause or stop, on the buttons."),
                ("Arrow keys", "Change the rate, the pitch and the tone, on their sliders."));
            ScreenReader("The word being read isn't announced: a screen reader would talk over the voice. What a screen reader " +
                "should say, an app announces instead (Window.Announce).");
        });

    private static void ReadingAloud()
    {
        var window = UseWindow();
        var speaker = UseSpeaker();
        var text = new Signal<string>(Sample);
        // The text the words are places in: what was there when the reading started.
        var read = new Signal<string>(Sample);
        var voice = new Signal<SpeechVoice?>(null);
        var rate = new Signal<double>(1);
        var pitch = new Signal<double>(1);
        Note("A Speaker reads a text with the voices the user installed; its state and the word it is at are signals.");
        TextBox(text, multiline: true, height: 76, accessibilityLabel: "Text to read");
        Show(() => window.Application is not null, () =>
        {
            var application = window.Application!;
            // The text is English; all the voices of a Mac would be a menu of two hundred.
            SpeechVoice?[] voices = [null, .. application.Speech.Voices.Where(static v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))];
            Row("Voice", () => ComboBox(voice, voices, itemText: static v => v is null ? "The system's" : $"{v.Name} ({v.Language})", maxWidth: ControlWidth,
                accessibilityLabel: "Voice"));
        });
        Row("Rate", () => Slider(rate, minimum: 0.5, maximum: 2, step: 0.25, valueText: Times, grow: 1, minWidth: 120, maxWidth: ControlWidth, accessibilityLabel: "Rate"),
            () => Label(() => Times(rate.Value)));
        Row("Pitch", () => Slider(pitch, minimum: 0.5, maximum: 2, step: 0.25, valueText: Times, grow: 1, minWidth: 120, maxWidth: ControlWidth, accessibilityLabel: "Pitch"),
            () => Label(() => Times(pitch.Value)));
        Flex(spacing: 8, wrap: true, lineSpacing: 8, content: () =>
        {
            Button(() => speaker.State.Value == SpeechState.Idle ? "Read" : "Stop Reading", onClick: () =>
            {
                if (speaker.State.Peek() != SpeechState.Idle)
                {
                    speaker.Stop();
                    return;
                }
                read.Value = text.Peek();
                speaker.Speak(read.Peek(), new SpeechOptions { Voice = voice.Peek(), Language = voice.Peek() is null ? "en-US" : null, Rate = (float)rate.Peek(), Pitch = (float)pitch.Peek() });
            }, enabled: Bind(() => !string.IsNullOrWhiteSpace(text.Value) || speaker.State.Value != SpeechState.Idle));
            Button(() => speaker.State.Value == SpeechState.Paused ? "Go On Reading" : "Pause Reading", onClick: () =>
            {
                if (speaker.State.Peek() == SpeechState.Paused) speaker.Resume();
                else speaker.Pause();
            }, enabled: Bind(() => speaker.State.Value != SpeechState.Idle));
        });
        // What is read, the word it is at in bold; a voice that doesn't tell its words shows none.
        Label((TextBuilder shown) =>
        {
            if (speaker.State.Value == SpeechState.Idle)
            {
                shown.Append(speaker.Error.Value ?? "Nothing is read.");
                return;
            }
            var all = read.Value.AsSpan();
            var word = speaker.Word.Value ?? new SpokenWord(0, 0);
            shown.Append(all[..word.Start]);
            shown.Append(all.Slice(word.Start, word.Length), 700);
            shown.Append(all[(word.Start + word.Length)..]);
        }, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);
    }

    private static void AppTone()
    {
        var window = UseWindow();
        var pitch = new Signal<double>(440);
        var device = new Signal<AudioOutputDevice?>(null);
        var plays = new Signal<bool>(false);
        var problem = new Signal<string?>(null);
        var tone = new Tone(AudioFormat.Default);
        IAudioOutput? output = null;
        OnCleanup(() => output?.Dispose());
        Note("The app fills the samples as the system asks for them, on the system's audio thread; dragging the slider is heard at once.");
        Row("Tone", () => Slider(new Binding<double>(() => pitch.Value, value => tone.Frequency = pitch.Value = value), minimum: 110, maximum: 880, step: 1,
            valueText: static value => $"{value:0} Hz", grow: 1, minWidth: 120, maxWidth: ControlWidth, accessibilityLabel: "Tone"), () => Label(() => $"{pitch.Value:0} Hz"));
        Outputs(window, device, Stop);
        Button(() => plays.Value ? "Stop the Tone" : "Play the Tone", horizontalAlignment: Alignment.Start, onClick: () =>
        {
            if (plays.Peek()) Stop();
            else Start();
        });
        Note(() => problem.Value ?? (plays.Value ? "Playing." : "Silent."));

        void Start()
        {
            problem.Value = null;
            if (window.Application is not { } application) return;
            try
            {
                output = application.Audio.Open(tone.Format, tone.Fill, device.Peek());
            }
            catch (InvalidOperationException e)
            {
                problem.Value = e.Message;
                return;
            }
            var opened = output;
            opened.Stopped += () =>
            {
                // Its device went away.
                if (!ReferenceEquals(output, opened)) return;
                Stop();
                problem.Value = opened.Error;
            };
            opened.Start();
            plays.Value = true;
        }

        void Stop()
        {
            output?.Dispose();
            output = null;
            plays.Value = false;
        }
    }

    /// <summary>
    /// What sound can play on, for the user to choose from: the system's choice, or one of the devices, the list following
    /// what is plugged in.
    /// </summary>
    /// <param name="window">The window the page is in.</param>
    /// <param name="device">The one chosen; null for the system's.</param>
    /// <param name="changed">Another was chosen.</param>
    internal static void Outputs(Window window, Signal<AudioOutputDevice?> device, Action changed) =>
        Row("Plays on", () => Switch(() => window.Application?.Audio.Outputs, devices =>
        {
            // The one chosen may read otherwise now (no longer the default), or be gone.
            if (device.Peek() is { } chosen) device.Value = devices?.FirstOrDefault(d => d.Id == chosen.Id);
            AudioOutputDevice?[] all = [null, .. devices ?? []];
            ComboBox(device, all, itemText: static d => d?.Name ?? "The system's choice", maxWidth: ControlWidth, onChanged: _ => changed(), accessibilityLabel: "Plays on");
        }));

    /// <summary>A control's row: its name, the control and what it shows; in a narrow window they go on to the next lines.</summary>
    private static void Row(string name, Content control, Content? shows = null) =>
        Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
        {
            Label(name, width: NameWidth);
            control();
            shows?.Invoke();
        });

    private static string Times(double value) => $"{value:0.##}×";

    /// <summary>A quiet sine wave, starting softly, whose frequency changes without a click.</summary>
    private sealed class Tone(AudioFormat format)
    {
        private const float Loudness = 0.1f;

        // Written on the UI thread, read on the audio thread.
        private double _frequency = 440;
        private double _phase;
        private float _gain;

        public AudioFormat Format => format;

        public double Frequency
        {
            set => Volatile.Write(ref _frequency, value);
        }

        public void Fill(Span<float> samples)
        {
            var step = Math.Tau * Volatile.Read(ref _frequency) / format.SampleRate;
            for (var i = 0; i < samples.Length; i += format.Channels)
            {
                _gain += (Loudness - _gain) * 0.002f;
                samples.Slice(i, format.Channels).Fill((float)Math.Sin(_phase) * _gain);
                _phase = (_phase + step) % Math.Tau;
            }
        }
    }
}
