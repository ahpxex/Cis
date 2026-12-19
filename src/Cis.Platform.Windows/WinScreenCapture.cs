using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// Capturing the screens (<see cref="IScreenCapture"/>) with <c>Windows.Graphics.Capture</c>: an item made of a monitor
/// or window, frames written into a free-threaded Direct3D 11 frame pool, copied into a texture the CPU reads, and made
/// into premultiplied RGBA on the thread the frame arrives on.
/// </summary>
/// <remarks>
/// <para>
/// Windows asks a desktop app's user nothing to capture the screens: the system shows a colored border around what is
/// captured instead (<see cref="WinPermissions"/> reads screen recording as allowed). An image asks to go without the
/// border, which the system grants only where the user let the app capture without it, and ignores otherwise; a
/// recording keeps it, as the user's sign that the screen is being recorded.
/// </para>
/// <para>
/// A source is known by its handle (<see cref="CaptureSource.Id"/>): a monitor's <c>HMONITOR</c>, a window's
/// <c>HWND</c>. Each capture makes its item anew of the handle, so a source listed earlier captures what it is now
/// (moved, resized), and one gone (a window closed, a monitor disconnected) fails.
/// </para>
/// <para>
/// The frames come at the source's own pixels. Where the size asked for is smaller, a frame is shrunk to fit it by
/// area averaging, its proportions kept, and centered; a window grown during a recording shrinks to fit the frames,
/// and one shrunk shows at its own size in the middle of them (the system's capture doesn't enlarge, nor does this).
/// </para>
/// <para>
/// The frames are taken on the system's threads, the Direct3D device shared by every capture of the app (made on the
/// first, made anew once lost), with its multithread protection on.
/// </para>
/// </remarks>
internal sealed unsafe class WinScreenCapture(WinPlatform platform) : IScreenCapture
{
    /// <summary>How long an image waits for the system's first frame of its source.</summary>
    private static readonly TimeSpan s_firstFrame = TimeSpan.FromSeconds(5);

    private static readonly Lazy<bool> s_supported = new(ReadSupported);

    // The captures going on, which the run's end stops, and the device they share: under the lock (frames arrive on the
    // system's threads, and a lost device is replaced there).
    private readonly Lock _lock = new();
    private readonly HashSet<WinScreenRecording> _live = new();
    private readonly HashSet<ImageCapture> _images = new();
    private CaptureDevice? _device;

    /// <summary>Whether this Windows captures with <c>Windows.Graphics.Capture</c> (free-threaded frame pools came in Windows 10 1903).</summary>
    public static bool IsSupported => s_supported.Value;

    /// <inheritdoc/>
    /// <remarks>Always: Windows asks a desktop app's user nothing (see the remarks).</remarks>
    public bool IsAllowed => WinPermissions.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    /// <inheritdoc/>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false)
    {
        platform.Dispatcher.VerifyAccess();
        try
        {
            return Task.FromResult(WinCaptureSources.List(includeOwnWindows));
        }
        catch (WindowsException e)
        {
            return Task.FromException<CaptureSources>(new InvalidOperationException($"Windows couldn't list what can be captured: {e.Message}", e));
        }
    }

    /// <inheritdoc/>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        platform.Dispatcher.VerifyAccess();
        options ??= new CaptureOptions();
        var image = new ImageCapture(this, source, options);
        try
        {
            image.Start();
        }
        catch (Exception e) when (e is WindowsException or CaptureSourceGoneException or InvalidOperationException)
        {
            image.Dispose();
            return Task.FromException<CapturedImage>(e is WindowsException ? Failure(e, source) : e);
        }
        return image.Task;
    }

    /// <inheritdoc/>
    public Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameReady);
        platform.Dispatcher.VerifyAccess();
        options ??= new RecordingOptions();
        WgcCapture? capture = null;
        try
        {
            capture = WgcCapture.Open(this, source, buffers: 2, options.ShowsCursor, borderless: false, options.FramesPerSecond);
            var (width, height) = WinCaptureSources.FitWithin(capture.ContentSize.Width, capture.ContentSize.Height, options);
            var recording = new WinScreenRecording(this, platform, source, capture, width, height, frameReady, ended, options.FramesPerSecond);
            capture = null;
            lock (_lock) _live.Add(recording);
            try
            {
                recording.Start();
            }
            catch
            {
                recording.Dispose();
                throw;
            }
            return Task.FromResult<ScreenRecording>(recording);
        }
        catch (Exception e) when (e is WindowsException or CaptureSourceGoneException or InvalidOperationException)
        {
            capture?.Close();
            return Task.FromException<ScreenRecording>(e is WindowsException ? Failure(e, source) : e);
        }
    }

    /// <summary>
    /// The platform's run ended, the app told it is exiting: recordings going on stop without telling the app, and an
    /// image still waiting for its frame stops (its task never completes, as nothing runs on the UI thread now). On the
    /// UI thread.
    /// </summary>
    internal void EndWithRun()
    {
        WinScreenRecording[] live;
        ImageCapture[] images;
        lock (_lock)
        {
            live = [.. _live];
            images = [.. _images];
            _images.Clear();
        }
        foreach (var recording in live) recording.EndRun();
        foreach (var image in images) image.Dispose();
        lock (_lock)
        {
            _device?.Release();
            _device = null;
        }
    }

    internal void Closed(WinScreenRecording recording)
    {
        lock (_lock) _live.Remove(recording);
    }

    /// <summary>The device captures are made on, with a use the caller ends (<see cref="CaptureDevice.Release"/>): the shared one, or a new one where it was lost.</summary>
    internal CaptureDevice RentDevice()
    {
        lock (_lock)
        {
            if (_device is null || _device.IsLost)
            {
                _device?.Release();
                _device = CaptureDevice.Create();
            }
            _device.AddUse();
            return _device;
        }
    }

    /// <summary>What a failure of Windows' own (a call that failed) says to the app.</summary>
    internal static Exception Failure(Exception failure, CaptureSource source)
    {
        if (!WinCaptureSources.Exists(source)) return new CaptureSourceGoneException(source);
        return new InvalidOperationException($"Windows couldn't capture the {(source.Kind == CaptureSourceKind.Display ? "display" : "window")}: {failure.Message}", failure);
    }

    private static bool ReadSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return false;
        try
        {
            var statics = Toasts.Factory<IGraphicsCaptureSessionStatics>(GraphicsCapture.SessionClass, IGraphicsCaptureSessionStatics.IID);
            try
            {
                byte supported = 0;
                return statics->IsSupported(&supported) >= 0 && supported != 0;
            }
            finally
            {
                Com.Release(ref statics);
            }
        }
        catch (WindowsException)
        {
            return false;
        }
    }

    /// <summary>One image of a source: a capture started for its first frame, then closed.</summary>
    private sealed class ImageCapture(WinScreenCapture owner, CaptureSource source, CaptureOptions options) : IDisposable
    {
        private readonly TaskCompletionSource<CapturedImage> _done = new();
        private WgcCapture? _capture;
        private Timer? _timeout;
        private int _answered;

        public Task<CapturedImage> Task => _done.Task;

        public void Start()
        {
            if (source.Kind == CaptureSourceKind.Window && WinCaptureSources.HandleOf(source) is { } window && IsIconic(window) != 0)
                throw new InvalidOperationException("The window is minimized: it shows nothing to capture.");
            lock (owner._lock) owner._images.Add(this);
            _capture = WgcCapture.Open(owner, source, buffers: 1, options.ShowsCursor, borderless: true, framesPerSecond: null);
            _capture.FrameArrived = OnFrame;
            _capture.SourceClosed = () => Answer(null, new CaptureSourceGoneException(source));
            _capture.Failed = e => Answer(null, Failure(e, source));
            _timeout = new Timer(_ => Answer(null, WinCaptureSources.Exists(source)
                ? new InvalidOperationException($"Windows sent no frame of the {(source.Kind == CaptureSourceKind.Display ? "display" : "window")} in {s_firstFrame.TotalSeconds:0} s.")
                : new CaptureSourceGoneException(source)), null, s_firstFrame, Timeout.InfiniteTimeSpan);
            _capture.Start();
        }

        /// <summary>The first frame, on the system's thread: made into the image, at the size asked for.</summary>
        private void OnFrame(in WgcFrame frame)
        {
            if (Volatile.Read(ref _answered) != 0) return;
            var (width, height) = WinCaptureSources.FitWithin(frame.Width, frame.Height, options);
            var bitmap = Bitmap.Create(width, height, (frame, width, height), static (pixels, state) => state.frame.WriteFitted(pixels, state.width, state.height));
            Answer(new CapturedImage(bitmap, new Size(frame.Width / frame.Scale, frame.Height / frame.Scale)), null);
        }

        /// <summary>Completes the task with the image or the failure, once, on the UI thread, closing the capture there.</summary>
        private void Answer(CapturedImage? image, Exception? failure)
        {
            if (Interlocked.Exchange(ref _answered, 1) != 0) return;
            owner.Post(() =>
            {
                Dispose();
                if (image is not null) _done.TrySetResult(image);
                else _done.TrySetException(failure!);
            });
        }

        /// <summary>Closes the capture and its timer; on the UI thread.</summary>
        public void Dispose()
        {
            _timeout?.Dispose();
            _timeout = null;
            _capture?.Close();
            _capture = null;
            lock (owner._lock) owner._images.Remove(this);
        }
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread.</summary>
    internal void Post(Action action) => platform.Dispatcher.Post(action);
}
