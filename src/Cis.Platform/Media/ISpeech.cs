namespace Cis.Platform;

/// <summary>A voice the system reads text aloud with (<see cref="ISpeech.Voices"/>).</summary>
/// <param name="Id">The system's identifier for it, the same from run to run while it is installed.</param>
/// <param name="Name">Its name as the system shows it ("Samantha").</param>
/// <param name="Language">The language it speaks, as a BCP 47 tag ("en-US"); empty when the system doesn't say.</param>
public sealed record SpeechVoice(string Id, string Name, string Language);

/// <summary>How a text is read (<see cref="ISpeaker.Speak"/>).</summary>
public sealed record SpeechOptions
{
    /// <summary>The voice; null for the system's for <see cref="Language"/>, or its default without one.</summary>
    public SpeechVoice? Voice { get; init; }

    /// <summary>The text's language as a BCP 47 tag, by which the system picks a voice when none is given; null for the user's.</summary>
    public string? Language { get; init; }

    /// <summary>How fast: 1 is the voice's normal speed, 0.5 half and 2 twice of it, as near as the system's scale comes.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside 0.5 to 2.</exception>
    public float Rate
    {
        get;
        init => field = value is >= 0.5f and <= 2 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Speech is read at 0.5 to 2 times its speed.");
    } = 1;

    /// <summary>How high: 1 is the voice's own pitch, 0.5 an octave lower and 2 one higher, as near as the system's scale comes.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside 0.5 to 2.</exception>
    public float Pitch
    {
        get;
        init => field = value is >= 0.5f and <= 2 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A pitch is 0.5 to 2 times the voice's own.");
    } = 1;

    /// <summary>How loud, from 0 (silent) to 1 (the voice's own level).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside 0 to 1.</exception>
    public float Volume
    {
        get;
        init => field = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
    } = 1;
}

/// <summary>Where a <see cref="ISpeaker"/> is with a text.</summary>
public enum SpeechState : byte
{
    /// <summary>Not reading: before the first text, once one was read to its end, stopped, or failed.</summary>
    Idle,

    /// <summary>Reading a text aloud (or about to).</summary>
    Speaking,

    /// <summary>Paused in the middle of a text.</summary>
    Paused,
}

/// <summary>A word of the text read: where it starts, and its length, in UTF-16 units of the text given.</summary>
public readonly record struct SpokenWord(int Start, int Length);

/// <summary>Speech as sound, not played (<see cref="ISpeech.SynthesizeAsync"/>).</summary>
/// <param name="Format">The samples' rate and channels.</param>
/// <param name="Samples">The samples, from -1 to 1, a frame's channels one after another.</param>
public sealed record SpokenAudio(AudioFormat Format, float[] Samples)
{
    /// <summary>How long it plays.</summary>
    public TimeSpan Duration => Format.TimeOf(Samples.Length / Format.Channels);
}

/// <summary>
/// The system reading text aloud (<see cref="IPlatform.Speech"/>), with the voices the user installed: on macOS
/// <c>AVSpeechSynthesizer</c>, on Windows <c>Windows.Media.SpeechSynthesis</c>, on Linux Speech Dispatcher. For what the
/// app reads out as a feature (a book, a pronunciation); a screen reader is told through
/// <see cref="IPlatformView.Announce"/> instead. On the UI thread.
/// </summary>
public interface ISpeech
{
    /// <summary>The voices installed, in the system's order; empty when it has none. Reading them may take a moment the first time.</summary>
    IReadOnlyList<SpeechVoice> Voices { get; }

    /// <summary>One that reads a text at a time, reading nothing yet. Dispose it when done.</summary>
    ISpeaker CreateSpeaker();

    /// <summary>Whether speech can be had as sound without playing it (<see cref="SynthesizeAsync"/>): not on Linux, whose Speech Dispatcher only plays.</summary>
    bool CanSynthesize { get; }

    /// <summary>
    /// Reads <paramref name="text"/> into samples, playing nothing: to save it, or to play it the app's own way
    /// (<see cref="IMedia.OpenAudioOutput"/>). The volume scales the samples.
    /// </summary>
    /// <returns>Completes on a thread of the system's, or the UI thread, once it is all read; fails with an <see cref="InvalidOperationException"/> when the system can't.</returns>
    /// <exception cref="ArgumentException">The text is empty.</exception>
    /// <exception cref="NotSupportedException">The platform can't (<see cref="CanSynthesize"/>).</exception>
    Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default);
}

/// <summary>Reads a text at a time aloud (<see cref="ISpeech.CreateSpeaker"/>). On the UI thread.</summary>
public interface ISpeaker : IDisposable
{
    /// <summary>
    /// Reads <paramref name="text"/> aloud, stopping what it was reading: the state is <see cref="SpeechState.Speaking"/> at
    /// once, and <see cref="SpeechState.Idle"/> again (told by <see cref="Changed"/>) once it is read, or failed
    /// (<see cref="Error"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The text is empty.</exception>
    void Speak(string text, SpeechOptions? options = null);

    /// <summary>Pauses, at the next place the system can (at once, or at the end of a word). Does nothing unless speaking.</summary>
    void Pause();

    /// <summary>Reads on from where it paused. Does nothing unless paused.</summary>
    void Resume();

    /// <summary>Stops reading; <see cref="State"/> is idle at once. Does nothing when idle.</summary>
    void Stop();

    /// <summary>The state; <see cref="Changed"/> tells when it changes on its own.</summary>
    SpeechState State { get; }

    /// <summary>
    /// The word being read, for following along; null before the first and when idle, and all along with a voice that
    /// doesn't tell (most do). <see cref="Changed"/> tells as it moves on.
    /// </summary>
    SpokenWord? Word { get; }

    /// <summary>Why the last text wasn't read to its end, as the system says; null while it reads or was stopped by the app.</summary>
    string? Error { get; }

    /// <summary>The word moved on, the text was read to its end, or reading failed. Raised on the UI thread.</summary>
    event Action? Changed;
}
