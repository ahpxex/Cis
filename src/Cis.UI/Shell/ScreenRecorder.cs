using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A recording of a display or window (<see cref="ScreenCaptureCenter.RecordAsync"/>) whose latest frame is tracked,
/// so a window shows the source as it changes: <c>Image(source: Bind(() => recorder.Bitmap), density:
/// Bind(() => recorder.Density))</c>. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Frames come at most at the rate asked for, the latest only: one the UI thread had no time for is dropped
/// (<see cref="FramesDropped"/>). Their pixels are buffers of the recording's pool, written again for later frames, so
/// a steady recording allocates no pixels per frame, only a small <see cref="Graphics.Bitmap"/> object.
/// </para>
/// <para>
/// So a frame is valid while it is the latest, and once a later frame took its place only for as long as something
/// draws it (an <see cref="Image"/> showing it until it shows the next); reading or drawing it after throws rather than
/// show another frame's pixels. To keep a frame, copy it while it is the latest
/// (<c>new Bitmap(frame.Width, frame.Height, frame.Pixels)</c>). The last frame of a recording that ended stays valid
/// for good.
/// </para>
/// </remarks>
public sealed class ScreenRecorder : IDisposable
{
    private readonly ScreenCaptureCenter _center;
    private readonly Action<ScreenFrame>? _frameReady;
    private readonly Signal<ScreenFrame?> _frame = new(null);
    private readonly Signal<bool> _isRecording = new(true);
    private readonly Signal<RecordingEndReason?> _endReason = new(null);
    private ScreenRecording? _recording;
    private bool _disposed;

    internal ScreenRecorder(ScreenCaptureCenter center, CaptureSource source, Action<ScreenFrame>? frameReady)
    {
        _center = center;
        Source = source;
        _frameReady = frameReady;
    }

    /// <summary>The display or window recorded.</summary>
    public CaptureSource Source { get; }

    /// <summary>The latest frame; null before the first came. Tracked.</summary>
    public ScreenFrame? Frame => _frame.Value;

    /// <summary>The latest frame's pixels, for an <see cref="Image"/>; null before the first came. Tracked.</summary>
    public Bitmap? Bitmap => _frame.Value?.Bitmap;

    /// <summary>The latest frame's pixels per logical unit, for an <see cref="Image"/>'s density; 1 before the first came. Tracked.</summary>
    public float Density => _frame.Value?.Scale ?? 1;

    /// <summary>Whether it is still recording. Tracked.</summary>
    public bool IsRecording => _isRecording.Value;

    /// <summary>Why it ended; null while it records. Tracked.</summary>
    public RecordingEndReason? EndReason => _endReason.Value;

    /// <summary>What the system said as it ended the recording, for a failure; null while it records. Read with <see cref="EndReason"/>.</summary>
    public string? EndMessage { get; private set; }

    /// <summary>The frames delivered to the app.</summary>
    public long FramesDelivered => _recording?.FramesDelivered ?? 0;

    /// <summary>The frames dropped, as a later one came before the UI thread took them.</summary>
    public long FramesDropped => _recording?.FramesDropped ?? 0;

    /// <summary>The frames' size, in pixels: the source's fitted within the size asked for; zero before it started.</summary>
    public (int Width, int Height) FrameSize => _recording is { } recording ? (recording.FrameWidth, recording.FrameHeight) : (0, 0);

    /// <summary>How many pixel buffers the recording made: a few, however long it runs.</summary>
    public int FrameBuffersCreated => _recording?.FrameBuffersCreated ?? 0;

    /// <summary>Stops recording (<see cref="Dispose"/>).</summary>
    public void Stop() => Dispose();

    /// <summary>Stops recording, if it still does: it ends as <see cref="RecordingEndReason.Stopped"/>. The latest frame stays valid.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Still starting: the recording is stopped as it comes (Started).
        _recording?.Dispose();
    }

    internal void Started(ScreenRecording recording)
    {
        _recording = recording;
        if (_disposed) recording.Dispose();
    }

    internal void OnFrame(ScreenFrame frame)
    {
        _frame.Value = frame;
        _frameReady?.Invoke(frame);
    }

    internal void OnEnded(ScreenRecording recording)
    {
        _recording ??= recording;
        if (!_isRecording.Peek()) return;
        EndMessage = recording.EndMessage;
        var reason = recording.EndReason ?? RecordingEndReason.Stopped;
        Reactive.Reactive.Batch(() =>
        {
            _endReason.Value = reason;
            _isRecording.Value = false;
        });
        _center.Ended(this, reason);
    }
}
