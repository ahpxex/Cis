namespace Cis.Platform.Windows;

/// <summary>
/// A recording of a monitor or window (<see cref="IScreenCapture.StartRecordingAsync"/>): each frame the system takes
/// is written, fitted to the recording's frames, into a frame of its pool on the system's thread it arrived on, no more
/// often than the rate asked for.
/// </summary>
/// <remarks>
/// The rate holds whatever the system sends (<see cref="FramePacer"/>); Windows 11 24H2 and later is also asked not to
/// send more.
/// </remarks>
internal sealed class WinScreenRecording : ScreenRecording
{
    private readonly WinScreenCapture _owner;
    private readonly WgcCapture _capture;
    private readonly Size _size;
    // On the system's threads, one frame at a time (the capture's gate): when the first was taken, and the rate.
    private long _start = long.MinValue;
    private FramePacer _pacer;

    public WinScreenRecording(WinScreenCapture owner, WinPlatform platform, CaptureSource source, WgcCapture capture, int width, int height,
        Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended, double framesPerSecond)
        : base(source, width, height, platform.Dispatcher, frameReady, ended)
    {
        _owner = owner;
        _capture = capture;
        _size = new Size(capture.ContentSize.Width / capture.Scale, capture.ContentSize.Height / capture.Scale);
        _pacer = new FramePacer(framesPerSecond);
        capture.FrameArrived = OnFrame;
        capture.SourceClosed = () => End(RecordingEndReason.SourceClosed);
        capture.Failed = e => End(RecordingEndReason.Failed, e.Message);
    }

    /// <summary>Starts the system's capture: frames come from now.</summary>
    public void Start() => _capture.Start();

    /// <summary>
    /// Stops the recording without telling the app: as the platform's run ends, or as the system's capture failed to start
    /// (the app is told by the task it awaits failing, the recording never handed to it).
    /// </summary>
    public void EndUntold() => EndWithRun();

    /// <inheritdoc/>
    protected override void StopCapture()
    {
        _capture.Close();
        _owner.Closed(this);
    }

    private void OnFrame(in WgcFrame frame)
    {
        if (!_pacer.Take(frame.Time)) return;
        if (_start == long.MinValue) _start = frame.Time;
        _ = WriteFrame(_size, TimeSpan.FromTicks(frame.Time - _start), (frame, FrameWidth, FrameHeight),
            static (pixels, state) => state.frame.WriteFitted(pixels, state.FrameWidth, state.FrameHeight));
    }
}
