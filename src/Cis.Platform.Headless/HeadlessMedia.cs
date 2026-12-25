using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform.Headless;

/// <summary>
/// What a <see cref="HeadlessMediaPlayer"/> plays from a source (<see cref="HeadlessOptions.MediaSources"/>): media made up
/// as it plays, its pictures drawn by <see cref="HeadlessMediaPlayer.DrawPicture"/>.
/// </summary>
/// <param name="Duration">How long it is.</param>
/// <param name="Width">Its pictures' width in pixels.</param>
/// <param name="Height">Its pictures' height in pixels.</param>
/// <param name="FrameRate">Pictures a second.</param>
/// <param name="HasVideo">Whether it has pictures; audio alone without.</param>
/// <param name="Failure">Why opening it fails, as the system would say; null when it opens.</param>
public sealed record HeadlessMediaSource(TimeSpan Duration, int Width = 160, int Height = 90, double FrameRate = 30, bool HasVideo = true, string? Failure = null);

/// <summary>
/// Media in memory (<see cref="IPlatform.Media"/>): players that make their pictures up as the test's clock advances
/// (<see cref="HeadlessPlatform.AdvanceTime"/>), cameras whose pictures the test gives
/// (<see cref="HeadlessCameraSession.Deliver"/>), and a microphone the recorder writes a small file of. Nothing plays
/// or records for real. As on macOS, a camera or recording starts only with the user's permission
/// (<see cref="HeadlessPermissions"/>), which nothing here asks for.
/// </summary>
public sealed partial class HeadlessMedia : IMedia
{
    private readonly HeadlessPlatform _platform;
    private readonly List<HeadlessMediaPlayer> _players = new();
    private readonly List<HeadlessCameraSession> _cameras = new();
    private readonly List<HeadlessAudioRecorder> _recorders = new();

    internal HeadlessMedia(HeadlessPlatform platform) => _platform = platform;

    /// <summary>The players the app made and hasn't disposed, in order.</summary>
    public IReadOnlyList<HeadlessMediaPlayer> Players => _players;

    /// <summary>The cameras the app shows now, in the order it started them.</summary>
    public IReadOnlyList<HeadlessCameraSession> CameraSessions => _cameras;

    /// <summary>The recorders the app made and hasn't disposed, in order.</summary>
    public IReadOnlyList<HeadlessAudioRecorder> Recorders => _recorders;

    /// <inheritdoc/>
    public IReadOnlyList<CameraDevice> Cameras => _platform.Options.Cameras;

    /// <inheritdoc/>
    public IMediaPlayer CreatePlayer()
    {
        _platform.Dispatcher.VerifyAccess();
        var player = new HeadlessMediaPlayer(_platform, this);
        _players.Add(player);
        return player;
    }

    /// <inheritdoc/>
    public ICameraSession StartCamera(VideoSurface target, CameraDevice? camera = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        _platform.Dispatcher.VerifyAccess();
        CheckAllowed(PermissionKind.Camera);
        camera ??= Cameras.Count > 0 ? Cameras[0] : throw new InvalidOperationException("The system has no camera.");
        if (!Cameras.Contains(camera)) throw new InvalidOperationException($"The camera '{camera.Name}' isn't connected.");
        var session = new HeadlessCameraSession(_platform, this, camera, target);
        _cameras.Add(session);
        return session;
    }

    /// <inheritdoc/>
    public IAudioRecorder CreateAudioRecorder()
    {
        _platform.Dispatcher.VerifyAccess();
        var recorder = new HeadlessAudioRecorder(_platform, this);
        _recorders.Add(recorder);
        return recorder;
    }

    /// <summary>Throws as the platform does when the user hasn't allowed the app <paramref name="permission"/>.</summary>
    internal void CheckAllowed(PermissionKind permission)
    {
        if (_platform.Permissions is not { } permissions) return;
        var status = permissions.Status(permission);
        if (status == PermissionStatus.Granted) return;
        throw new UnauthorizedAccessException(
            $"The user hasn't allowed the app the {(permission == PermissionKind.Camera ? "camera" : "microphone")} ({status}): ask with the permissions first.");
    }

    internal void Remove(HeadlessMediaPlayer player) => _players.Remove(player);

    internal void Remove(HeadlessCameraSession session) => _cameras.Remove(session);

    internal void Remove(HeadlessAudioRecorder recorder) => _recorders.Remove(recorder);
}

/// <summary>
/// A player of made-up media (<see cref="HeadlessMediaSource"/>): opening completes in posted work, the position follows
/// the platform's clock while playing, and the end comes in a timer at the time it is due, so a test drives it with
/// <see cref="HeadlessPlatform.RunPending"/> and <see cref="HeadlessPlatform.AdvanceTime"/>. Its pictures are drawn
/// (<see cref="DrawPicture"/>) when the one showing the video asks (<see cref="UpdateVideo"/>); the test makes it fail
/// with <see cref="Fail"/>.
/// </summary>
public sealed class HeadlessMediaPlayer : IMediaPlayer
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessMedia _media;
    private readonly DispatcherTimer _end;
    private HeadlessMediaSource? _source;
    private MediaState _state;
    private TimeSpan _position;
    // While playing: the clock and position when it started (or last changed rate or seeked).
    private TimeSpan _startedAt;
    private TimeSpan _startedFrom;
    private float _rate = 1;
    private float _volume = 1;
    private long _picture = -1;
    private int _generation;
    private bool _playWhenReady;
    private bool _disposed;

    internal HeadlessMediaPlayer(HeadlessPlatform platform, HeadlessMedia media)
    {
        _platform = platform;
        _media = media;
        _end = platform.Dispatcher.CreateTimer(ReachEnd);
    }

    /// <inheritdoc/>
    public Uri? Source { get; private set; }

    /// <inheritdoc/>
    public MediaState State => _state;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan? Duration => _state is MediaState.Idle or MediaState.Loading ? null : _source?.Duration;

    /// <inheritdoc/>
    public (int Width, int Height)? VideoSize =>
        Duration is not null && _source is { HasVideo: true } source ? (source.Width, source.Height) : null;

    /// <inheritdoc/>
    public VideoSurface Video { get; } = new();

    /// <inheritdoc/>
    public bool IsLooping { get; set; }

    /// <inheritdoc/>
    public AudioOutputDevice? AudioOutput { get; set; }

    /// <inheritdoc/>
    public bool IsMuted { get; set; }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
            _volume = value;
        }
    }

    /// <inheritdoc/>
    public float Rate
    {
        get => _rate;
        set
        {
            if (!(value is >= 0.25f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "A rate is from 0.25 to 4.");
            if (_state == MediaState.Playing) Anchor(Position);
            _rate = value;
            if (_state == MediaState.Playing) ScheduleEnd();
        }
    }

    /// <inheritdoc/>
    public TimeSpan Position
    {
        get
        {
            if (_state != MediaState.Playing || _source is not { } source) return _position;
            var played = _startedFrom + ((_platform.Time - _startedAt) * _rate);
            if (IsLooping && source.Duration > TimeSpan.Zero) return TimeSpan.FromTicks(played.Ticks % source.Duration.Ticks);
            return played < source.Duration ? played : source.Duration;
        }
    }

    /// <summary>How many times <see cref="Changed"/> was raised.</summary>
    public int ChangedCount { get; private set; }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckUsable();
        if (!source.IsAbsoluteUri || (!source.IsFile && source.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A player opens files and HTTPS URLs, not '{source}'.", nameof(source));
        Reset();
        Source = source;
        _state = MediaState.Loading;
        var generation = _generation;
        _platform.Dispatcher.Post(() =>
        {
            if (_disposed || generation != _generation) return;
            var found = Find(source);
            if (found.Failure is { } failure)
            {
                _state = MediaState.Failed;
                Error = failure;
            }
            else
            {
                _source = found;
                _state = MediaState.Ready;
                // As the system's, the first picture comes in before anything plays.
                UpdateVideo();
                if (_playWhenReady) StartPlaying(found);
            }
            RaiseNow();
        });
    }

    /// <inheritdoc/>
    public void Close()
    {
        CheckUsable();
        Reset();
        Raise();
    }

    /// <inheritdoc/>
    public void Play()
    {
        CheckUsable();
        if (_state == MediaState.Loading) _playWhenReady = true;
        if (_source is not { } source || _state is MediaState.Idle or MediaState.Loading or MediaState.Failed or MediaState.Playing) return;
        StartPlaying(source);
        Raise();
    }

    private void StartPlaying(HeadlessMediaSource source)
    {
        if (_state == MediaState.Ended || _position >= source.Duration) _position = TimeSpan.Zero;
        Anchor(_position);
        _state = MediaState.Playing;
        ScheduleEnd();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (_state == MediaState.Loading) _playWhenReady = false;
        if (_state != MediaState.Playing) return;
        _position = Position;
        _end.Stop();
        _state = MediaState.Paused;
        Raise();
    }

    /// <inheritdoc/>
    public void Seek(TimeSpan position)
    {
        CheckUsable();
        if (_source is not { } source || _state is MediaState.Idle or MediaState.Loading or MediaState.Failed) return;
        position = position < TimeSpan.Zero ? TimeSpan.Zero : position > source.Duration ? source.Duration : position;
        _position = position;
        if (_state == MediaState.Playing)
        {
            Anchor(position);
            ScheduleEnd();
        }
        else if (_state == MediaState.Ended)
        {
            _state = MediaState.Paused;
        }
        // As the system's, the seek finishes a moment later, the picture there brought in while it doesn't play.
        var generation = _generation;
        _platform.Dispatcher.Post(() =>
        {
            if (_disposed || generation != _generation) return;
            if (_state != MediaState.Playing) UpdateVideo();
            RaiseNow();
        });
    }

    /// <inheritdoc/>
    public bool UpdateVideo()
    {
        if (_disposed || _source is not { HasVideo: true } source || _state is MediaState.Idle or MediaState.Loading or MediaState.Failed) return false;
        var position = Position;
        var last = Math.Max(0, (long)Math.Ceiling(source.Duration.TotalSeconds * source.FrameRate) - 1);
        var picture = Math.Min(last, (long)(position.TotalSeconds * source.FrameRate));
        if (picture == _picture) return false;
        _picture = picture;
        Video.Write(source.Width, source.Height, (picture, source.Width, source.Height), static (pixels, state) =>
            DrawPicture(pixels, state.Width, state.Height, state.picture), TimeSpan.FromSeconds(picture / source.FrameRate));
        return true;
    }

    /// <summary>
    /// Draws picture <paramref name="index"/> of made-up media, premultiplied BGRA rows of <paramref name="width"/>
    /// pixels: filled with <see cref="PictureColor"/> of the index, a white bar a tenth of the width wide moving across
    /// with each picture.
    /// </summary>
    public static void DrawPicture(Span<byte> pixels, int width, int height, long index)
    {
        var color = PictureColor(index);
        var bar = (int)(index * 3 % width);
        var barWidth = Math.Max(1, width / 10);
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * width * 4, width * 4);
            for (var x = 0; x < width; x++)
            {
                var white = x >= bar && x < bar + barWidth;
                row[(x * 4) + 0] = white ? (byte)255 : color.B;
                row[(x * 4) + 1] = white ? (byte)255 : color.G;
                row[(x * 4) + 2] = white ? (byte)255 : color.R;
                row[(x * 4) + 3] = 255;
            }
        }
    }

    /// <summary>The opaque color picture <paramref name="index"/> of made-up media is filled with.</summary>
    public static (byte R, byte G, byte B) PictureColor(long index) =>
        ((byte)(40 + (index * 23 % 180)), (byte)(90 + (index * 7 % 100)), (byte)(200 - (index * 11 % 150)));

    /// <summary>The system fails playing on (a download broke off, the decoder gave up): the player goes to <see cref="MediaState.Failed"/>.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (_state == MediaState.Idle) throw new InvalidOperationException("The player has nothing open to fail.");
        _position = Position;
        _end.Stop();
        _state = MediaState.Failed;
        Error = reason;
        Raise();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _end.Dispose();
        Video.Clear();
        _media.Remove(this);
    }

    private HeadlessMediaSource Find(Uri source)
    {
        if (_platform.Options.MediaSources.TryGetValue(source, out var listed)) return listed;
        if (!source.IsFile) return new HeadlessMediaSource(TimeSpan.Zero, Failure: "The server can't be reached: the device is offline.");
        return File.Exists(source.LocalPath)
            ? _platform.Options.DefaultMediaSource
            : new HeadlessMediaSource(TimeSpan.Zero, Failure: "The file doesn't exist.");
    }

    private void Reset()
    {
        _generation++;
        _end.Stop();
        _source = null;
        Source = null;
        Error = null;
        _state = MediaState.Idle;
        _playWhenReady = false;
        _position = TimeSpan.Zero;
        _picture = -1;
        Video.Clear();
    }

    private void Anchor(TimeSpan position)
    {
        _startedAt = _platform.Time;
        _startedFrom = position;
    }

    private void ScheduleEnd()
    {
        if (IsLooping || _source is not { } source) return;
        var left = (source.Duration - Position) / _rate;
        _end.Start(left > TimeSpan.Zero ? left : TimeSpan.Zero);
    }

    private void ReachEnd()
    {
        if (_state != MediaState.Playing || _source is not { } source) return;
        if (IsLooping)
        {
            ScheduleEnd();
            return;
        }
        _position = source.Duration;
        _state = MediaState.Ended;
        RaiseNow();
    }

    // Told in posted work, as the system's notifications come: what the app changed itself reads changed at once.
    private void Raise() => _platform.Dispatcher.Post(() =>
    {
        if (!_disposed) RaiseNow();
    });

    // From posted work (opening, a timer) already.
    private void RaiseNow()
    {
        ChangedCount++;
        Changed?.Invoke();
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }
}

/// <summary>
/// A camera showing in a surface (<see cref="IMedia.StartCamera"/>): the test gives its pictures
/// (<see cref="Deliver"/>), from any thread as the system's capture thread would, and can make it stop on its own
/// (<see cref="Fail"/>).
/// </summary>
public sealed class HeadlessCameraSession : ICameraSession
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessMedia _media;
    private int _running = 1;

    internal HeadlessCameraSession(HeadlessPlatform platform, HeadlessMedia media, CameraDevice camera, VideoSurface target)
    {
        _platform = platform;
        _media = media;
        Camera = camera;
        Target = target;
    }

    /// <inheritdoc/>
    public CameraDevice Camera { get; }

    /// <inheritdoc/>
    public VideoSurface Target { get; }

    /// <inheritdoc/>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>
    /// The camera takes a picture of premultiplied BGRA <paramref name="pixels"/>, rows <c>width * 4</c> apart: written into
    /// <see cref="Target"/> while it runs. Any thread. Returns whether it ran.
    /// </summary>
    public bool Deliver(int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (!IsRunning) return false;
        Target.Write(width, height, pixels, width * 4);
        return true;
    }

    /// <summary>The system stops the camera (unplugged, taken by another app): <see cref="Stopped"/> is raised in posted work.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (Interlocked.Exchange(ref _running, 0) == 0) throw new InvalidOperationException("The camera isn't running.");
        Error = reason;
        _platform.Dispatcher.Post(() =>
        {
            _media.Remove(this);
            Stopped?.Invoke();
        });
    }

    public void Dispose()
    {
        _platform.Dispatcher.VerifyAccess();
        Interlocked.Exchange(ref _running, 0);
        _media.Remove(this);
    }
}

/// <summary>
/// A recorder of a made-up microphone: <see cref="IAudioRecorder.Stop"/> writes a small file (an MPEG-4 file type box
/// naming M4A, then the recorded length in milliseconds), the recorded length follows the platform's clock, the level
/// is the test's (<see cref="SetLevel"/>), and the test can make it fail (<see cref="Fail"/>).
/// </summary>
public sealed class HeadlessAudioRecorder : IAudioRecorder
{
    private readonly HeadlessPlatform _platform;
    private readonly HeadlessMedia _media;
    private TimeSpan _recorded;
    private TimeSpan _since;
    private AudioLevel _level = new(-30, -20);
    private bool _disposed;

    internal HeadlessAudioRecorder(HeadlessPlatform platform, HeadlessMedia media)
    {
        _platform = platform;
        _media = media;
    }

    /// <inheritdoc/>
    public RecorderState State { get; private set; }

    /// <inheritdoc/>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Duration => State == RecorderState.Recording ? _recorded + (_platform.Time - _since) : _recorded;

    /// <inheritdoc/>
    public AudioLevel Level => State == RecorderState.Recording ? _level : AudioLevel.Silence;

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Start(string path)
    {
        CheckUsable();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        if (State != RecorderState.Stopped) throw new InvalidOperationException("The recorder is recording already.");
        _media.CheckAllowed(PermissionKind.Microphone);
        if (!_platform.Options.HasMicrophone) throw new InvalidOperationException("The system has no microphone.");
        Path = path;
        Error = null;
        _recorded = TimeSpan.Zero;
        _since = _platform.Time;
        State = RecorderState.Recording;
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != RecorderState.Recording) return;
        _recorded = Duration;
        State = RecorderState.Paused;
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != RecorderState.Paused) return;
        _since = _platform.Time;
        State = RecorderState.Recording;
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        if (State == RecorderState.Stopped) return;
        _recorded = Duration;
        State = RecorderState.Stopped;
        Write(Path!, _recorded);
    }

    /// <summary>The level the microphone hears now.</summary>
    public void SetLevel(AudioLevel level) => _level = level;

    /// <summary>The system fails the recording (the microphone went away): it stops, its file removed, <see cref="Changed"/> raised in posted work.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (State == RecorderState.Stopped) throw new InvalidOperationException("The recorder isn't recording.");
        _recorded = Duration;
        State = RecorderState.Stopped;
        Error = reason;
        File.Delete(Path!);
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Changed?.Invoke();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (State != RecorderState.Stopped) Stop();
        _disposed = true;
        _media.Remove(this);
    }

    private static void Write(string path, TimeSpan recorded)
    {
        // ftyp: size 20, "ftyp", major brand "M4A ", minor version 0, compatible brand "isom"; then the length.
        byte[] header = [0, 0, 0, 20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', (byte)' ', 0, 0, 0, 0, (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
        using var file = File.Create(path);
        file.Write(header);
        Span<byte> length = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(length, (long)recorded.TotalMilliseconds);
        file.Write(length);
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }
}
