using Cis.Threading;

namespace Cis.Platform.Headless;

/// <summary>
/// Speech in memory (<see cref="ISpeech"/>): a text is read a word at a time, each <see cref="WordTime"/> long at normal
/// speed, as the test's clock advances. Nothing sounds.
/// </summary>
public sealed class HeadlessSpeech : ISpeech
{
    /// <summary>How long a word takes at normal speed.</summary>
    public static readonly TimeSpan WordTime = TimeSpan.FromMilliseconds(250);

    private readonly HeadlessPlatform _platform;
    private readonly List<HeadlessSpeaker> _speakers = [];

    internal HeadlessSpeech(HeadlessPlatform platform) => _platform = platform;

    /// <summary>The speakers the app made and hasn't disposed, in order.</summary>
    public IReadOnlyList<HeadlessSpeaker> Speakers => _speakers;

    /// <inheritdoc/>
    public IReadOnlyList<SpeechVoice> Voices => _platform.Options.Voices;

    /// <inheritdoc/>
    public bool CanSynthesize => _platform.Options.SynthesizesSpeech;

    /// <inheritdoc/>
    public ISpeaker CreateSpeaker()
    {
        _platform.Dispatcher.VerifyAccess();
        var speaker = new HeadlessSpeaker(_platform, this);
        _speakers.Add(speaker);
        return speaker;
    }

    /// <inheritdoc/>
    /// <remarks>A square wave at a tenth of the volume, as long as the text would take, at 22050 Hz.</remarks>
    public Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (!CanSynthesize) throw new NotSupportedException("The platform gives no speech without playing it.");
        cancellation.ThrowIfCancellationRequested();
        options ??= new SpeechOptions();
        var format = new AudioFormat(22050, 1);
        var samples = new float[format.FramesIn(WordTime * Words(text).Count / options.Rate)];
        for (var i = 0; i < samples.Length; i++) samples[i] = (i / 50 % 2 == 0 ? 0.1f : -0.1f) * options.Volume;
        return Task.FromResult(new SpokenAudio(format, samples));
    }

    /// <summary>The words of <paramref name="text"/>: what white space parts.</summary>
    internal static List<SpokenWord> Words(string text)
    {
        var words = new List<SpokenWord>();
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            words.Add(new SpokenWord(start, i - start));
        }
        return words;
    }

    internal void Remove(HeadlessSpeaker speaker) => _speakers.Remove(speaker);
}

/// <summary>One reading a text at the clock's pace (<see cref="HeadlessSpeech"/>); the test makes it fail with <see cref="Fail"/>.</summary>
public sealed class HeadlessSpeaker : ISpeaker
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessSpeech _speech;
    private readonly DispatcherTimer _timer;
    private List<SpokenWord> _words = [];
    private int _next;
    private bool _disposed;

    internal HeadlessSpeaker(HeadlessPlatform platform, HeadlessSpeech speech)
    {
        _platform = platform;
        _speech = speech;
        _timer = platform.Dispatcher.CreateTimer(Read);
    }

    /// <summary>The text read now, or last; null before the first.</summary>
    public string? Text { get; private set; }

    /// <summary>How it is read.</summary>
    public SpeechOptions Options { get; private set; } = new();

    /// <inheritdoc/>
    public SpeechState State { get; private set; }

    /// <inheritdoc/>
    public SpokenWord? Word { get; private set; }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Speak(string text, SpeechOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        CheckUsable();
        Options = options ?? new SpeechOptions();
        if (Options.Voice is { } voice && !_speech.Voices.Contains(voice)) throw new InvalidOperationException($"The voice '{voice.Name}' isn't installed.");
        Text = text;
        _words = HeadlessSpeech.Words(text);
        _next = 0;
        Word = null;
        Error = null;
        State = SpeechState.Speaking;
        _timer.Start(TimeSpan.Zero);
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != SpeechState.Speaking) return;
        _timer.Stop();
        State = SpeechState.Paused;
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != SpeechState.Paused) return;
        State = SpeechState.Speaking;
        _timer.Start(HeadlessSpeech.WordTime / Options.Rate);
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        End(null);
    }

    /// <summary>The system fails reading (the voice was removed): told in posted work.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (State == SpeechState.Idle) throw new InvalidOperationException("The speaker reads nothing.");
        End(reason);
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Changed?.Invoke();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        End(null);
        _disposed = true;
        _timer.Dispose();
        _speech.Remove(this);
    }

    private void Read()
    {
        if (_next == _words.Count)
        {
            End(null);
        }
        else
        {
            Word = _words[_next++];
            _timer.Start(HeadlessSpeech.WordTime / Options.Rate);
        }
        Changed?.Invoke();
    }

    private void End(string? error)
    {
        _timer.Stop();
        State = SpeechState.Idle;
        Word = null;
        Error = error;
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }
}
