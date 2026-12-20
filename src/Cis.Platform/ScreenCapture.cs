using System.Buffers;
using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// Capturing what the screens show (<see cref="IPlatform.ScreenCapture"/>): listing the displays and windows that can
/// be captured, one image of one of them, and recordings whose frames are handed to the app.
/// </summary>
/// <remarks>
/// <para>
/// Everything here needs the user's permission (<see cref="PermissionKind.ScreenRecording"/>): without it the calls
/// fail with <see cref="PermissionRequiredException"/> and show the system nothing, so the system never asks the user
/// on the app's behalf. The app asks, when the user starts what needs it, with <see cref="IPermissions.RequestAsync"/>.
/// On macOS the permission takes effect once the app runs again.
/// </para>
/// <para>
/// On macOS it is ScreenCaptureKit (macOS 14 and later; null before). On Windows it is <c>Windows.Graphics.Capture</c>:
/// <c>GraphicsCaptureItem</c> for a monitor or window, frames from a <c>Direct3D11CaptureFramePool</c>, the
/// capture's consent the system's own. On Linux it is the desktop portal's ScreenCast with PipeWire: there the system
/// lets only the user choose what is captured, so listing (<see cref="GetSourcesAsync"/>) shows the portal's chooser
/// and lists what the user chose in it (nothing where the user cancels), and the sources it gives are PipeWire streams.
/// That choice is the user's consent, so screen recording reads granted there; the portal tells nothing of a window
/// but its size (no title, app or process, and not whether it is the app's own), and the pointer shows as the
/// session the listing started has it, whatever <see cref="CaptureOptions.ShowsCursor"/> says.
/// </para>
/// <para>Called on the UI thread; the tasks complete there.</para>
/// </remarks>
public interface IScreenCapture
{
    /// <summary>Whether the user allows the app to capture the screens now; reads the permission, asks nothing.</summary>
    bool IsAllowed { get; }

    /// <summary>
    /// The displays (the main one first) and the windows on screen that can be captured: windows of the desktop's
    /// normal level, front to back, without the menu bar's, the Dock's and the desktop's own.
    /// </summary>
    /// <param name="includeOwnWindows">Whether the app's own windows are listed too (<see cref="CaptureWindow.IsOwn"/>).</param>
    /// <exception cref="PermissionRequiredException">(Through the task.) The user hasn't allowed screen recording.</exception>
    Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false);

    /// <summary>
    /// One image of what <paramref name="source"/> shows now: a display's whole screen, or a window's content, even
    /// where other windows cover it, without its shadow.
    /// </summary>
    /// <param name="source">A display or window <see cref="GetSourcesAsync"/> listed.</param>
    /// <param name="options">The image's largest size and whether it shows the pointer; null for the defaults.</param>
    /// <exception cref="PermissionRequiredException">(Through the task.) The user hasn't allowed screen recording.</exception>
    /// <exception cref="CaptureSourceGoneException">(Through the task.) The display or window is gone.</exception>
    /// <exception cref="InvalidOperationException">(Through the task.) The system couldn't capture it.</exception>
    Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null);

    /// <summary>
    /// Starts recording <paramref name="source"/>: frames come to <paramref name="frameReady"/> on the UI thread, the
    /// latest only (see <see cref="ScreenRecording"/>), until the app disposes of the recording or it ends on its own
    /// (<paramref name="ended"/>). The task completes once the system captures. Recordings going on or starting as
    /// the platform's run ends (after <see cref="IApplication.OnExiting"/>) are stopped then, without telling the app;
    /// the task of one starting then never completes.
    /// </summary>
    /// <param name="source">A display or window <see cref="GetSourcesAsync"/> listed.</param>
    /// <param name="options">The frames' rate and largest size, and whether they show the pointer; null for the defaults.</param>
    /// <param name="frameReady">Each frame, on the UI thread: valid as <see cref="ScreenRecording"/> says.</param>
    /// <param name="ended">
    /// Told on the UI thread when the recording ends, however it ends (<see cref="ScreenRecording.EndReason"/>), while
    /// the app runs.
    /// </param>
    /// <exception cref="PermissionRequiredException">(Through the task.) The user hasn't allowed screen recording.</exception>
    /// <exception cref="CaptureSourceGoneException">(Through the task.) The display or window is gone.</exception>
    /// <exception cref="InvalidOperationException">(Through the task.) The system couldn't start recording.</exception>
    Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null);
}

/// <summary>Whether a <see cref="CaptureSource"/> is a display or a window.</summary>
public enum CaptureSourceKind
{
    /// <summary>A display: everything a screen shows (<see cref="CaptureDisplay"/>).</summary>
    Display,

    /// <summary>One window, whatever covers it (<see cref="CaptureWindow"/>).</summary>
    Window,
}

/// <summary>
/// Something the screens show that can be captured, as the platform lists it (<see cref="IScreenCapture.GetSourcesAsync"/>):
/// a display or a window. The platform knows it by <see cref="Id"/>, which holds while it exists (a display connected,
/// a window open): a source listed earlier can be captured again later, and a capture of one gone fails.
/// </summary>
/// <param name="Id">
/// The platform's identity of it: on macOS the display's <c>CGDirectDisplayID</c> or the window's <c>CGWindowID</c>; on
/// Windows the monitor's or window's handle; on Linux the PipeWire stream's node.
/// </param>
/// <param name="Bounds">Where it is on the desktop, in logical units (as <see cref="Screen.Bounds"/>), when listed.</param>
/// <param name="Scale">Its pixels per logical unit: an image of it at full size is <see cref="Bounds"/> times this.</param>
public abstract record CaptureSource(string Id, Rect Bounds, float Scale)
{
    /// <summary>Whether it is a display or a window.</summary>
    public abstract CaptureSourceKind Kind { get; }

    /// <summary>Its size in pixels at full size: <see cref="Bounds"/> times <see cref="Scale"/>, rounded, at least one.</summary>
    public (int Width, int Height) PixelSize =>
        (Math.Max(1, (int)MathF.Round(Bounds.Width * Scale)), Math.Max(1, (int)MathF.Round(Bounds.Height * Scale)));
}

/// <summary>A display that can be captured: everything its screen shows.</summary>
/// <param name="ScreenId">The <see cref="Screen.Id"/> of its screen in <see cref="IPlatform.Screens"/>.</param>
/// <param name="IsMain">Whether it is the main screen, the one with the menu bar.</param>
public sealed record CaptureDisplay(string Id, Rect Bounds, float Scale, string ScreenId, bool IsMain) : CaptureSource(Id, Bounds, Scale)
{
    /// <inheritdoc/>
    public override CaptureSourceKind Kind => CaptureSourceKind.Display;
}

/// <summary>A window that can be captured: its content, whatever covers it.</summary>
/// <param name="Title">Its title: empty for one without (the system gives other apps' titles only with the permission).</param>
/// <param name="AppName">The name of the app it is of.</param>
/// <param name="AppIdentifier">The identifier of the app it is of (on macOS its bundle's); empty for one without.</param>
/// <param name="ProcessId">The process it is of.</param>
/// <param name="IsOwn">Whether it is one of this app's windows.</param>
public sealed record CaptureWindow(string Id, Rect Bounds, float Scale, string Title, string AppName, string AppIdentifier, int ProcessId, bool IsOwn)
    : CaptureSource(Id, Bounds, Scale)
{
    /// <inheritdoc/>
    public override CaptureSourceKind Kind => CaptureSourceKind.Window;
}

/// <summary>What can be captured (<see cref="IScreenCapture.GetSourcesAsync"/>).</summary>
/// <param name="Displays">The displays, the main one first.</param>
/// <param name="Windows">The windows on screen, front to back.</param>
public sealed record CaptureSources(IReadOnlyList<CaptureDisplay> Displays, IReadOnlyList<CaptureWindow> Windows);

/// <summary>How an image of a source is captured (<see cref="IScreenCapture.CaptureAsync"/>).</summary>
public record CaptureOptions
{
    /// <summary>The image's largest width in pixels: one larger is shrunk to it, its proportions kept; null for the source's own.</summary>
    public int? MaxWidth
    {
        get;
        init
        {
            if (value is <= 0) throw new ArgumentOutOfRangeException(nameof(MaxWidth), value, "A largest width is positive.");
            field = value;
        }
    }

    /// <summary>The image's largest height in pixels, as <see cref="MaxWidth"/>; null for the source's own.</summary>
    public int? MaxHeight
    {
        get;
        init
        {
            if (value is <= 0) throw new ArgumentOutOfRangeException(nameof(MaxHeight), value, "A largest height is positive.");
            field = value;
        }
    }

    /// <summary>Whether the image shows the pointer where it is.</summary>
    public bool ShowsCursor { get; init; }

    /// <summary>
    /// The size in pixels of an image of <paramref name="source"/>: its own (<see cref="CaptureSource.PixelSize"/>),
    /// shrunk to fit <see cref="MaxWidth"/> × <see cref="MaxHeight"/> with its proportions kept, never enlarged.
    /// </summary>
    public (int Width, int Height) SizeOf(CaptureSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (width, height) = source.PixelSize;
        return BitmapScaler.Fit(width, height, MaxWidth ?? width, MaxHeight ?? height);
    }
}

/// <summary>How a source is recorded (<see cref="IScreenCapture.StartRecordingAsync"/>): as an image is, at a rate.</summary>
public sealed record RecordingOptions : CaptureOptions
{
    /// <summary>The options of a recording that shows the pointer, at 30 frames a second.</summary>
    public RecordingOptions() => ShowsCursor = true;

    /// <summary>
    /// The most frames a second: frames come no more often, and only as the source changes (a still screen gives
    /// none). Above 0, at most 120.
    /// </summary>
    public double FramesPerSecond
    {
        get;
        init
        {
            if (!(value > 0 && value <= 120)) throw new ArgumentOutOfRangeException(nameof(FramesPerSecond), value, "A recording takes more than 0 and at most 120 frames a second.");
            field = value;
        }
    } = 30;
}

/// <summary>An image of a source (<see cref="IScreenCapture.CaptureAsync"/>).</summary>
/// <param name="Bitmap">The pixels, premultiplied RGBA in sRGB; the app's to keep.</param>
/// <param name="Size">The logical size it shows (the source's): <see cref="Bitmap"/>'s pixels over <see cref="Scale"/>.</param>
public sealed record CapturedImage(Bitmap Bitmap, Size Size)
{
    /// <summary>Its pixels per logical unit: the source's <see cref="CaptureSource.Scale"/>, or less for an image shrunk.</summary>
    public float Scale => Size.Width > 0 ? Bitmap.Width / Size.Width : 1;
}

/// <summary>A frame of a recording (<see cref="ScreenRecording"/>).</summary>
/// <param name="Bitmap">The pixels, premultiplied RGBA in sRGB: a frame of the recording's pool, valid as <see cref="ScreenRecording"/> says.</param>
/// <param name="Size">The logical size it shows: <see cref="Bitmap"/>'s pixels over <see cref="Scale"/>.</param>
/// <param name="Time">When the system took it, from the start of the recording.</param>
/// <param name="Number">Its number: the first frame taken is 1; a frame dropped leaves a gap.</param>
public readonly record struct ScreenFrame(Bitmap Bitmap, Size Size, TimeSpan Time, long Number)
{
    /// <summary>Its pixels per logical unit.</summary>
    public float Scale => Size.Width > 0 ? Bitmap.Width / Size.Width : 1;
}

/// <summary>Why a recording ended (<see cref="ScreenRecording.EndReason"/>).</summary>
public enum RecordingEndReason
{
    /// <summary>The app stopped it (<see cref="ScreenRecording.Dispose"/>).</summary>
    Stopped,

    /// <summary>The display was disconnected, or the window closed.</summary>
    SourceClosed,

    /// <summary>The user took screen recording away from the app (in the system's settings).</summary>
    PermissionRevoked,

    /// <summary>The user stopped it from the system's own controls (on macOS, the menu bar's recording indicator).</summary>
    StoppedByUser,

    /// <summary>The system stopped it for another reason (<see cref="ScreenRecording.EndMessage"/> says what).</summary>
    Failed,
}

/// <summary>The display or window to capture is gone: disconnected, or closed.</summary>
public sealed class CaptureSourceGoneException(CaptureSource source)
    : InvalidOperationException($"The {(source.Kind == CaptureSourceKind.Display ? "display" : "window")} {source.Id} to capture is gone.")
{
    /// <summary>The source that is gone.</summary>
    public CaptureSource CaptureSource { get; } = source;
}

/// <summary>
/// A recording of a display or window (<see cref="IScreenCapture.StartRecordingAsync"/>): the frames the system takes
/// are handed to the app on the UI thread, the latest only, until the app disposes of it or it ends on its own.
/// </summary>
/// <remarks>
/// <para>
/// Frames are taken on a thread of the system's, written into a frame of the recording's <see cref="BitmapPool"/> as
/// they come, and handed over on the UI thread: a frame taken while an earlier one waits for the UI thread takes its
/// place (<see cref="FramesDropped"/>), so a busy UI thread sees the latest frame rather than a queue of stale ones.
/// A steady recording allocates no frame's pixels: only a small <see cref="Bitmap"/> object per frame.
/// </para>
/// <para>
/// Lifetime: a frame handed over is valid while it is the latest, and after that for as long as something draws it
/// (an image showing it until it shows the next, see <see cref="BitmapPool"/>); then its pixels are a later frame's,
/// and reading or drawing it throws. To keep a frame, copy it (<c>new Bitmap(w, h, frame.Bitmap.Pixels)</c>) while it
/// is valid. The last frame stays valid for good once the recording ended.
/// </para>
/// <para>
/// For a platform backend: it derives from this, writes each frame the system takes with <see cref="WriteFrame"/> (on
/// any thread), says when the system ended the recording with <see cref="End"/> (on any thread), and stops the
/// system's capture in <see cref="StopCapture"/>, which runs once, on the UI thread, however the recording ends.
/// </para>
/// </remarks>
public abstract class ScreenRecording : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<ScreenFrame> _frameReady;
    private readonly Action<ScreenRecording>? _onEnded;
    private readonly BitmapPool _pool;
    private readonly Action _deliver;
    private readonly Lock _lock = new();
    // Guarded by _lock: the frame written and waiting for the UI thread, whether a delivery is posted, whether a frame
    // is being written (the pool is disposed by whichever of the writer and the end comes last), and whether the
    // recording ended (frames written after are dropped) or an end is posted.
    private ScreenFrame? _pending;
    private bool _posted;
    private bool _writing;
    private bool _ending;
    private bool _ended;
    private long _number;
    private long _dropped;

    /// <param name="source">What is recorded.</param>
    /// <param name="frameWidth">The frames' width, in pixels.</param>
    /// <param name="frameHeight">The frames' height, in pixels.</param>
    /// <param name="dispatcher">The UI thread's dispatcher, where frames are handed over.</param>
    /// <param name="frameReady">Each frame, on the UI thread.</param>
    /// <param name="ended">Told on the UI thread when the recording ends.</param>
    protected ScreenRecording(CaptureSource source, int frameWidth, int frameHeight, Dispatcher dispatcher, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(frameReady);
        Source = source;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        _dispatcher = dispatcher;
        _frameReady = frameReady;
        _onEnded = ended;
        // The latest frame, the one before it still drawn by the scene a renderer may be drawing, one waiting for the UI
        // thread and one being written: kept free beyond those, frames don't allocate.
        _pool = new BitmapPool(frameWidth, frameHeight, capacity: 4);
        _deliver = Deliver;
    }

    /// <summary>What is recorded.</summary>
    public CaptureSource Source { get; }

    /// <summary>The frames' width, in pixels.</summary>
    public int FrameWidth { get; }

    /// <summary>The frames' height, in pixels.</summary>
    public int FrameHeight { get; }

    /// <summary>Whether frames still come: false once the recording ended (<see cref="EndReason"/>). Read on the UI thread.</summary>
    public bool IsRecording => EndReason is null;

    /// <summary>Why the recording ended; null while it records. Read on the UI thread.</summary>
    public RecordingEndReason? EndReason { get; private set; }

    /// <summary>What the system said as it ended the recording (for <see cref="RecordingEndReason.Failed"/>); null when it said nothing.</summary>
    public string? EndMessage { get; private set; }

    /// <summary>The latest frame handed over; null before the first. Read on the UI thread.</summary>
    public ScreenFrame? LatestFrame { get; private set; }

    /// <summary>How many frames were handed over.</summary>
    public long FramesDelivered { get; private set; }

    /// <summary>How many frames the system took that a later one replaced before the UI thread took them.</summary>
    public long FramesDropped => Interlocked.Read(ref _dropped);

    /// <summary>How many buffers the recording's frames were made of: in a steady recording, it stops growing.</summary>
    public int FrameBuffersCreated => _pool.Created;

    /// <summary>Stops the recording (<see cref="RecordingEndReason.Stopped"/>) unless it ended already. Called on the UI thread.</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        Finish(RecordingEndReason.Stopped, null);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Stops the system's capture and lets go of what it holds: called once, on the UI thread, however the recording
    /// ends (the app disposing of it, or <see cref="End"/>). Frames written after are dropped.
    /// </summary>
    protected abstract void StopCapture();

    /// <summary>
    /// Ends the recording as the platform's run ends, once the app was told it is exiting (or failed): stops the
    /// system's capture as <see cref="Dispose"/> does, as <see cref="RecordingEndReason.Stopped"/>, without telling the
    /// app, whose run is over. Called on the UI thread; nothing if it ended already.
    /// </summary>
    protected void EndWithRun() => Finish(RecordingEndReason.Stopped, null, tell: false);

    /// <summary>
    /// Writes a frame the system took into a frame of the recording's pool and hands it to the UI thread, in place of
    /// one still waiting there. Callable on any thread, one at a time.
    /// </summary>
    /// <param name="size">The logical size the frame shows.</param>
    /// <param name="time">When the system took it, from the start of the recording.</param>
    /// <param name="state">What <paramref name="fill"/> reads.</param>
    /// <param name="fill">Writes the frame's premultiplied RGBA pixels (<see cref="FrameWidth"/> × <see cref="FrameHeight"/>).</param>
    /// <returns>False once the recording ended: nothing was written.</returns>
    protected bool WriteFrame<TState>(Size size, TimeSpan time, TState state, SpanAction<byte, TState> fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        Bitmap? replaced;
        lock (_lock)
        {
            if (_ended || _ending) return false;
            replaced = _pending?.Bitmap;
            _pending = null;
            _writing = true;
        }
        Bitmap? bitmap = null;
        try
        {
            if (replaced is not null)
            {
                _pool.Return(replaced);
                Interlocked.Increment(ref _dropped);
            }
            bitmap = _pool.Rent(state, fill);
        }
        finally
        {
            if (bitmap is null) Written(null, size, time);
        }
        return Written(bitmap, size, time);
    }

    // Ends a write: hands the frame over unless the recording ended meanwhile.
    private bool Written(Bitmap? bitmap, Size size, TimeSpan time)
    {
        bool post;
        lock (_lock)
        {
            _writing = false;
            if (bitmap is null || _ended || _ending)
            {
                if (bitmap is not null) _pool.Return(bitmap);
                if (_ended) _pool.Dispose();
                return false;
            }
            _pending = new ScreenFrame(bitmap, size, time, ++_number);
            post = !_posted;
            _posted = true;
        }
        if (post) _dispatcher.Post(_deliver);
        return true;
    }

    /// <summary>
    /// Says the system ended the recording (the source went away, the permission was taken away, the user stopped it):
    /// it ends on the UI thread, which stops the capture (<see cref="StopCapture"/>) and tells the app. Callable on any
    /// thread; only the first end counts.
    /// </summary>
    protected void End(RecordingEndReason reason, string? message = null)
    {
        lock (_lock)
        {
            if (_ended || _ending) return;
            _ending = true;
        }
        _dispatcher.Post(() => Finish(reason, message));
    }

    private void Deliver()
    {
        ScreenFrame frame;
        lock (_lock)
        {
            _posted = false;
            if (_ended || _pending is not { } pending) return;
            frame = pending;
            _pending = null;
        }
        var previous = LatestFrame;
        LatestFrame = frame;
        FramesDelivered++;
        try
        {
            _frameReady(frame);
        }
        finally
        {
            // Handed back after the app had the new one, so what showed the old shows the new before the old goes.
            if (previous is { } old) _pool.Return(old.Bitmap);
        }
    }

    private void Finish(RecordingEndReason reason, string? message, bool tell = true)
    {
        Bitmap? waiting;
        bool writing;
        lock (_lock)
        {
            if (_ended) return;
            _ended = true;
            writing = _writing;
            waiting = _pending?.Bitmap;
            _pending = null;
        }
        if (waiting is not null) _pool.Return(waiting);
        EndReason = reason;
        EndMessage = message;
        try
        {
            StopCapture();
        }
        finally
        {
            // The latest frame is never returned, so it stays the app's; the pool's free buffers go (once a frame being
            // written is done with it).
            if (!writing) _pool.Dispose();
            if (tell) _onEnded?.Invoke(this);
        }
    }
}
