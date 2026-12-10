using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A box that keeps time for what it holds: <see cref="Time"/> counts the seconds it has run, frame by frame, so what
/// reads it (a drawing, a binding) moves with the display. It asks for frames only while it runs and is in a window,
/// and only then handles its window's <see cref="Window.Rendering"/>: stopped, it is not among what runs every frame
/// (<see cref="Window.DescribeFrameRequests"/>), and a window whose clocks have all stopped is settled.
/// </summary>
/// <remarks>
/// Time is the frames' target time, the moment each frame reaches the display: it advances by whole frames, the same
/// on every display. It stands still while the clock is stopped and resumes from there; a window that shows no frames
/// (hidden, minimized) shows no time passing, and its next frame catches up.
/// </remarks>
public sealed class Clock : Box
{
    private readonly Signal<float> _time = new(0);
    private readonly Action<FrameTiming> _onRendering;
    // The window whose frames it handles: set while it is in a window and runs.
    private Window? _window;
    private bool _isRunning = true;
    // The target time of the last frame that advanced the clock, or null if the next one starts it again.
    private TimeSpan? _last;

    public Clock()
    {
        _onRendering = OnRendering;
    }

    /// <summary>The seconds the clock has run.</summary>
    public IReadOnlySignal<float> Time => _time;

    /// <summary>Whether time passes; stopped, the clock asks for no frames.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            _last = null;
            if (value) Start(Window);
            else Stop();
        }
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        if (_isRunning) Start(Window);
    }

    protected override void OnDetached()
    {
        Stop();
        _last = null;
        base.OnDetached();
    }

    /// <summary>Handles the frames of <paramref name="window"/> (if it is in one), and asks for the next.</summary>
    private void Start(Window? window)
    {
        if (window is null || _window is not null) return;
        _window = window;
        window.Rendering += _onRendering;
        window.RequestFrame();
    }

    private void Stop()
    {
        _window?.Rendering -= _onRendering;
        _window = null;
    }

    private void OnRendering(FrameTiming timing)
    {
        if (_last is { } last && timing.TargetTime > last) _time.Value += (float)(timing.TargetTime - last).TotalSeconds;
        _last = timing.TargetTime;
        _window?.RequestFrame();
    }
}
