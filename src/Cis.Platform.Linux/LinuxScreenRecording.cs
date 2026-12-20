using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// A recording of a display or window of a screen cast (<see cref="IScreenCapture.StartRecordingAsync"/>): each picture
/// of its stream is written, fitted to the recording's frames, into a frame of its pool on the streaming thread, no
/// more often than the rate asked for (<see cref="FramePacer"/>, by the stream's times).
/// </summary>
internal sealed class LinuxScreenRecording : ScreenRecording
{
    private readonly Size _size;
    private readonly Action _stop;
    // On the streaming thread, one picture at a time: when the first was taken, and the rate.
    private long _start = long.MinValue;
    private FramePacer _pacer;

    /// <param name="size">The logical size the frames show: the stream's first picture over the source's scale.</param>
    /// <param name="stop">Stops the stream and lets go of the session, on the UI thread, as the recording ends.</param>
    public LinuxScreenRecording(CaptureSource source, int width, int height, Size size, Dispatcher dispatcher, Action<ScreenFrame> frameReady,
        Action<ScreenRecording>? ended, double framesPerSecond, Action stop)
        : base(source, width, height, dispatcher, frameReady, ended)
    {
        _size = size;
        _stop = stop;
        _pacer = new FramePacer(framesPerSecond);
    }

    /// <summary>Writes a picture of the stream as a frame, unless it comes sooner than the rate allows; on the streaming thread.</summary>
    public void Write(in ScreenCastPicture picture)
    {
        if (!_pacer.Take(picture.Time)) return;
        if (_start == long.MinValue) _start = picture.Time;
        _ = WriteFrame(_size, TimeSpan.FromTicks(picture.Time - _start), (picture, FrameWidth, FrameHeight),
            static (pixels, state) => state.picture.WriteFitted(pixels, state.FrameWidth, state.FrameHeight));
    }

    /// <summary>Says the recording ended on its own (<see cref="ScreenRecording.End"/>); any thread, the first end only.</summary>
    public void EndWith(RecordingEndReason reason, string? message = null) => End(reason, message);

    /// <summary>Stops the recording without telling the app, as the platform's run ends.</summary>
    public void EndUntold() => EndWithRun();

    /// <inheritdoc/>
    protected override void StopCapture() => _stop();
}
