using System.Numerics;

namespace Cis.Platform.Linux;

/// <summary>The momentum of a touchpad's scroll after the fingers lift, which the compositor leaves to the client.</summary>
/// <remarks>
/// <para>
/// The seat starts it as the fingers lift fast enough (<see cref="ScrollVelocity"/>); the view moves it on just before
/// each frame it produces, to the time of that frame, as <see cref="ScrollEvent.IsMomentum"/> scrolls at the gesture's
/// last position: <see cref="GesturePhase.Began"/>, then <see cref="GesturePhase.Changed"/>, then
/// <see cref="GesturePhase.Ended"/> once it has slowed to a stop (<see cref="KineticScroll"/>), as macOS sends its
/// own. A view that makes its own inertia ignores these.
/// </para>
/// <para>
/// A new scroll on the window, a press on it, the window hidden or closing stop it where it is (ended at once).
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    private readonly KineticScroll _momentum = new();
    private Point _momentumPosition;
    private KeyModifiers _momentumModifiers;
    private bool _momentumBegan;

    /// <summary>Whether a scroll's momentum is moving, for the tests.</summary>
    internal bool HasMomentum => _momentum.IsActive;

    /// <summary>The fingers lifted at <paramref name="velocity"/> (logical units a second) over <paramref name="position"/>: the momentum starts.</summary>
    internal void StartMomentum(Vector2 velocity, Point position, KeyModifiers modifiers)
    {
        StopMomentum();
        if (_closed || velocity == Vector2.Zero) return;
        _momentum.Start(velocity, LinuxClock.Now);
        if (!_momentum.IsActive) return;
        _momentumPosition = position;
        _momentumModifiers = modifiers;
        _momentumBegan = false;
        RequestFrame();
    }

    /// <summary>Stops the momentum where it is, telling the handler it ended if it had begun.</summary>
    internal void StopMomentum()
    {
        if (!_momentum.IsActive) return;
        _momentum.Stop();
        if (_momentumBegan && !_closed && !_platform.Failed)
            _handler.OnScroll(new ScrollEvent(_momentumPosition, Vector2.Zero, ScrollUnit.Logical, GesturePhase.Ended, true, _momentumModifiers, LinuxClock.Now));
        _momentumBegan = false;
    }

    /// <summary>Moves the momentum on to now, before a frame is produced; while it moves, the next frame is asked for.</summary>
    private void StepMomentum()
    {
        if (!_momentum.IsActive) return;
        var now = LinuxClock.Now;
        var delta = _momentum.Step(now, out var ended);
        var phase = _momentumBegan ? GesturePhase.Changed : GesturePhase.Began;
        _momentumBegan = true;
        _handler.OnScroll(new ScrollEvent(_momentumPosition, delta, ScrollUnit.Logical, phase, true, _momentumModifiers, now));
        if (_closed) return;
        if (!ended)
        {
            RequestFrame();
            return;
        }
        _momentumBegan = false;
        _handler.OnScroll(new ScrollEvent(_momentumPosition, Vector2.Zero, ScrollUnit.Logical, GesturePhase.Ended, true, _momentumModifiers, now));
    }
}
