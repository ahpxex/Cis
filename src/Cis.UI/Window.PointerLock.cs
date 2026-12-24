using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The mouse pointer held by the window: locked, its motion going to one element, or kept inside.
public partial class Window
{
    private readonly Signal<PointerLock> _pointerLock = new(PointerLock.None);
    private Element? _pointerLockElement;
    private readonly PointerMotionEventArgs _motionArgs = new();

    /// <summary>
    /// How the window holds the mouse pointer: not at all, as at first, kept inside it (<see cref="ConfinePointer"/>), or
    /// locked (<see cref="LockPointer"/>). Trackable: what tells the user how to get the pointer back (press Escape)
    /// shows while this isn't <see cref="PointerLock.None"/>.
    /// </summary>
    public PointerLock PointerLock => _pointerLock.Value;

    /// <summary>The element the locked pointer's motion goes to; null while it isn't locked.</summary>
    public Element? PointerLockElement => _pointerLockElement;

    /// <summary>
    /// Locks the mouse pointer: it stays where it is, hidden, and how far the mouse moves goes to
    /// <paramref name="element"/> and up (<see cref="Element.PointerMotion"/>), without end: for looking around a scene, or
    /// dragging a value further than the screen is wide. Presses and scrolls go on as ever, where the pointer stays.
    /// </summary>
    /// <remarks>
    /// The lock ends with <see cref="ReleasePointer"/>, when the window loses the keyboard (the user switched to another
    /// app, a dialog came up), and when the element leaves the window, is hidden or disabled. Esc doesn't end it by itself:
    /// an app that locks for longer than a press should let go on it, and say so.
    /// </remarks>
    /// <returns>Whether it is locked: false where the platform can't, and while the window doesn't have the keyboard.</returns>
    /// <exception cref="InvalidOperationException">The element isn't in the window, or the window isn't open.</exception>
    public bool LockPointer(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var view = _view ?? throw new InvalidOperationException("The window isn't open.");
        if (element.Window != this) throw new InvalidOperationException("Only an element in the window can take the locked pointer's motion.");
        if (!element.IsEffectivelyEnabled || !view.TrySetPointerLock(PointerLock.Locked)) return false;
        DismissToolTip();
        _pointerLockElement = element;
        _pointerLock.Value = PointerLock.Locked;
        return true;
    }

    /// <summary>
    /// Keeps the mouse pointer inside the window, where it moves and shows as ever, until <see cref="ReleasePointer"/> or
    /// the window loses the keyboard: for a view that scrolls while the pointer pushes against its edge, on several
    /// screens too.
    /// </summary>
    /// <returns>Whether it is kept: false where the platform can't (macOS), and while the window doesn't have the keyboard.</returns>
    public bool ConfinePointer()
    {
        var view = _view ?? throw new InvalidOperationException("The window isn't open.");
        if (!view.TrySetPointerLock(PointerLock.Confined)) return false;
        _pointerLockElement = null;
        _pointerLock.Value = PointerLock.Confined;
        return true;
    }

    /// <summary>Lets go of the pointer, locked or confined; nothing while the window doesn't hold it.</summary>
    public void ReleasePointer()
    {
        if (_pointerLock.Peek() == PointerLock.None) return;
        _ = _view?.TrySetPointerLock(PointerLock.None);
        ForgetPointerLock();
    }

    private void ForgetPointerLock()
    {
        _pointerLockElement = null;
        _pointerLock.Value = PointerLock.None;
    }

    void IViewHandler.OnPointerLockEnded() => ForgetPointerLock();

    void IViewHandler.OnPointerMotion(in PointerMotion motion) =>
        Reactive.Reactive.Batch((this, motion), static state => state.Item1.RouteMotion(state.motion));

    private void RouteMotion(in PointerMotion motion)
    {
        _lastInputWasKeyboard = false;
        if (_pointerLockElement is not { } target || target.Window != this) return;
        var args = _dispatchDepth == 0 ? _motionArgs : new PointerMotionEventArgs();
        args.Motion = motion;
        args.Source = target;
        args.Handled = false;
        _dispatchDepth++;
        try
        {
            for (var element = target; element is not null && !args.Handled; element = element.Parent)
            {
                element.OnPointerMotion(args);
                if (element.Window != this) break;
            }
        }
        finally
        {
            _dispatchDepth--;
            args.Source = null!;
        }
    }
}
