using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// Capturing the screens (<see cref="IPlatform.ScreenCapture"/>), played by the test: it sets the displays and
/// windows there are and what each shows (<see cref="SetSource"/>), plays the system taking a recording's frames
/// (<see cref="TakeFrames"/>), and ends recordings as the system would (<see cref="Remove"/>, <see cref="HeadlessScreenRecording.StopFromSystem"/>,
/// the permission taken away in <see cref="HeadlessPermissions.SetStatus"/>).
/// </summary>
/// <remarks>
/// <para>
/// As on macOS, everything needs <see cref="PermissionKind.ScreenRecording"/> granted (where the platform asks for
/// permissions, <see cref="HeadlessOptions.HasPermissions"/>), and fails with <see cref="PermissionRequiredException"/>
/// without it, showing no prompt. Unless the test sets others, there is one display, the main screen
/// (<see cref="HeadlessOptions.MainScreen"/> at <see cref="HeadlessOptions.Scale"/>), showing white.
/// </para>
/// <para>
/// The app's own windows are what the test adds with <see cref="CaptureWindow.IsOwn"/>: listed only when asked for.
/// The tasks complete in posted work, as the system answers on a thread of its own.
/// </para>
/// </remarks>
public sealed class HeadlessScreenCapture : IScreenCapture
{
    private readonly HeadlessPlatform _platform;
    private readonly Lock _lock = new();
    private readonly List<(CaptureSource Source, Bitmap Content)> _sources = new();
    private readonly List<HeadlessScreenRecording> _recordings = new();

    internal HeadlessScreenCapture(HeadlessPlatform platform)
    {
        _platform = platform;
        var main = platform.Options.MainScreen;
        var display = new CaptureDisplay("main", main, platform.Options.Scale, "main", IsMain: true);
        var (width, height) = display.PixelSize;
        _sources.Add((display, Solid(width, height, 255)));
    }

    /// <summary>The recordings going on now, in the order they started.</summary>
    public IReadOnlyList<HeadlessScreenRecording> Recordings
    {
        get
        {
            lock (_lock) return [.. _recordings];
        }
    }

    /// <summary>How many times the app captured an image (<see cref="CaptureAsync"/>), refused ones too.</summary>
    public int Captures { get; private set; }

    /// <inheritdoc/>
    public bool IsAllowed => _platform.Permissions is not { } permissions || permissions.Status(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    /// <summary>
    /// Adds a display or window, or changes what one of the same <see cref="CaptureSource.Id"/> is and shows: a later
    /// frame of a recording of it shows the new content. Displays are listed in the order added, windows front to
    /// back in the order added (the last added in front).
    /// </summary>
    /// <param name="source">The display or window.</param>
    /// <param name="content">What it shows: its <see cref="CaptureSource.PixelSize"/>, which stays while it is recorded.</param>
    public void SetSource(CaptureSource source, Bitmap content)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(content);
        if ((content.Width, content.Height) != source.PixelSize)
        {
            throw new ArgumentException(
                $"The {source.Kind.ToString().ToLowerInvariant()} is {source.PixelSize.Width}×{source.PixelSize.Height} pixels; its content is {content.Width}×{content.Height}.",
                nameof(content));
        }
        lock (_lock)
        {
            var i = _sources.FindIndex(s => s.Source.Id == source.Id);
            if (i >= 0 && _sources[i].Source.PixelSize != source.PixelSize && _recordings.Any(r => r.Source.Id == source.Id))
                throw new InvalidOperationException("A source being recorded keeps its size in pixels.");
            if (i >= 0) _sources[i] = (source, content);
            else _sources.Add((source, content));
        }
    }

    /// <summary>A display is disconnected or a window closes: recordings of it end (<see cref="RecordingEndReason.SourceClosed"/>).</summary>
    /// <returns>Whether it was there.</returns>
    public bool Remove(CaptureSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        HeadlessScreenRecording[] ending;
        lock (_lock)
        {
            if (_sources.RemoveAll(s => s.Source.Id == source.Id) == 0) return false;
            ending = [.. _recordings.Where(r => r.Source.Id == source.Id)];
        }
        foreach (var recording in ending) recording.EndFromSystem(RecordingEndReason.SourceClosed, null);
        return true;
    }

    /// <summary>
    /// The system takes a frame of each recording going on, of what its source shows now, on the calling thread:
    /// handed to the app in posted work (the latest only, as <see cref="ScreenRecording"/> says).
    /// </summary>
    /// <returns>How many frames were taken.</returns>
    public int TakeFrames()
    {
        HeadlessScreenRecording[] recordings;
        lock (_lock) recordings = [.. _recordings];
        var taken = 0;
        foreach (var recording in recordings)
        {
            if (ContentOf(recording.Source) is { } content && recording.Take(content, _platform.Time)) taken++;
        }
        return taken;
    }

    /// <inheritdoc/>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false)
    {
        _platform.Dispatcher.VerifyAccess();
        var answer = new TaskCompletionSource<CaptureSources>();
        if (Refusal() is { } refusal)
        {
            _platform.Dispatcher.Post(() => answer.SetException(refusal));
            return answer.Task;
        }
        List<CaptureDisplay> displays = [];
        List<CaptureWindow> windows = [];
        lock (_lock)
        {
            foreach (var (source, _) in _sources)
            {
                if (source is CaptureDisplay display) displays.Add(display);
                else if (source is CaptureWindow window && (includeOwnWindows || !window.IsOwn)) windows.Insert(0, window);
            }
        }
        // The main display first.
        displays.Sort((a, b) => b.IsMain.CompareTo(a.IsMain));
        var sources = new CaptureSources(displays, windows);
        _platform.Dispatcher.Post(() => answer.SetResult(sources));
        return answer.Task;
    }

    /// <inheritdoc/>
    /// <remarks>The image is the source's content, shrunk by area averaging when the options make it smaller.</remarks>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _platform.Dispatcher.VerifyAccess();
        options ??= new CaptureOptions();
        Captures++;
        var answer = new TaskCompletionSource<CapturedImage>();
        if (Refusal() is { } refusal)
        {
            _platform.Dispatcher.Post(() => answer.SetException(refusal));
            return answer.Task;
        }
        if (ContentOf(source) is not { } content)
        {
            _platform.Dispatcher.Post(() => answer.SetException(new CaptureSourceGoneException(source)));
            return answer.Task;
        }
        var (width, height) = options.SizeOf(source);
        var image = (width, height) == (content.Width, content.Height)
            ? new Bitmap(width, height, content.Pixels)
            : BitmapScaler.Downscale(content, width, height);
        var captured = new CapturedImage(image, source.Bounds.Size);
        _platform.Dispatcher.Post(() => answer.SetResult(captured));
        return answer.Task;
    }

    /// <inheritdoc/>
    /// <remarks>Frames come as the test takes them (<see cref="TakeFrames"/>), at most one per call.</remarks>
    public Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameReady);
        _platform.Dispatcher.VerifyAccess();
        options ??= new RecordingOptions();
        var answer = new TaskCompletionSource<ScreenRecording>();
        if (Refusal() is { } refusal)
        {
            _platform.Dispatcher.Post(() => answer.SetException(refusal));
            return answer.Task;
        }
        if (ContentOf(source) is null)
        {
            _platform.Dispatcher.Post(() => answer.SetException(new CaptureSourceGoneException(source)));
            return answer.Task;
        }
        var (width, height) = options.SizeOf(source);
        var recording = new HeadlessScreenRecording(this, source, options, width, height, _platform.Time, frameReady, ended);
        lock (_lock) _recordings.Add(recording);
        _platform.Dispatcher.Post(() => answer.SetResult(recording));
        return answer.Task;
    }

    internal Threading.Dispatcher Dispatcher => _platform.Dispatcher;

    /// <summary>The permission was changed: recordings end once it isn't granted.</summary>
    internal void PermissionChanged()
    {
        if (IsAllowed) return;
        HeadlessScreenRecording[] ending;
        lock (_lock) ending = [.. _recordings];
        foreach (var recording in ending) recording.EndFromSystem(RecordingEndReason.PermissionRevoked, null);
    }

    /// <summary>The app's run ended: recordings going on or starting stop, without telling the app.</summary>
    internal void EndWithRun()
    {
        HeadlessScreenRecording[] ending;
        lock (_lock) ending = [.. _recordings];
        foreach (var recording in ending) recording.EndRun();
    }

    internal void Stopped(HeadlessScreenRecording recording)
    {
        lock (_lock) _recordings.Remove(recording);
    }

    private PermissionRequiredException? Refusal() => IsAllowed ? null
        : new PermissionRequiredException(PermissionKind.ScreenRecording,
            "The user hasn't allowed the app to record the screen: ask with Permissions.RequestAsync(PermissionKind.ScreenRecording).");

    private Bitmap? ContentOf(CaptureSource source)
    {
        lock (_lock)
        {
            foreach (var (known, content) in _sources)
            {
                if (known.Id == source.Id) return content;
            }
            return null;
        }
    }

    private static Bitmap Solid(int width, int height, byte value) =>
        Bitmap.Create(width, height, value, static (pixels, value) => pixels.Fill(value));
}

/// <summary>A recording of the Headless screen capture: its frames come as the test takes them (<see cref="HeadlessScreenCapture.TakeFrames"/>).</summary>
public sealed class HeadlessScreenRecording : ScreenRecording
{
    private readonly HeadlessScreenCapture _capture;
    private readonly TimeSpan _start;

    internal HeadlessScreenRecording(HeadlessScreenCapture capture, CaptureSource source, RecordingOptions options, int width, int height,
        TimeSpan start, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended)
        : base(source, width, height, capture.Dispatcher, frameReady, ended)
    {
        _capture = capture;
        _start = start;
        Options = options;
    }

    /// <summary>The options the app started it with.</summary>
    public RecordingOptions Options { get; }

    /// <summary>Whether the system's capture was stopped (the recording ended, however it did).</summary>
    public bool CaptureStopped { get; private set; }

    /// <inheritdoc/>
    protected override void StopCapture()
    {
        CaptureStopped = true;
        _capture.Stopped(this);
    }

    internal bool Take(Bitmap content, TimeSpan now) =>
        WriteFrame(Source.Bounds.Size, now - _start, (content, FrameWidth, FrameHeight), static (pixels, state) =>
        {
            if ((state.content.Width, state.content.Height) == (state.FrameWidth, state.FrameHeight)) state.content.Pixels.CopyTo(pixels);
            else BitmapScaler.Downscale(state.content, state.FrameWidth, state.FrameHeight, pixels);
        });

    /// <summary>
    /// The user stops the recording from the system's own controls, or the system stops it (<paramref name="reason"/>):
    /// it ends in posted work.
    /// </summary>
    public void StopFromSystem(RecordingEndReason reason = RecordingEndReason.StoppedByUser, string? message = null)
    {
        if (reason == RecordingEndReason.Stopped) throw new ArgumentOutOfRangeException(nameof(reason), reason, "Only the app stops a recording that way.");
        End(reason, message);
    }

    internal void EndFromSystem(RecordingEndReason reason, string? message) => End(reason, message);

    internal void EndRun() => EndWithRun();
}
