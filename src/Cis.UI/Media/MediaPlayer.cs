using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// Plays an audio or video source for the app (the platform's <see cref="IMediaPlayer"/>), with what it does as
/// signals a view binds to: <see cref="State"/>, <see cref="Position"/>, <see cref="Duration"/>,
/// <see cref="VideoSize"/>, <see cref="Error"/>. A <see cref="VideoView"/> shows its video. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Made in a block with <c>UseMediaPlayer</c>, it belongs to the block (disposed with it) and comes to life when its
/// window opens: what the app asked before (a source to open, to play) is done then. Made with an
/// <see cref="Application"/> that has launched, it is the app's to dispose.
/// </para>
/// <para>
/// <see cref="Position"/> follows the player every tenth of a second while it plays, and at once when it changes
/// otherwise (a seek, a pause); the pictures follow the display, frame by frame, while a view shows them. Where the
/// platform plays no media (<see cref="IPlatform.Media"/> null), opening fails with a reason, and nothing plays.
/// </para>
/// </remarks>
public sealed class MediaPlayer : IDisposable
{
    /// <summary>How often <see cref="Position"/> follows the player while it plays.</summary>
    public static readonly TimeSpan PositionInterval = TimeSpan.FromMilliseconds(100);

    private const string NoMedia = "This platform plays no media.";

    private readonly Signal<MediaState> _state = new(MediaState.Idle);
    private readonly Signal<TimeSpan> _position = new(TimeSpan.Zero);
    private readonly Signal<TimeSpan?> _duration = new(null);
    private readonly Signal<(int Width, int Height)?> _videoSize = new(null);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<Uri?> _source = new(null);
    // What shows before the platform's player exists, and where there is none: never written.
    private readonly VideoSurface _noVideo = new();
    private IMediaPlayer? _player;
    private DispatcherTimer? _ticker;
    private bool _attached;
    private bool _playWhenAttached;
    private float _rate = 1;
    private float _volume = 1;
    private bool _muted;
    private bool _looping;
    private AudioOutputDevice? _output;
    // Bumped whenever what plays changed by other than time going by: a state, a seek done, another rate.
    private readonly Signal<int> _turns = new(0);
    private bool _disposed;

    /// <summary>A player of <paramref name="app"/>'s platform, nothing open. Dispose it when done.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    public MediaPlayer(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        Attach(app.Platform);
    }

    // One that comes to life when its window opens (UseMediaPlayer).
    internal MediaPlayer()
    {
    }

    /// <summary>Where the player is: idle, loading, ready, playing, paused, ended or failed. Tracked.</summary>
    public IReadOnlySignal<MediaState> State => _state;

    /// <summary>Where it plays, from the start of the media. Tracked.</summary>
    public IReadOnlySignal<TimeSpan> Position => _position;

    /// <summary>How long the media is; null until known, or for a stream without an end. Tracked.</summary>
    public IReadOnlySignal<TimeSpan?> Duration => _duration;

    /// <summary>The video's size in pixels; null for audio alone, or until known. Tracked.</summary>
    public IReadOnlySignal<(int Width, int Height)?> VideoSize => _videoSize;

    /// <summary>Why it failed, as the system says, while <see cref="MediaState.Failed"/>; else null. Tracked.</summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>The source open now; null when idle. Tracked.</summary>
    public IReadOnlySignal<Uri?> Source => _source;

    /// <summary>Whether it plays now: <see cref="State"/> is <see cref="MediaState.Playing"/>. Tracked.</summary>
    public bool IsPlaying => _state.Value == MediaState.Playing;

    /// <summary>Where its video's pictures are (what a <see cref="VideoView"/> shows).</summary>
    public VideoSurface Video => _player?.Video ?? _noVideo;

    /// <inheritdoc cref="IMediaPlayer.Rate"/>
    public float Rate
    {
        get => _rate;
        set
        {
            if (!(value is >= 0.25f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "A rate is from 0.25 to 4.");
            _rate = value;
            _player?.Rate = value;
            _turns.Value = _turns.Peek() + 1;
        }
    }

    /// <inheritdoc cref="IMediaPlayer.Volume"/>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
            _volume = value;
            _player?.Volume = value;
        }
    }

    /// <inheritdoc cref="IMediaPlayer.IsMuted"/>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            _player?.IsMuted = value;
        }
    }

    /// <summary>
    /// Where its sound plays, one of the app's <see cref="AudioCenter.Outputs"/>; null for the system's default, whichever that
    /// is as time goes by.
    /// </summary>
    public AudioOutputDevice? AudioOutput
    {
        get => _output;
        set
        {
            _output = value;
            _player?.AudioOutput = value;
        }
    }

    /// <summary>
    /// Changes whenever what plays changed by other than time going by (a state, a seek done, another rate): what follows it
    /// shows <see cref="Position"/> anew then, and counts on by itself otherwise. Tracked.
    /// </summary>
    internal IReadOnlySignal<int> Turns => _turns;

    /// <inheritdoc cref="IMediaPlayer.IsLooping"/>
    public bool IsLooping
    {
        get => _looping;
        set
        {
            _looping = value;
            _player?.IsLooping = value;
        }
    }

    /// <summary>What it shows or does changed: its state, its video's size, or the source. On the UI thread.</summary>
    internal event Action? Changed;

    /// <summary>
    /// Opens <paramref name="source"/> (a file or an HTTPS URL), closing what was open: <see cref="State"/> goes to
    /// loading, then to ready or failed.
    /// </summary>
    /// <exception cref="ArgumentException">The source is neither a file nor an HTTPS URL.</exception>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!source.IsAbsoluteUri || (!source.IsFile && source.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A player opens files and HTTPS URLs, not '{source}'.", nameof(source));
        _playWhenAttached = false;
        if (!_attached)
        {
            _source.Value = source;
            _state.Value = MediaState.Loading;
            return;
        }
        if (_player is null)
        {
            _source.Value = source;
            _error.Value = NoMedia;
            _state.Value = MediaState.Failed;
            Changed?.Invoke();
            return;
        }
        _player.Open(source);
        Sync();
    }

    /// <summary>Closes what is open: the player is idle again and its video empty.</summary>
    public void Close()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _playWhenAttached = false;
        _player?.Close();
        if (_player is null)
        {
            _source.Value = null;
            _error.Value = null;
            _state.Value = MediaState.Idle;
        }
        Sync();
    }

    /// <summary>Plays from the position (from the start once it ended); while loading, once ready.</summary>
    public void Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_attached) _playWhenAttached = true;
        _player?.Play();
        Sync();
    }

    /// <summary>Pauses where it is.</summary>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _playWhenAttached = false;
        _player?.Pause();
        Sync();
    }

    /// <summary>Goes to <paramref name="position"/> (kept within the media); paused, the picture there shows.</summary>
    public void Seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _player?.Seek(position);
        Sync();
    }

    /// <summary>
    /// Brings <see cref="Video"/> up to the picture due now, as a view drawing it does each frame while it plays;
    /// whether a new picture came. Allocates nothing.
    /// </summary>
    internal bool UpdateVideo() => !_disposed && _player is { } player && player.UpdateVideo();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ticker?.Dispose();
        if (_player is { } player)
        {
            player.Changed -= Sync;
            player.Dispose();
        }
    }

    /// <summary>Gives it the platform's player, and does what the app asked before.</summary>
    internal void Attach(IPlatform platform)
    {
        if (_disposed || _attached) return;
        _attached = true;
        if (platform.Media is { } media)
        {
            var player = media.CreatePlayer();
            _player = player;
            player.Rate = _rate;
            player.Volume = _volume;
            player.IsMuted = _muted;
            player.IsLooping = _looping;
            if (_output is not null) player.AudioOutput = _output;
            player.Changed += Sync;
            _ticker = platform.Dispatcher.CreateTimer(Tick);
        }
        var source = _source.Peek();
        var play = _playWhenAttached;
        _playWhenAttached = false;
        if (source is not null) Open(source);
        if (play) Play();
        // A view of it watches its surface, which is the platform player's from now on.
        Changed?.Invoke();
    }

    // Brings the signals up to the player's.
    private void Sync()
    {
        if (_disposed || _player is not { } player) return;
        var state = player.State;
        var size = player.VideoSize;
        var source = player.Source;
        var changed = state != _state.Peek() || size != _videoSize.Peek() || source != _source.Peek();
        Reactive.Reactive.Batch(() =>
        {
            _source.Value = source;
            _duration.Value = player.Duration;
            _videoSize.Value = size;
            _error.Value = player.Error;
            _position.Value = player.Position;
            _state.Value = state;
            _turns.Value = _turns.Peek() + 1;
        });
        if (state == MediaState.Playing) _ticker?.Start(PositionInterval);
        else _ticker?.Stop();
        if (changed) Changed?.Invoke();
    }

    private void Tick()
    {
        if (_disposed || _player is not { } player || player.State != MediaState.Playing) return;
        _position.Value = player.Position;
        _ticker?.Start(PositionInterval);
    }
}
