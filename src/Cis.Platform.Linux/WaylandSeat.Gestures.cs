using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The touchpad's gestures (<c>zwp_pointer_gestures_v1</c>) on the seat's pointer: pinches, swipes and, from version 3,
/// fingers held still (<see cref="TouchpadGestures{TTarget}"/>), to the window the pointer is on.
/// </summary>
internal sealed partial class WaylandSeat : ZwpPointerGesturePinchV1.IEvents, ZwpPointerGestureSwipeV1.IEvents, ZwpPointerGestureHoldV1.IEvents,
    IGestureSink<LinuxView>
{
    private nint _pinch;
    private nint _swipe;
    private nint _hold;
    private TouchpadGestures<LinuxView>? _touchpadGestures;

    private TouchpadGestures<LinuxView> Gestures => _touchpadGestures ??= new TouchpadGestures<LinuxView>(this);

    /// <summary>Makes the pointer's gestures, once there is a pointer and the compositor has them.</summary>
    private void BindGestures()
    {
        var manager = _wayland.PointerGestures;
        if (_pointer == 0 || manager == 0 || _pinch != 0) return;
        _pinch = ZwpPointerGesturesV1.GetPinchGesture(manager, _pointer);
        ZwpPointerGesturePinchV1.Listen(_pinch, this);
        _swipe = ZwpPointerGesturesV1.GetSwipeGesture(manager, _pointer);
        ZwpPointerGestureSwipeV1.Listen(_swipe, this);
        if (_wayland.PointerGesturesVersion < ZwpPointerGesturesV1.GetHoldGestureSince) return;
        _hold = ZwpPointerGesturesV1.GetHoldGesture(manager, _pointer);
        ZwpPointerGestureHoldV1.Listen(_hold, this);
    }

    private void ReleaseGestures()
    {
        if (_pinch != 0) ZwpPointerGesturePinchV1.Destroy(_pinch);
        if (_swipe != 0) ZwpPointerGestureSwipeV1.Destroy(_swipe);
        if (_hold != 0) ZwpPointerGestureHoldV1.Destroy(_hold);
        _pinch = _swipe = _hold = 0;
    }

    /// <summary>The window a gesture began on, and where the pointer is on it.</summary>
    private (LinuxView? View, Point Position) GestureTarget(nint surface)
    {
        var view = ViewOf(surface);
        return (view, view is not null && view == _mouse.View ? _mouse.Position : default);
    }

    void ZwpPointerGesturePinchV1.IEvents.Begin(nint proxy, uint serial, uint time, nint surface, uint fingers)
    {
        LatestSerial = serial;
        var (view, position) = GestureTarget(surface);
        Gestures.PinchBegin(view, position, Modifiers, LinuxClock.FromEventTime(time));
    }

    void ZwpPointerGesturePinchV1.IEvents.Update(nint proxy, uint time, double dx, double dy, double scale, double rotation) =>
        Gestures.PinchUpdate(dx, dy, scale, rotation, Modifiers, LinuxClock.FromEventTime(time));

    void ZwpPointerGesturePinchV1.IEvents.End(nint proxy, uint serial, uint time, int cancelled)
    {
        LatestSerial = serial;
        Gestures.PinchEnd(cancelled != 0, Modifiers, LinuxClock.FromEventTime(time));
    }

    void ZwpPointerGestureSwipeV1.IEvents.Begin(nint proxy, uint serial, uint time, nint surface, uint fingers)
    {
        LatestSerial = serial;
        Gestures.SwipeBegin(ViewOf(surface), Modifiers, LinuxClock.FromEventTime(time));
    }

    void ZwpPointerGestureSwipeV1.IEvents.End(nint proxy, uint serial, uint time, int cancelled) => LatestSerial = serial;

    void ZwpPointerGestureHoldV1.IEvents.Begin(nint proxy, uint serial, uint time, nint surface, uint fingers)
    {
        LatestSerial = serial;
        var (view, position) = GestureTarget(surface);
        Gestures.HoldBegin(view, fingers, position, Modifiers, LinuxClock.FromEventTime(time));
    }

    void ZwpPointerGestureHoldV1.IEvents.End(nint proxy, uint serial, uint time, int cancelled)
    {
        LatestSerial = serial;
        Gestures.HoldEnd(cancelled != 0, Modifiers, LinuxClock.FromEventTime(time));
    }

    void IGestureSink<LinuxView>.FingersDown(LinuxView target)
    {
        if (TakesInput(target)) target.StopMomentum();
    }

    void IGestureSink<LinuxView>.Gesture(LinuxView target, in GestureEvent e)
    {
        if (TakesInput(target)) target.Handler.OnGesture(e);
    }

    void IGestureSink<LinuxView>.Scroll(LinuxView target, in ScrollEvent e)
    {
        if (TakesInput(target)) target.Handler.OnScroll(e);
    }
}
