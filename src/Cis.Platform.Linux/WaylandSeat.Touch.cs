using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The seat's touch screen (<c>wl_touch</c>): each finger a pointer of its own (<see cref="TouchContacts{TTarget}"/>).</summary>
/// <remarks>
/// A finger coming down on a window stops a scroll's momentum there. The primary finger may land on the window's own
/// frame (its title bar, its edges), which then takes it as it takes the mouse's press: dragged past the threshold it
/// moves the window, a double tap maximizes it, on an edge it resizes it. A dialog of the window coming up cancels the
/// fingers on it (<see cref="CancelTouchesOn"/>), as it does the pointer's press.
/// </remarks>
internal sealed partial class WaylandSeat : WlTouch.IEvents, ITouchSink<LinuxView>
{
    private nint _touch;
    private TouchContacts<LinuxView>? _touchContacts;

    private TouchContacts<LinuxView> Touches => _touchContacts ??= new TouchContacts<LinuxView>(this, s_doubleClickTime, DoubleClickDistance);

    void WlTouch.IEvents.Down(nint proxy, uint serial, uint time, nint surface, int id, double x, double y)
    {
        LatestSerial = serial;
        Touches.Down(serial, LinuxClock.FromEventTime(time), ViewOf(surface), id, new Point((float)x, (float)y));
    }

    void WlTouch.IEvents.Up(nint proxy, uint serial, uint time, int id)
    {
        LatestSerial = serial;
        Touches.Up(serial, LinuxClock.FromEventTime(time), id);
    }

    void WlTouch.IEvents.Motion(nint proxy, uint time, int id, double x, double y) =>
        Touches.Motion(LinuxClock.FromEventTime(time), id, new Point((float)x, (float)y));

    void WlTouch.IEvents.Frame(nint proxy) => Touches.Frame(Modifiers);

    void WlTouch.IEvents.Cancel(nint proxy) => Touches.Cancel(LinuxClock.Now);

    TouchClaim ITouchSink<LinuxView>.Claim(LinuxView target, uint serial, in PointerEvent e, bool primary)
    {
        if (!TakesInput(target)) return TouchClaim.None;
        target.StopMomentum();
        if (target.IsClosed) return TouchClaim.None;
        if (primary && target.TakePress(this, serial, PointerButtons.Primary, e.Position, e.ClickCount)) return TouchClaim.Frame;
        return target.IsClosed ? TouchClaim.None : TouchClaim.Content;
    }

    void ITouchSink<LinuxView>.Followed(LinuxView target, TouchClaim claim, in PointerEvent e)
    {
        if (!Usable(target)) return;
        if (claim == TouchClaim.Content)
        {
            target.Handler.OnPointer(e);
            return;
        }
        if (e.Kind == PointerEventKind.Move) target.OnFramePointerMoved(e.Position);
        else target.EndFramePress();
    }

    /// <summary>A dialog of <paramref name="view"/> came up, which takes the window's input: the fingers on it are cancelled.</summary>
    public void CancelTouchesOn(LinuxView view) => _touchContacts?.CancelOn(view, LinuxClock.Now);

    private void ReleaseTouch()
    {
        // The touch screen went: its fingers down are cancelled.
        if (_touchContacts is { Count: > 0 } contacts) contacts.Cancel(LinuxClock.Now);
        if (WaylandProxies.VersionOf(_touch) >= WlTouch.ReleaseSince) WlTouch.Release(_touch);
        else WaylandProxies.Destroy(_touch);
        _touch = 0;
    }
}
