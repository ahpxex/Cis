using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A box that keeps time for what it holds: <see cref="Time"/> counts the seconds it has run, frame by frame, so what
/// reads it (a drawing, a binding) moves with the display. It asks for frames only while it runs and is in a window.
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
            if (value) _window?.RequestFrame();
        }
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        _window = Window;
        if (_window is null) return;
        _window.Rendering += _onRendering;
        if (_isRunning) _window.RequestFrame();
    }

    protected override void OnDetached()
    {
        _window?.Rendering -= _onRendering;
        _window = null;
        _last = null;
        base.OnDetached();
    }

    private void OnRendering(FrameTiming timing)
    {
        if (!_isRunning) return;
        if (_last is { } last && timing.TargetTime > last) _time.Value += (float)(timing.TargetTime - last).TotalSeconds;
        _last = timing.TargetTime;
        _window?.RequestFrame();
    }
}
