using System.Numerics;

namespace Cis.Platform.Linux;

/// <summary>Where <see cref="TouchpadGestures{TTarget}"/> delivers a touchpad's gestures: the seat, which routes them to the windows.</summary>
internal interface IGestureSink<TTarget>
    where TTarget : class
{
    /// <summary>Fingers came down on the touchpad over <paramref name="target"/> for a gesture: a scroll's momentum stops, as a finger on a moving list stops it.</summary>
    void FingersDown(TTarget target);

    void Gesture(TTarget target, in GestureEvent e);

    void Scroll(TTarget target, in ScrollEvent e);
}

/// <summary>
/// A touchpad's gestures (<c>zwp_pointer_gestures_v1</c>) as the platform's: a pinch is a magnification and a rotation,
/// fingers held still are a scroll that may begin.
/// </summary>
/// <remarks>
/// <para>
/// A pinch (<c>zwp_pointer_gesture_pinch_v1</c>) reports its scale since it began and its rotation since the last
/// update. Each becomes a gesture of its own, as macOS reports them: <see cref="GestureKind.Magnify"/>, its delta the
/// change of scale (the update's scale over the last one's, less one, so a zoom multiplies by one plus it), and
/// <see cref="GestureKind.Rotate"/>, its delta the update's rotation in radians, clockwise (the protocol's degrees,
/// clockwise). Each begins (<see cref="GesturePhase.Began"/>) with its first change and then changes; a pinch that
/// never rotates has no rotation. Ending, each that began ends, or is cancelled where the compositor says the pinch was
/// (<see cref="GesturePhase.Cancelled"/>). The position is where the pointer was as the pinch began, moved by the
/// fingers' motion since (the update's <c>dx</c>, <c>dy</c>), as GTK places its pinch.
/// </para>
/// <para>
/// Fingers held still on the touchpad (<c>zwp_pointer_gesture_hold_v1</c>, version 3) stop a scroll's momentum, as
/// GTK stops its kinetic scrolling for one or two; two, the fingers of a scroll, are a scroll that may begin
/// (<see cref="GesturePhase.MayBegin"/>), as macOS reports fingers resting on its trackpad, so a view that makes its
/// own inertia stops it too. Lifted without moving, the scroll is cancelled; moved, the hold is cancelled for what the
/// fingers do: a scroll then begins as usual (the seat says so, <see cref="ScrollBegins"/>), anything else cancels the
/// scroll that may have begun (at the pointer's next frame, or as another gesture begins).
/// </para>
/// <para>
/// A swipe of three or more fingers (<c>zwp_pointer_gesture_swipe_v1</c>) stops a scroll's momentum as it begins and
/// is otherwise not delivered: the platform has no swipe gesture (macOS doesn't report its swipes, Windows has none),
/// and the desktop takes the common ones for itself (switching workspaces).
/// </para>
/// </remarks>
internal sealed class TouchpadGestures<TTarget>(IGestureSink<TTarget> sink)
    where TTarget : class
{
    /// <summary>How many fingers a scroll is: a hold of these is a scroll that may begin.</summary>
    public const uint ScrollFingers = 2;

    private TTarget? _pinchTarget;
    private Point _pinchStart;
    private Vector2 _pinchMoved;
    private double _pinchScale;
    private bool _magnifying;
    private bool _rotating;

    // A scroll that may begin, told to the target where the fingers are; and whether the hold ended cancelled, so the
    // pointer's next frame decides whether it began.
    private TTarget? _mayBegin;
    private Point _mayBeginAt;
    private bool _holdCancelled;

    /// <summary>Whether a pinch is under way.</summary>
    public bool IsPinching => _pinchTarget is not null;

    /// <summary>A pinch began over <paramref name="target"/> (null: not a window of the app's), the pointer at <paramref name="position"/>.</summary>
    public void PinchBegin(TTarget? target, Point position, KeyModifiers modifiers, TimeSpan time)
    {
        EndMayBegin(modifiers, time);
        EndPinch(cancelled: true, modifiers, time);
        if (target is null) return;
        _pinchTarget = target;
        _pinchStart = position;
        _pinchMoved = Vector2.Zero;
        _pinchScale = 1;
        sink.FingersDown(target);
    }

    /// <summary>
    /// The pinch moved by <paramref name="dx"/>, <paramref name="dy"/>, is at <paramref name="scale"/> of where it began,
    /// and turned <paramref name="rotation"/> degrees clockwise since the last update.
    /// </summary>
    public void PinchUpdate(double dx, double dy, double scale, double rotation, KeyModifiers modifiers, TimeSpan time)
    {
        if (_pinchTarget is not { } target) return;
        if (double.IsFinite(dx) && double.IsFinite(dy)) _pinchMoved += new Vector2((float)dx, (float)dy);
        var position = PinchPosition;
        if (double.IsFinite(scale) && scale > 0 && scale != _pinchScale)
        {
            var change = (float)(scale / _pinchScale - 1);
            _pinchScale = scale;
            if (change != 0)
            {
                var phase = _magnifying ? GesturePhase.Changed : GesturePhase.Began;
                _magnifying = true;
                sink.Gesture(target, new GestureEvent(GestureKind.Magnify, position, change, phase, modifiers, time));
            }
        }
        // The magnification's handler may have ended the pinch (closing the window).
        if (_pinchTarget != target || !double.IsFinite(rotation) || rotation == 0) return;
        var radians = (float)(rotation * Math.PI / 180);
        var rotatePhase = _rotating ? GesturePhase.Changed : GesturePhase.Began;
        _rotating = true;
        sink.Gesture(target, new GestureEvent(GestureKind.Rotate, position, radians, rotatePhase, modifiers, time));
    }

    /// <summary>The pinch ended; <paramref name="cancelled"/> when the compositor says it was.</summary>
    public void PinchEnd(bool cancelled, KeyModifiers modifiers, TimeSpan time) => EndPinch(cancelled, modifiers, time);

    /// <summary>A swipe began over <paramref name="target"/>.</summary>
    public void SwipeBegin(TTarget? target, KeyModifiers modifiers, TimeSpan time)
    {
        EndMayBegin(modifiers, time);
        if (target is not null) sink.FingersDown(target);
    }

    /// <summary><paramref name="fingers"/> came to rest on the touchpad over <paramref name="target"/>, the pointer at <paramref name="position"/>.</summary>
    public void HoldBegin(TTarget? target, uint fingers, Point position, KeyModifiers modifiers, TimeSpan time)
    {
        EndMayBegin(modifiers, time);
        if (target is null || fingers is 0 or > ScrollFingers) return;
        sink.FingersDown(target);
        if (fingers != ScrollFingers) return;
        _mayBegin = target;
        _mayBeginAt = position;
        _holdCancelled = false;
        sink.Scroll(target, new ScrollEvent(position, Vector2.Zero, ScrollUnit.Logical, GesturePhase.MayBegin, false, modifiers, time));
    }

    /// <summary>The fingers lifted (or, <paramref name="cancelled"/>, moved into something else).</summary>
    public void HoldEnd(bool cancelled, KeyModifiers modifiers, TimeSpan time)
    {
        if (_mayBegin is null) return;
        if (cancelled)
        {
            _holdCancelled = true;
            return;
        }
        EndMayBegin(modifiers, time);
    }

    /// <summary>A touchpad scroll begins: one that may have begun did.</summary>
    public void ScrollBegins()
    {
        _mayBegin = null;
        _holdCancelled = false;
    }

    /// <summary>The pointer's frame ended without a scroll beginning: a hold cancelled for something else cancels the scroll that may have begun.</summary>
    public void PointerFrame(KeyModifiers modifiers, TimeSpan time)
    {
        if (_holdCancelled) EndMayBegin(modifiers, time);
    }

    /// <summary><paramref name="target"/> is gone (its window closed): its gestures go on untold.</summary>
    public void Forget(TTarget target)
    {
        if (_pinchTarget == target) _pinchTarget = null;
        if (_mayBegin == target) _mayBegin = null;
    }

    private Point PinchPosition => new(_pinchStart.X + _pinchMoved.X, _pinchStart.Y + _pinchMoved.Y);

    private void EndPinch(bool cancelled, KeyModifiers modifiers, TimeSpan time)
    {
        if (_pinchTarget is not { } target) return;
        var (magnifying, rotating) = (_magnifying, _rotating);
        _pinchTarget = null;
        _magnifying = _rotating = false;
        var phase = cancelled ? GesturePhase.Cancelled : GesturePhase.Ended;
        var position = PinchPosition;
        if (magnifying) sink.Gesture(target, new GestureEvent(GestureKind.Magnify, position, 0, phase, modifiers, time));
        if (rotating) sink.Gesture(target, new GestureEvent(GestureKind.Rotate, position, 0, phase, modifiers, time));
    }

    /// <summary>Cancels the scroll that may have begun, if one did.</summary>
    private void EndMayBegin(KeyModifiers modifiers, TimeSpan time)
    {
        _holdCancelled = false;
        if (_mayBegin is not { } target) return;
        _mayBegin = null;
        sink.Scroll(target, new ScrollEvent(_mayBeginAt, Vector2.Zero, ScrollUnit.Logical, GesturePhase.Cancelled, false, modifiers, time));
    }
}
