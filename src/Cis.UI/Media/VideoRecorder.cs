using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.UI;

/// <summary>Where a <see cref="VideoRecorder"/> is with a recording.</summary>
public enum VideoRecorderState
{
    /// <summary>Not recording: before the first, or once one is finished or failed.</summary>
    Stopped,

    /// <summary>Waiting for the first picture, with which the video starts.</summary>
    Starting,

    /// <summary>Recording.</summary>
    Recording,

    /// <summary>Paused: nothing that comes is recorded, and the video goes on without a gap.</summary>
    Paused,

    /// <summary>Stopped, the encoder writing the rest of the file; the file is whole once this is over.</summary>
    Finishing,
}

/// <summary>
/// Records pictures into a video file for the app (H.264 in an <c>.mp4</c>, the platform's <see cref="IVideoWriter"/>), a
/// camera's or a player's (<see cref="Start(string, VideoSurface, bool)"/>), or a display's or window's
/// (<see cref="Start(string, CaptureSource, RecordingOptions?, bool)"/>), with the microphone's sound if asked. What it does is
/// in signals a view binds to: <see cref="State"/>, <see cref="Duration"/>, <see cref="Error"/>, <see cref="Path"/>. Used on
/// the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The microphone and the screen need the user's permission, which a recorder never asks for: without it nothing is recorded
/// and <see cref="Error"/> says so; the app asks first (<see cref="PermissionCenter.RequestAsync"/>).
/// </para>
/// <para>
/// A camera's pictures are encoded on its own thread, never on the UI thread; an encoder that can't keep up has pictures left
/// out (<see cref="FramesDropped"/>). Recording ends by itself, the file finished, when the display or window recorded goes
/// away; a camera that stops leaves the last picture standing until the app stops the recording.
/// </para>
/// <para>
/// Made in a block with <c>UseVideoRecorder</c>, it belongs to the block (a recording going on is finished as the block goes,
/// and the app's end waits for it) and comes to life when its window opens.
/// </para>
/// </remarks>
public sealed class VideoRecorder : IDisposable
{
    /// <summary>How often <see cref="Duration"/> follows the recording.</summary>
    public static readonly TimeSpan DurationInterval = TimeSpan.FromMilliseconds(100);

    // The microphone's format in a video: what every AAC encoder takes, and a voice needs no more channels.
    private static readonly AudioFormat s_sound = new(48000, 1);

    // How far the sound may fall behind the clock before silence fills the gap (a microphone that hiccuped).
    private static readonly TimeSpan s_longestGap = TimeSpan.FromMilliseconds(80);

    private readonly Signal<VideoRecorderState> _state = new(VideoRecorderState.Stopped);
    private readonly Signal<TimeSpan> _duration = new(TimeSpan.Zero);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<string?> _path = new(null);
    private Application? _app;
    private Action? _startWhenAttached;
    private DispatcherTimer? _ticker;
    private bool _attached;
    private Take? _take;
    private Task _finished = Task.CompletedTask;
    private bool _disposed;

    /// <summary>A recorder of <paramref name="app"/>'s platform, not recording. Dispose it when done.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    public VideoRecorder(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _ = app.Platform;
        Attach(app);
    }

    // One that comes to life when its window opens (UseVideoRecorder).
    internal VideoRecorder()
    {
    }

    /// <summary>Where it is with a recording. Tracked.</summary>
    public IReadOnlySignal<VideoRecorderState> State => _state;

    /// <summary>How long the recording going on (or the last) is, pauses left out. Tracked.</summary>
    public IReadOnlySignal<TimeSpan> Duration => _duration;

    /// <summary>Why the last recording didn't start, or failed, its file removed; else null. Tracked.</summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>The file recorded into now, or last; null before the first recording. Tracked.</summary>
    public IReadOnlySignal<string?> Path => _path;

    /// <summary>Whether it records now: <see cref="State"/> is <see cref="VideoRecorderState.Recording"/>. Tracked.</summary>
    public bool IsRecording => _state.Value == VideoRecorderState.Recording;

    /// <summary>The pictures of the recording going on (or the last) left out, as the encoder was behind.</summary>
    public long FramesDropped { get => field + (_take?.Writer?.FramesDropped ?? 0); private set; }

    /// <summary>
    /// Records the pictures written into <paramref name="source"/> (a <see cref="CameraFeed.Video"/>, a
    /// <see cref="MediaPlayer.Video"/>) into <paramref name="path"/>, a full path of an <c>.mp4</c> file, replaced if it
    /// exists, finishing a recording going on first. It starts with the next picture; before the window opens, once it does.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="source">Where the pictures are written.</param>
    /// <param name="microphone">Whether the microphone's sound goes with them.</param>
    /// <exception cref="ArgumentException">The path isn't a full path.</exception>
    public void Start(string path, VideoSurface source, bool microphone = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        Begin(path, microphone, take => take.Follow(source));
    }

    /// <summary>
    /// Records a display or window (<see cref="ScreenCaptureCenter.GetSourcesAsync"/>) into <paramref name="path"/>, as
    /// <see cref="Start(string, VideoSurface, bool)"/> does.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="source">What is recorded.</param>
    /// <param name="options">The size, the pictures a second (30 unless given), whether the pointer shows.</param>
    /// <param name="microphone">Whether the microphone's sound goes with it.</param>
    /// <exception cref="ArgumentException">The path isn't a full path.</exception>
    public void Start(string path, CaptureSource source, RecordingOptions? options = null, bool microphone = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        Begin(path, microphone, take => take.Follow(source, options ?? new RecordingOptions { FramesPerSecond = 30 }));
    }

    /// <summary>Pauses the recording; <see cref="Resume"/> goes on into the same file. Does nothing unless recording.</summary>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state.Peek() != VideoRecorderState.Recording || _take is not { } take) return;
        take.Pause();
        _duration.Value = take.Length;
        _state.Value = VideoRecorderState.Paused;
    }

    /// <summary>Goes on recording after <see cref="Pause"/>. Does nothing unless paused.</summary>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state.Peek() != VideoRecorderState.Paused || _take is not { } take) return;
        take.Resume();
        _state.Value = VideoRecorderState.Recording;
        _ticker?.Start(DurationInterval);
    }

    /// <summary>
    /// Ends the recording. The task completes on the UI thread once the file is whole (<see cref="State"/> is stopped then), or
    /// failed, which <see cref="Error"/> says; it never fails itself. Done at once when nothing is recorded; a recording that
    /// had no picture yet leaves no file. Once disposed, waits for the file it was finishing, as an app that moves it does.
    /// </summary>
    public Task StopAsync()
    {
        _startWhenAttached = null;
        End(null);
        return _finished;
    }

    /// <summary>Finishes a recording going on, for good.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _startWhenAttached = null;
        End(null);
        _disposed = true;
        _ticker?.Dispose();
    }

    /// <summary>Gives it the app, and starts recording if the app asked before; null for a window opened on a platform directly, where it records nothing.</summary>
    internal void Attach(Application? app)
    {
        if (_disposed || _attached) return;
        _attached = true;
        _app = app;
        _ticker = app?.Dispatcher.CreateTimer(Tick);
        var start = _startWhenAttached;
        _startWhenAttached = null;
        start?.Invoke();
    }

    private void Begin(string path, bool microphone, Action<Take> follow)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_attached)
        {
            _startWhenAttached = () => Begin(path, microphone, follow);
            return;
        }
        End(null);
        _path.Value = path;
        _error.Value = null;
        _duration.Value = TimeSpan.Zero;
        FramesDropped = 0;
        if (_app is not { } app || app.Platform.Media is not { } media)
        {
            _error.Value = _app is null ? "The window belongs to no app, whose end a recording's file waits for." : "This platform records no video.";
            _state.Value = VideoRecorderState.Stopped;
            return;
        }
        var take = new Take(this, app, media, path, microphone);
        _take = take;
        _state.Value = VideoRecorderState.Starting;
        try
        {
            if (microphone) take.Listen();
            follow(take);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            if (ReferenceEquals(_take, take)) End(e.Message);
        }
    }

    // Ends the take going on, finishing its file; with an error, its file goes and the error is shown.
    private void End(string? error)
    {
        if (_take is not { } take) return;
        _take = null;
        _ticker?.Stop();
        _duration.Value = take.Length;
        if (error is not null || take.Writer is null)
        {
            take.Drop();
            _error.Value = error;
            _state.Value = VideoRecorderState.Stopped;
            return;
        }
        var finishing = take.Finish();
        FramesDropped = take.Writer.FramesDropped;
        _app!.FinishingVideo(finishing);
        _state.Value = VideoRecorderState.Finishing;
        _finished = _app.Dispatcher.Complete(finishing.ContinueWith(
            static done => done.Exception?.GetBaseException().Message, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default),
            message =>
            {
                // Another recording may have started meanwhile, or the block be gone.
                if (!_disposed && _take is null && _state.Peek() == VideoRecorderState.Finishing)
                {
                    _error.Value = message;
                    _state.Value = VideoRecorderState.Stopped;
                }
                return true;
            });
    }

    private void Started(Take take)
    {
        if (!ReferenceEquals(_take, take)) return;
        _state.Value = VideoRecorderState.Recording;
        _ticker?.Start(DurationInterval);
    }

    private void Failed(Take take, string? error)
    {
        if (ReferenceEquals(_take, take)) End(error);
    }

    private void Tick()
    {
        if (_disposed || _take is not { } take || _state.Peek() != VideoRecorderState.Recording) return;
        _duration.Value = take.Length;
        _ticker?.Start(DurationInterval);
    }

    /// <summary>
    /// One recording: takes the pictures and the sound on the threads they come on, writes them by one clock that starts with
    /// the first picture, and leaves pauses out.
    /// </summary>
    private sealed class Take(VideoRecorder recorder, Application app, IMedia media, string path, bool microphone)
    {
        private readonly Lock _lock = new();
        private readonly Lock _writing = new();
        private readonly TimeProvider _clock = app.Dispatcher.Time;
        // The clock's reading the video starts at, moved on by each pause; null until the first picture.
        private long? _origin;
        private long? _pausedAt;
        private long _soundFrames;
        private bool _ended;
        private bool _starting;
        private double _framesPerSecond = 30;
        private VideoSurface? _surface;
        private IAudioInput? _microphone;
        private ScreenRecorder? _screen;
        private bool _screenEnded;
        private byte[] _screenPixels = [];
        private bool _screenBusy;
        private (int Width, int Height) _size;

        public IVideoWriter? Writer { get; private set; }

        /// <summary>How long the video is by now.</summary>
        public TimeSpan Length
        {
            get
            {
                lock (_lock) return Now;
            }
        }

        // Under the lock.
        private TimeSpan Now => _origin is { } origin ? _clock.GetElapsedTime(origin, _pausedAt ?? _clock.GetTimestamp()) : TimeSpan.Zero;

        // A microphone unplugged leaves the video silent from there: the pictures go on.
        public void Listen() => _microphone = media.OpenMicrophone(s_sound, Heard);

        public void Follow(VideoSurface surface)
        {
            _surface = surface;
            surface.Changed += PictureCame;
            // One already there, of a camera showing: the video starts with it.
            if (surface.PictureSize is { } size) Open(size);
        }

        public void Follow(CaptureSource source, RecordingOptions options)
        {
            _framesPerSecond = options.FramesPerSecond;
            app.Dispatcher.Observe(RecordScreenAsync(source, options));
        }

        private async Task RecordScreenAsync(CaptureSource source, RecordingOptions options)
        {
            ScreenRecorder screen;
            try
            {
                screen = await app.ScreenCapture.RecordAsync(source, options, ScreenCame);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                recorder.Failed(this, e.Message);
                return;
            }
            if (_screenEnded)
            {
                screen.Dispose();
                return;
            }
            _screen = screen;
            // The display or window went away, or the user stopped it: the recording ends with it, whole.
            _ = Reactive.Reactive.Follow(() => screen.EndReason, reason =>
            {
                if (reason is { } ended && !_screenEnded)
                    recorder.Failed(this, Writer is null || ended == RecordingEndReason.Failed ? screen.EndMessage ?? "The recording ended before its first picture." : null);
            });
        }

        // A camera's picture, on the thread that wrote it.
        private void PictureCame(VideoSurface surface)
        {
            if (Writer is null)
            {
                lock (_lock)
                {
                    if (_ended || _starting) return;
                    _starting = true;
                }
                app.Dispatcher.Post(() =>
                {
                    lock (_lock) _starting = false;
                    if (Writer is null && !_ended && surface.PictureSize is { } size) Open(size);
                });
                return;
            }
            _ = surface.Read(this, static (frame, take) => take.Write(frame.Pixels, frame.Width, frame.Height, frame.Stride));
        }

        // The first picture's size is known: opens the file, on the UI thread, and writes that picture.
        private void Open((int Width, int Height) size)
        {
            IVideoWriter writer;
            try
            {
                writer = media.CreateVideoWriter(path, new VideoWriterOptions
                {
                    Width = size.Width,
                    Height = size.Height,
                    FramesPerSecond = _framesPerSecond,
                    Audio = microphone ? s_sound : null,
                });
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException)
            {
                recorder.Failed(this, e.Message);
                return;
            }
            lock (_lock) _origin = _clock.GetTimestamp();
            _size = size;
            Writer = writer;
            if (_surface is { } surface) PictureCame(surface);
            recorder.Started(this);
        }

        private void Write(ReadOnlySpan<byte> pixels, int width, int height, int stride)
        {
            if (Writer is not { } writer) return;
            if ((width, height) != _size)
            {
                app.Dispatcher.Post(() => recorder.Failed(this, "The pictures changed size while recording."));
                return;
            }
            // The first is written on the UI thread while the next may come on the camera's: one at a time, in order.
            lock (_writing)
            {
                TimeSpan now;
                lock (_lock)
                {
                    if (_ended || _pausedAt is not null) return;
                    now = Now;
                }
                _ = writer.WritePicture(pixels, stride, now);
            }
        }

        // The screen's frame, on the UI thread: copied, then turned around and encoded on the thread pool, one at a time.
        private void ScreenCame(ScreenFrame frame)
        {
            if (_screenEnded) return;
            var bitmap = frame.Bitmap;
            if (Writer is null) Open((bitmap.Width, bitmap.Height));
            if (Writer is null || _screenBusy) return;
            if (_screenPixels.Length != bitmap.Pixels.Length) _screenPixels = new byte[bitmap.Pixels.Length];
            bitmap.Pixels.CopyTo(_screenPixels);
            _screenBusy = true;
            var (width, height) = (bitmap.Width, bitmap.Height);
            app.Dispatcher.Observe(Task.Run(() =>
            {
                SwapRedAndBlue(_screenPixels);
                Write(_screenPixels, width, height, width * 4);
                Volatile.Write(ref _screenBusy, false);
            }));
        }

        // The microphone's samples, on its thread, kept beside the pictures: what it heard before the first picture is left
        // out, and where it fell behind the clock silence goes first.
        private void Heard(ReadOnlySpan<float> samples, TimeSpan time)
        {
            if (Writer is not { } writer) return;
            long gap;
            lock (_lock)
            {
                if (_ended || _pausedAt is not null || _origin is null) return;
                gap = s_sound.FramesIn(Now) - samples.Length - _soundFrames;
                if (gap < s_sound.FramesIn(s_longestGap)) gap = 0;
                _soundFrames += gap + samples.Length;
            }
            Span<float> silence = stackalloc float[1024];
            silence.Clear();
            for (; gap > 0; gap -= silence.Length) writer.WriteSound(silence[..(int)Math.Min(gap, silence.Length)]);
            writer.WriteSound(samples);
        }

        public void Pause()
        {
            lock (_lock) _pausedAt ??= _clock.GetTimestamp();
        }

        public void Resume()
        {
            lock (_lock)
            {
                if (_pausedAt is not { } paused) return;
                _origin += _clock.GetTimestamp() - paused;
                _pausedAt = null;
            }
        }

        /// <summary>Ends it, finishing the file.</summary>
        public Task Finish()
        {
            var end = Release();
            var writer = Writer!;
            return FinishAsync(writer, end);
        }

        /// <summary>Ends it without a file.</summary>
        public void Drop()
        {
            _ = Release();
            Writer?.Dispose();
        }

        private static async Task FinishAsync(IVideoWriter writer, TimeSpan end)
        {
            try
            {
                await writer.FinishAsync(end).ConfigureAwait(false);
            }
            finally
            {
                writer.Dispose();
            }
        }

        // Stops the pictures and the sound.
        private TimeSpan Release()
        {
            TimeSpan end;
            lock (_lock)
            {
                end = Now;
                _ended = true;
            }
            _screenEnded = true;
            if (_surface is { } surface) surface.Changed -= PictureCame;
            _microphone?.Dispose();
            _screen?.Dispose();
            return end;
        }
    }

    /// <summary>Turns RGBA pixels into BGRA ones, or back.</summary>
    internal static void SwapRedAndBlue(Span<byte> pixels)
    {
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels);
        var i = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            var step = System.Numerics.Vector<uint>.Count;
            var greenAndAlpha = new System.Numerics.Vector<uint>(0xFF00FF00);
            var low = new System.Numerics.Vector<uint>(0xFF);
            for (; i <= words.Length - step; i += step)
            {
                var v = new System.Numerics.Vector<uint>(words[i..]);
                ((v & greenAndAlpha) | ((v & low) << 16) | ((v >> 16) & low)).CopyTo(words[i..]);
            }
        }
        for (; i < words.Length; i++)
        {
            var v = words[i];
            words[i] = (v & 0xFF00FF00) | ((v & 0xFF) << 16) | ((v >> 16) & 0xFF);
        }
    }
}
