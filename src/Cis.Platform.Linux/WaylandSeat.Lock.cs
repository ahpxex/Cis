using System.Numerics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The pointer held for a window (<see cref="IPlatformView.TrySetPointerLock"/>): locked in place or confined to it by the
/// compositor (<c>pointer-constraints-unstable-v1</c>), a locked one's motion told by how far it went
/// (<c>relative-pointer-unstable-v1</c>).
/// </summary>
/// <remarks>
/// The compositor holds the pointer once it is over the window and the window has the keyboard, and lets go when it
/// chooses. A hold is asked for once (<c>oneshot</c>): the one that ends is over, and the handler is told, rather than
/// coming back by itself when the user returns to the window.
/// </remarks>
internal sealed unsafe partial class WaylandSeat : ZwpLockedPointerV1.IEvents, ZwpConfinedPointerV1.IEvents, ZwpRelativePointerV1.IEvents
{
    // The window the pointer is held for, how, and the compositor's objects for it.
    private LinuxView? _holder;
    private PointerLock _holdMode;
    private nint _constraint;
    private nint _relative;

    /// <summary>Whether the pointer is locked for <paramref name="view"/>: it isn't shown over it, and stays where it is.</summary>
    private bool IsLockedFor(LinuxView view) => _holdMode == PointerLock.Locked && _holder == view;

    /// <summary>Holds the pointer for <paramref name="view"/>, if it has this seat's keyboard and the compositor can.</summary>
    public bool TryHoldPointer(LinuxView view, nint surface, PointerLock mode)
    {
        if (_keyboardView != view || _pointer == 0 || _wayland.PointerConstraints == 0) return false;
        if (mode == PointerLock.Locked && _wayland.RelativePointerManager == 0) return false;
        if (_holder == view && _holdMode == mode) return true;
        // A surface takes one constraint for a pointer at a time: the old one goes first.
        _ = LetGoOfPointer(null);
        _holder = view;
        _holdMode = mode;
        if (mode == PointerLock.Locked)
        {
            _constraint = ZwpPointerConstraintsV1.LockPointer(_wayland.PointerConstraints, surface, _pointer, 0, ZwpPointerConstraintsV1.Lifetime.Oneshot);
            ZwpLockedPointerV1.Listen(_constraint, this);
            _relative = ZwpRelativePointerManagerV1.GetRelativePointer(_wayland.RelativePointerManager, _pointer);
            ZwpRelativePointerV1.Listen(_relative, this);
        }
        else
        {
            _constraint = ZwpPointerConstraintsV1.ConfinePointer(_wayland.PointerConstraints, surface, _pointer, 0, ZwpPointerConstraintsV1.Lifetime.Oneshot);
            ZwpConfinedPointerV1.Listen(_constraint, this);
        }
        OnCursorChanged(view);
        return true;
    }

    /// <summary>
    /// Lets the pointer go where it is held for <paramref name="view"/> (null: for any), telling no one; the window it was
    /// held for, or null when it wasn't.
    /// </summary>
    public LinuxView? LetGoOfPointer(LinuxView? view)
    {
        if (_holder is not { } holder || (view is not null && holder != view)) return null;
        if (_holdMode == PointerLock.Locked) ZwpLockedPointerV1.Destroy(_constraint);
        else ZwpConfinedPointerV1.Destroy(_constraint);
        if (_relative != 0) ZwpRelativePointerV1.Destroy(_relative);
        _constraint = _relative = 0;
        _holdMode = PointerLock.None;
        _holder = null;
        if (Usable(holder)) OnCursorChanged(holder);
        return holder;
    }

    /// <summary>The hold for <paramref name="view"/> (null: for any) is over without the app's asking: its handler hears it.</summary>
    public void EndHold(LinuxView? view)
    {
        if (LetGoOfPointer(view) is { } holder && Usable(holder)) holder.Handler.OnPointerLockEnded();
    }

    void ZwpLockedPointerV1.IEvents.Unlocked(nint proxy)
    {
        if (proxy == _constraint) EndHold(null);
    }

    void ZwpConfinedPointerV1.IEvents.Unconfined(nint proxy)
    {
        if (proxy == _constraint) EndHold(null);
    }

    void ZwpRelativePointerV1.IEvents.RelativeMotion(nint proxy, uint utimeHi, uint utimeLo, double dx, double dy, double dxUnaccel, double dyUnaccel)
    {
        // The seat's motion comes as soon as it is asked for, before the compositor locks the pointer too: only what
        // moves over the window counts then, and once locked it is always over it.
        if (_holder is not { } view || _mouse.View != view || !TakesInput(view)) return;
        var delta = new Vector2((float)dx, (float)dy);
        if (delta == Vector2.Zero) return;
        // The event's time is in microseconds, on the clock of the other events' milliseconds.
        var time = LinuxClock.FromEventTime((uint)((((ulong)utimeHi << 32) | utimeLo) / 1000));
        view.Handler.OnPointerMotion(new PointerMotion(delta, view.Pointer.Buttons, Modifiers, time));
    }
}
