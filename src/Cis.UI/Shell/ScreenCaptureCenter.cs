using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Captures what the screen shows (<see cref="IPlatform.ScreenCapture"/>): the displays and the apps' windows there
/// are, an image of one, and recordings of one whose latest frame a window shows (<see cref="ScreenRecorder"/>).
/// Everything needs the user to allow screen recording (<see cref="PermissionKind.ScreenRecording"/>), which nothing
/// here asks for: without it each call fails with <see cref="PermissionRequiredException"/>, and the app asks with
/// <see cref="PermissionCenter.RequestAsync"/> or sends the user to <see cref="PermissionCenter.OpenSettings"/> when the
/// user starts what needs it. Where the platform can't capture (<see cref="IsAvailable"/> false) each call throws
/// <see cref="NotSupportedException"/>. Results come on the UI thread. Used on the UI thread.
/// </summary>
public sealed class ScreenCaptureCenter
{
    private readonly Application _app;
    private readonly List<ScreenRecorder> _recorders = new();

    internal ScreenCaptureCenter(Application app) => _app = app;

    private IScreenCapture? Platform => _app.LaunchedPlatform?.ScreenCapture;

    /// <summary>Whether the platform captures the screen; false before the app launched, and on macOS before 14.</summary>
    public bool IsAvailable => Platform is not null;

    /// <summary>
    /// Whether the user allows the app to capture the screen, so a capture can start: tracked, read again as the
    /// permission is (<see cref="PermissionCenter.Status"/>); false where the platform can't capture.
    /// </summary>
    public bool IsAllowed
    {
        get
        {
            _ = _app.Permissions.Status(PermissionKind.ScreenRecording);
            return Platform?.IsAllowed ?? false;
        }
    }

    /// <summary>The recordings started and not yet ended, oldest first.</summary>
    public IReadOnlyList<ScreenRecorder> Recordings => _recorders;

    /// <summary>
    /// The displays (the main one first) and the apps' windows (front to back) there are now; the app's own windows
    /// only with <paramref name="includeOwnWindows"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="NotSupportedException">The platform can't capture the screen.</exception>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false) =>
        Complete(Capture().GetSourcesAsync(includeOwnWindows));

    /// <summary>
    /// An image of <paramref name="source"/> as it shows now, at its pixel size or fitted within the options' size;
    /// fails with <see cref="CaptureSourceGoneException"/> when it went away since it was listed. The image is the
    /// app's to keep.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="NotSupportedException">The platform can't capture the screen.</exception>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Complete(Capture().CaptureAsync(source, options));
    }

    /// <summary>An image of the main display as it shows now (<see cref="CaptureAsync"/>).</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="NotSupportedException">The platform can't capture the screen.</exception>
    public Task<CapturedImage> CaptureMainDisplayAsync(CaptureOptions? options = null) => CaptureMainAsync(Capture(), options);

    // Each step on the UI thread, whatever the caller's context: the listing's result picks the display there.
    private Task<CapturedImage> CaptureMainAsync(IScreenCapture capture, CaptureOptions? options) =>
        Complete(Dispatcher.Complete(capture.GetSourcesAsync(), sources =>
        {
            if (sources.Displays.Count == 0) throw new InvalidOperationException("No display can be captured.");
            var main = sources.Displays.FirstOrDefault(d => d.IsMain) ?? sources.Displays[0];
            return capture.CaptureAsync(main, options);
        }).Unwrap());

    /// <summary>
    /// Starts recording <paramref name="source"/>, giving the recording once it started: its latest frame is tracked
    /// (<see cref="ScreenRecorder.Frame"/>, <see cref="ScreenRecorder.Bitmap"/>), so an <see cref="Image"/> bound to it
    /// shows the source as it changes. <paramref name="frameReady"/>, if given, sees each frame delivered, on the UI
    /// thread, after the recorder took it. The recording runs until it is disposed, its source goes away, the user
    /// takes the permission away or stops it in the system, or the app exits.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="NotSupportedException">The platform can't capture the screen.</exception>
    public Task<ScreenRecorder> RecordAsync(CaptureSource source, RecordingOptions? options = null, Action<ScreenFrame>? frameReady = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return StartAsync(Capture(), source, options, frameReady);
    }

    private Task<ScreenRecorder> StartAsync(IScreenCapture capture, CaptureSource source, RecordingOptions? options, Action<ScreenFrame>? frameReady)
    {
        // Made before the platform starts: frames can come before the start completes, and land in it.
        var recorder = new ScreenRecorder(this, source, frameReady);
        _recorders.Add(recorder);
        var starting = capture.StartRecordingAsync(source, options, recorder.OnFrame, recorder.OnEnded);
        // Seen on the UI thread however it finished, so a failed start is forgotten there too.
        var finished = starting.ContinueWith(static started => started, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Dispatcher.Complete(finished, started =>
        {
            if (!started.IsCompletedSuccessfully)
            {
                _recorders.Remove(recorder);
                started.GetAwaiter().GetResult();
            }
            recorder.Started(started.Result);
            return recorder;
        });
    }

    /// <summary>
    /// Stops every recording: the app is exiting. One still starting is the platform's to stop as the run ends (its
    /// start never completes then).
    /// </summary>
    internal void StopAll()
    {
        foreach (var recorder in _recorders.ToArray()) recorder.Dispose();
        _recorders.Clear();
    }

    internal void Ended(ScreenRecorder recorder, RecordingEndReason reason)
    {
        _recorders.Remove(recorder);
        // The user took the permission away: what shows it reads it again.
        if (reason == RecordingEndReason.PermissionRevoked) _app.Permissions.ReadAgain();
    }

    private IScreenCapture Capture()
    {
        if (_app.LaunchedPlatform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        return platform.ScreenCapture ?? throw new NotSupportedException("The platform can't capture the screen.");
    }

    private Threading.Dispatcher Dispatcher => _app.LaunchedPlatform!.Dispatcher;

    private Task<T> Complete<T>(Task<T> work) => Dispatcher.Complete(work);
}
