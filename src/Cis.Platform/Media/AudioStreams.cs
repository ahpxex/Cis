namespace Cis.Platform;

/// <summary>How samples of sound are laid out: 32-bit floats from -1 to 1, a frame's channels one after another.</summary>
public readonly record struct AudioFormat
{
    /// <summary>A format of <paramref name="sampleRate"/> frames a second with <paramref name="channels"/> samples each.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The rate is outside 8000 to 192000, or there are other than one or two channels.</exception>
    public AudioFormat(int sampleRate, int channels)
    {
        if (sampleRate is < 8000 or > 192000) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "A sample rate is from 8000 to 192000 Hz.");
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), channels, "Sound has one channel or two.");
        SampleRate = sampleRate;
        Channels = channels;
    }

    /// <summary>48 kHz stereo, what most devices run at.</summary>
    public static AudioFormat Default { get; } = new(48000, 2);

    /// <summary>Frames a second.</summary>
    public int SampleRate { get; }

    /// <summary>Samples in a frame: 1 (mono) or 2 (left, right).</summary>
    public int Channels { get; }

    /// <summary>How long <paramref name="frames"/> frames play.</summary>
    public TimeSpan TimeOf(long frames) => SampleRate == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)(frames * (decimal)TimeSpan.TicksPerSecond / SampleRate));

    /// <summary>How many whole frames play in <paramref name="time"/>.</summary>
    public long FramesIn(TimeSpan time) => (long)(time.Ticks * (decimal)SampleRate / TimeSpan.TicksPerSecond);
}

/// <summary>
/// Fills <paramref name="samples"/> (whole frames of the stream's format) with the sound to play next. Called on the
/// system's audio thread, a few milliseconds before the sound is due: it must not wait, take a lock another thread holds
/// for long, or allocate, or the sound breaks up. What it leaves is silence, as the span comes zeroed.
/// </summary>
public delegate void AudioFill(Span<float> samples);

/// <summary>
/// Takes <paramref name="samples"/> (whole frames of the stream's format) the microphone heard. Called on a thread of the
/// system's; the span is valid only during the call.
/// </summary>
/// <param name="samples">The samples.</param>
/// <param name="time">Where the first frame is from the stream's start, counted in frames heard.</param>
public delegate void AudioHeard(ReadOnlySpan<float> samples, TimeSpan time);

/// <summary>Something sound is played on: speakers, headphones, a display (<see cref="IMedia.AudioOutputs"/>).</summary>
/// <param name="Id">The system's identifier for it, the same whenever it is connected.</param>
/// <param name="Name">Its name as the system shows it ("MacBook Pro Speakers").</param>
/// <param name="IsDefault">Whether sound goes to it unless an app chooses, as the user set it when this was read.</param>
public sealed record AudioOutputDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Sound the app makes as it plays (<see cref="IMedia.OpenAudioOutput"/>): the system asks for samples as it needs them.
/// Opened stopped; dispose it when done. Called on the UI thread.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>The samples' format, as asked for: the system converts it to the device's.</summary>
    AudioFormat Format { get; }

    /// <summary>Starts, or goes on, asking for samples and playing them. Does nothing while it plays.</summary>
    void Start();

    /// <summary>Stops playing: once it returns the fill callback isn't running and isn't called until <see cref="Start"/>.</summary>
    void Stop();

    /// <summary>Whether it plays: false until started, once stopped, or once its device went away (<see cref="Error"/>).</summary>
    bool IsPlaying { get; }

    /// <summary>How much sound was asked for, over all its starts.</summary>
    TimeSpan Filled { get; }

    /// <summary>
    /// Why it stopped on its own (its device went away); null otherwise. One on the default device moves to the new default
    /// instead, where the system does that.
    /// </summary>
    string? Error { get; }

    /// <summary>It stopped on its own (see <see cref="Error"/>). Raised on the UI thread.</summary>
    event Action? Stopped;
}

/// <summary>
/// The microphone's sound as samples (<see cref="IMedia.OpenMicrophone"/>), already listening; disposing it stops: no
/// callback runs once <see cref="IDisposable.Dispose"/> returned. On the UI thread.
/// </summary>
public interface IAudioInput : IDisposable
{
    /// <summary>The samples' format, as asked for.</summary>
    AudioFormat Format { get; }

    /// <summary>Whether it listens: false once disposed, or once the system stopped it (<see cref="Error"/>).</summary>
    bool IsListening { get; }

    /// <summary>Why it stopped on its own (the microphone went away); null otherwise.</summary>
    string? Error { get; }

    /// <summary>It stopped on its own (see <see cref="Error"/>). Raised on the UI thread.</summary>
    event Action? Stopped;
}
