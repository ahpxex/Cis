using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>The voices the system reads text aloud with (<see cref="Application.Speech"/>). Used on the UI thread.</summary>
public sealed class SpeechCenter
{
    private readonly Application _app;

    internal SpeechCenter(Application app) => _app = app;

    /// <summary>Whether the system reads text aloud; false before launch.</summary>
    public bool IsSupported => _app.LaunchedPlatform?.Speech is not null;

    /// <summary>The voices installed; none before launch, or where the system has none.</summary>
    public IReadOnlyList<SpeechVoice> Voices => _app.LaunchedPlatform?.Speech?.Voices ?? [];

    /// <summary>Whether speech can be had as samples (<see cref="SynthesizeAsync"/>).</summary>
    public bool CanSynthesize => _app.LaunchedPlatform?.Speech is { CanSynthesize: true };

    /// <summary>Reads <paramref name="text"/> into samples, playing nothing; completes on the UI thread.</summary>
    /// <inheritdoc cref="ISpeech.SynthesizeAsync"/>
    public Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default)
    {
        var platform = _app.Platform;
        if (platform.Speech is not { CanSynthesize: true } speech) throw new NotSupportedException("The platform gives no speech without playing it.");
        return platform.Dispatcher.Complete(speech.SynthesizeAsync(text, options, cancellation));
    }
}

/// <summary>
/// Reads text aloud for the app (the platform's <see cref="ISpeaker"/>), a text at a time, with what it does as signals a view
/// binds to: <see cref="State"/>, the <see cref="Word"/> being read, <see cref="Error"/>. Used on the UI thread.
/// </summary>
/// <remarks>
/// Made in a block with <c>UseSpeaker</c>, it belongs to the block (it falls silent as the block goes) and comes to life when
/// its window opens; made with an <see cref="Application"/> that has launched, it is the app's to dispose. A system without
/// speech, or without a voice for the text, reads as an error, never as an exception.
/// </remarks>
public sealed class Speaker : IDisposable
{
    private const string NoSpeech = "This platform reads no text aloud.";

    private readonly Signal<SpeechState> _state = new(SpeechState.Idle);
    private readonly Signal<SpokenWord?> _word = new(null);
    private readonly Signal<string?> _error = new(null);
    private ISpeaker? _speaker;
    private bool _attached;
    private (string Text, SpeechOptions? Options)? _speakWhenAttached;
    private bool _disposed;

    /// <summary>A speaker of <paramref name="app"/>'s platform, silent. Dispose it when done.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    public Speaker(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        Attach(app.Platform);
    }

    // One that comes to life when its window opens (UseSpeaker).
    internal Speaker()
    {
    }

    /// <summary>Whether it reads, is paused, or is idle. Tracked.</summary>
    public IReadOnlySignal<SpeechState> State => _state;

    /// <summary>The word being read, where it is in the text; null when idle, or with a voice that doesn't tell. Tracked.</summary>
    public IReadOnlySignal<SpokenWord?> Word => _word;

    /// <summary>Why the last text wasn't read, or not to its end, as the system says; else null. Tracked.</summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>Whether it reads now: <see cref="State"/> is <see cref="SpeechState.Speaking"/>. Tracked.</summary>
    public bool IsSpeaking => _state.Value == SpeechState.Speaking;

    /// <summary>Reads <paramref name="text"/> aloud, stopping what it was reading; before the window opens, once it does.</summary>
    /// <exception cref="ArgumentException">The text is empty.</exception>
    public void Speak(string text, SpeechOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_attached)
        {
            _speakWhenAttached = (text, options);
            return;
        }
        if (_speaker is not { } speaker)
        {
            _error.Value = NoSpeech;
            return;
        }
        try
        {
            speaker.Speak(text, options);
        }
        catch (InvalidOperationException e)
        {
            Sync();
            _error.Value = e.Message;
            return;
        }
        Sync();
    }

    /// <summary>Pauses. Does nothing unless speaking.</summary>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _speaker?.Pause();
        Sync();
    }

    /// <summary>Reads on from where it paused. Does nothing unless paused.</summary>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _speaker?.Resume();
        Sync();
    }

    /// <summary>Stops reading. Does nothing when idle.</summary>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _speakWhenAttached = null;
        _speaker?.Stop();
        Sync();
    }

    /// <summary>Falls silent, for good.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _speakWhenAttached = null;
        if (_speaker is not { } speaker) return;
        speaker.Changed -= Sync;
        speaker.Dispose();
    }

    /// <summary>Gives it the platform's speaker, and reads what the app asked before.</summary>
    internal void Attach(IPlatform platform)
    {
        if (_disposed || _attached) return;
        _attached = true;
        if (platform.Speech is { } speech)
        {
            _speaker = speech.CreateSpeaker();
            _speaker.Changed += Sync;
        }
        if (_speakWhenAttached is not { } waiting) return;
        _speakWhenAttached = null;
        Speak(waiting.Text, waiting.Options);
    }

    private void Sync()
    {
        if (_disposed || _speaker is not { } speaker) return;
        Reactive.Reactive.Batch(() =>
        {
            _word.Value = speaker.Word;
            _error.Value = speaker.Error;
            _state.Value = speaker.State;
        });
    }
}
