using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// Records the microphone into a file for the app (the platform's <see cref="IAudioRecorder"/>: AAC in an <c>.m4a</c>
/// file), with what it does as signals a view binds to: <see cref="State"/>, <see cref="Duration"/>, <see cref="Level"/>
/// for a meter, <see cref="Error"/>, <see cref="Path"/>. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The microphone needs the user's permission (<see cref="PermissionKind.Microphone"/>), which a recorder never asks
/// for: started without it, it doesn't record, and <see cref="Error"/> says so; the app asks first, as the user starts
/// what needs the microphone (<see cref="PermissionCenter.RequestAsync"/>). A system without a microphone, and a
/// recording the system ends (the microphone went away), read the same way; the file of a recording that failed is
/// removed.
/// </para>
/// <para>
/// <see cref="Duration"/> and <see cref="Level"/> follow the recorder every <see cref="MeterInterval"/> while it records,
/// allocating nothing, and at once when the app starts, pauses, resumes or stops it. Made in a block with
/// <c>UseAudioRecorder</c>, it belongs to the block (a recording going on is finished as the block goes) and comes to
/// life when its window opens; made with an <see cref="Application"/> that has launched, it is the app's to dispose.
/// </para>
/// </remarks>
public sealed class AudioRecorder : IDisposable
{
    /// <summary>How often <see cref="Duration"/> and <see cref="Level"/> follow the recorder while it records.</summary>
    public static readonly TimeSpan MeterInterval = TimeSpan.FromMilliseconds(50);

    private const string NoMicrophone = "This platform records no sound.";

    private readonly Signal<RecorderState> _state = new(RecorderState.Stopped);
    private readonly Signal<TimeSpan> _duration = new(TimeSpan.Zero);
    private readonly Signal<AudioLevel> _level = new(AudioLevel.Silence);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<string?> _path = new(null);
    private IAudioRecorder? _recorder;
    private DispatcherTimer? _meter;
    private bool _attached;
    private string? _startWhenAttached;
    private bool _disposed;

    /// <summary>A recorder of <paramref name="app"/>'s platform, not recording. Dispose it when done.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    public AudioRecorder(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        Attach(app.Platform);
    }

    // One that comes to life when its window opens (UseAudioRecorder).
    internal AudioRecorder()
    {
    }

    /// <summary>Whether it records, is paused, or is stopped. Tracked.</summary>
    public IReadOnlySignal<RecorderState> State => _state;

    /// <summary>How much the recording going on (or the last) holds, pauses left out. Tracked.</summary>
    public IReadOnlySignal<TimeSpan> Duration => _duration;

    /// <summary>The sound level now, for a meter; <see cref="AudioLevel.Silence"/> unless recording. Tracked.</summary>
    public IReadOnlySignal<AudioLevel> Level => _level;

    /// <summary>
    /// Why the last recording didn't start or stopped on its own (not allowed, no microphone, the microphone went away),
    /// as the system says; null while recording or after the app stopped it. Tracked.
    /// </summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>The file recorded into now, or last; null before the first recording. Tracked.</summary>
    public IReadOnlySignal<string?> Path => _path;

    /// <summary>Whether it records now: <see cref="State"/> is <see cref="RecorderState.Recording"/>. Tracked.</summary>
    public bool IsRecording => _state.Value == RecorderState.Recording;

    /// <summary>
    /// Starts recording into <paramref name="path"/> (a full path of an <c>.m4a</c> file, replaced if it exists),
    /// finishing a recording going on first; before the window opens, once it does. When it can't, it doesn't record
    /// and <see cref="Error"/> says why.
    /// </summary>
    /// <exception cref="ArgumentException">The path isn't a full path.</exception>
    public void Start(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_attached)
        {
            _startWhenAttached = path;
            return;
        }
        if (_recorder is not { } recorder)
        {
            _path.Value = path;
            _error.Value = NoMicrophone;
            return;
        }
        recorder.Stop();
        try
        {
            recorder.Start(path);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException)
        {
            Sync();
            _path.Value = path;
            _error.Value = e.Message;
            return;
        }
        Sync();
    }

    /// <summary>Pauses the recording; <see cref="Resume"/> goes on into the same file. Does nothing unless recording.</summary>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _recorder?.Pause();
        Sync();
    }

    /// <summary>Goes on recording after <see cref="Pause"/>. Does nothing unless paused.</summary>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _recorder?.Resume();
        Sync();
    }

    /// <summary>Ends the recording, finishing its file (<see cref="Path"/>). Does nothing when stopped.</summary>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _startWhenAttached = null;
        _recorder?.Stop();
        Sync();
    }

    /// <summary>Finishes a recording going on, for good.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _startWhenAttached = null;
        _meter?.Dispose();
        if (_recorder is { } recorder)
        {
            recorder.Changed -= Sync;
            recorder.Stop();
            recorder.Dispose();
        }
    }

    /// <summary>Gives it the platform's recorder, and starts recording if the app asked before.</summary>
    internal void Attach(IPlatform platform)
    {
        if (_disposed || _attached) return;
        _attached = true;
        if (platform.Media is { } media)
        {
            var recorder = media.CreateAudioRecorder();
            _recorder = recorder;
            recorder.Changed += Sync;
            _meter = platform.Dispatcher.CreateTimer(Measure);
        }
        if (_startWhenAttached is { } path)
        {
            _startWhenAttached = null;
            Start(path);
        }
    }

    // Brings the signals up to the recorder's.
    private void Sync()
    {
        if (_disposed || _recorder is not { } recorder) return;
        var state = recorder.State;
        _path.Value = recorder.Path;
        _error.Value = recorder.Error;
        _duration.Value = recorder.Duration;
        _level.Value = recorder.Level;
        _state.Value = state;
        if (state == RecorderState.Recording) _meter?.Start(MeterInterval);
        else _meter?.Stop();
    }

    private void Measure()
    {
        if (_disposed || _recorder is not { } recorder || recorder.State != RecorderState.Recording) return;
        _duration.Value = recorder.Duration;
        _level.Value = recorder.Level;
        _meter?.Start(MeterInterval);
    }
}
