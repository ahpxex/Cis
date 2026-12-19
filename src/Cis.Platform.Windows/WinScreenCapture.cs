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
    // A use of the device for each capture whose device was made off the UI thread, waiting for it to open the capture
    // (one entry per use); and the run they were asked in (each run's end counts one), so a use rented after its run
    // ended is let go of rather than kept.
    private readonly List<CaptureDevice> _renting = new();
    private int _run;
    private CaptureDevice? _device;

    /// <summary>Whether this Windows captures with <c>Windows.Graphics.Capture</c> (free-threaded frame pools came in Windows 10 1903).</summary>
    public static bool IsSupported => s_supported.Value;

    /// <inheritdoc/>
    /// <remarks>Always: Windows asks a desktop app's user nothing (see the remarks).</remarks>
    public bool IsAllowed => WinPermissions.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    /// <inheritdoc/>
    /// <remarks>
    /// Listed off the UI thread: reading each window's title, app and process takes several milliseconds (7 to 18 on a
    /// Windows 11 machine with a few windows open). A window of the app's own answers for its title as its UI thread
    /// takes messages.
    /// </remarks>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false)
    {
        platform.Dispatcher.VerifyAccess();
        return platform.Dispatcher.Complete(Task.Run(() =>
        {
            try
            {
                return WinCaptureSources.List(includeOwnWindows);
            }
            catch (WindowsException e)
            {
                throw new InvalidOperationException($"Windows couldn't list what can be captured: {e.Message}", e);
            }
        }));
    }

    /// <inheritdoc/>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        platform.Dispatcher.VerifyAccess();
        options ??= new CaptureOptions();
        if (source.Kind == CaptureSourceKind.Window && WinCaptureSources.HandleOf(source) is { } window && IsIconic(window) != 0)
            return Task.FromException<CapturedImage>(new InvalidOperationException("The window is minimized: it shows nothing to capture."));
        var image = new ImageCapture(this, source, options);
        return OpenAsync(source, buffers: 1, options.ShowsCursor, borderless: true, framesPerSecond: null, image.Start).Unwrap();
    }

    /// <inheritdoc/>
    public Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameReady);
        platform.Dispatcher.VerifyAccess();
        options ??= new RecordingOptions();
        return OpenAsync<ScreenRecording>(source, buffers: 2, options.ShowsCursor, borderless: false, options.FramesPerSecond, capture =>
        {
            var (width, height) = WinCaptureSources.FitWithin(capture.ContentSize.Width, capture.ContentSize.Height, options);
            var recording = new WinScreenRecording(this, platform, source, capture, width, height, frameReady, ended, options.FramesPerSecond);
            lock (_lock) _live.Add(recording);
            try
            {
                recording.Start();
            }
            catch
            {
                recording.EndUntold();
                throw;
            }
            return recording;
        });
    }

    /// <summary>
    /// Opens a capture of <paramref name="source"/> and hands it to <paramref name="use"/>, on the UI thread, once its
    /// device is made off it (the first capture's, which takes a tenth of a second or more); a failure of Windows' says
    /// what it means to the app (<see cref="Failure"/>), and the capture is closed where <paramref name="use"/> fails.
    /// The item is made on the UI thread, as one made on another thread doesn't hear its window close. A device made
    /// after the run it was asked in ended is let go of, and the task fails.
    /// </summary>
    private Task<T> OpenAsync<T>(CaptureSource source, int buffers, bool showsCursor, bool borderless, double? framesPerSecond, Func<WgcCapture, T> use)
    {
        var run = _run;
        var renting = Task.Run(() =>
        {
            var device = RentDevice();
            lock (_lock)
            {
                if (run == _run)
                {
                    _renting.Add(device);
                    return device;
                }
            }
            device.Release();
            throw new InvalidOperationException("The app's run ended before the capture started.");
        });
        return platform.Dispatcher.Complete(renting, device =>
        {
            lock (_lock)
            {
                // Let go of as the run ended, while this waited for the UI thread.
                if (!_renting.Remove(device)) throw new InvalidOperationException("The app's run ended before the capture started.");
            }
            WgcCapture capture;
            try
            {
                capture = WgcCapture.Open(device, source, buffers, showsCursor, borderless, framesPerSecond);
            }
            catch (WindowsException e)
            {
                throw Failure(e, source);
            }
            try
            {
                return use(capture);
            }
            catch (WindowsException e)
            {
                capture.Close();
                throw Failure(e, source);
            }
            catch
            {
                capture.Close();
                throw;
            }
        });
    }

    /// <summary>
    /// The platform's run ended, the app told it is exiting: recordings going on stop without telling the app, an image
    /// still waiting for its frame stops, and a device made for a capture not opened yet is let go of (their tasks never
    /// complete, as nothing runs on the UI thread now). On the UI thread.
    /// </summary>
    internal void EndWithRun()
    {
        WinScreenRecording[] live;
        ImageCapture[] images;
        CaptureDevice[] renting;
        lock (_lock)
        {
            _run++;
            live = [.. _live];
            images = [.. _images];
            renting = [.. _renting];
            _images.Clear();
            _renting.Clear();
        }
        foreach (var recording in live) recording.EndUntold();
        foreach (var image in images) image.Dispose();
        foreach (var device in renting) device.Release();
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

        /// <summary>Starts the capture opened for it, on the UI thread: the image is its first frame.</summary>
        public Task<CapturedImage> Start(WgcCapture capture)
        {
            lock (owner._lock) owner._images.Add(this);
            _capture = capture;
            capture.FrameArrived = OnFrame;
            capture.SourceClosed = () => Answer(null, new CaptureSourceGoneException(source));
            capture.Failed = e => Answer(null, Failure(e, source));
            _timeout = new Timer(_ => Answer(null, WinCaptureSources.Exists(source)
                ? new InvalidOperationException($"Windows sent no frame of the {(source.Kind == CaptureSourceKind.Display ? "display" : "window")} in {s_firstFrame.TotalSeconds:0} s.")
                : new CaptureSourceGoneException(source)), null, s_firstFrame, Timeout.InfiniteTimeSpan);
            try
            {
                capture.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
            return _done.Task;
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
