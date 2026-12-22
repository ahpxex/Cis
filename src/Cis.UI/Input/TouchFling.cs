using System.Numerics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The momentum after a finger threw what it scrolled on a touch screen (see <see cref="Window"/>'s touch remarks): from
/// the speed the finger lifted at, it slows as <see cref="KineticScroll"/> does, sent each frame as momentum scroll
/// events (<see cref="ScrollEventArgs.IsMomentum"/>: <see cref="GesturePhase.Began"/>, then Changed, then Ended), as a
/// Mac's trackpad sends its own, to what the finger scrolled.
/// </summary>
/// <remarks>
/// It runs as one of the window's animations moving to a target: the window asks for frames until it stops, and what
/// waits for the window to settle waits for it. It stops once slow enough, once nothing takes a step (the end
/// reached, or what the finger scrolled has inertia of its own, as a reader's pages do), or when stopped. Stepping
/// allocates nothing.
/// </remarks>
internal sealed class TouchFling : IAnimation
{
    private readonly Window _window;
    private readonly Action<FrameTiming> _onFrame;
    private readonly KineticScroll _momentum = new();
    private Element? _target;
    private Point _position;
    private KeyModifiers _modifiers;
    private bool _began;

    public TouchFling(Window window)
    {
        _window = window;
        _onFrame = OnFrame;
    }

    public string Description => "the momentum of a finger's scroll";

    /// <summary>Whether it is coasting.</summary>
    public bool IsMoving { get; private set; }

    /// <summary>
    /// Coasts on at <paramref name="velocity"/> (logical units a second, as the scroll's deltas go) from
    /// <paramref name="time"/>, scrolling <paramref name="target"/> (or what is at <paramref name="position"/>).
    /// </summary>
    public void Start(Vector2 velocity, TimeSpan time, Element? target, Point position, KeyModifiers modifiers)
    {
        Stop(time, tell: true);
        _momentum.Start(velocity, time);
        if (!_momentum.IsActive) return;
        _target = target;
        _position = position;
        _modifiers = modifiers;
        _began = false;
        IsMoving = true;
        _window.AddTransition(_onFrame);
        _window.RequestFrame();
    }

    /// <summary>Stops it where it is, telling what it scrolled that its momentum ended if <paramref name="tell"/>; returns whether it was coasting.</summary>
    public bool Stop(TimeSpan time, bool tell)
    {
        if (!IsMoving) return false;
        IsMoving = false;
        _momentum.Stop();
        _window.RemoveTransition(_onFrame);
        var target = _target;
        _target = null;
        if (tell && _began && _window.IsOpen)
        {
            _ = _window.RouteTouchScroll(target is { } element && element.Window == _window ? element : null,
                new ScrollEvent(_position, Vector2.Zero, ScrollUnit.Logical, GesturePhase.Ended, true, _modifiers, time));
        }
        _began = false;
        return true;
    }

    private void OnFrame(FrameTiming timing)
    {
        if (!IsMoving) return;
        var delta = _momentum.Step(timing.TargetTime, out var ended);
        if (delta == Vector2.Zero && !ended)
        {
            // A frame no later than the last step (one at the moment the finger lifted): nothing to scroll by, and a
            // scroll by nothing that nothing takes would end the momentum before it began.
            _window.RequestFrame();
            return;
        }
        var phase = _began ? GesturePhase.Changed : GesturePhase.Began;
        _began = true;
        var target = _target is { } element && element.Window == _window ? element : null;
        var taken = _window.RouteTouchScroll(target, new ScrollEvent(_position, delta, ScrollUnit.Logical, phase, true, _modifiers, timing.TargetTime));
        if (!IsMoving) return;
        if (ended || !taken)
        {
            Stop(timing.TargetTime, tell: true);
            return;
        }
        _window.RequestFrame();
    }
}
