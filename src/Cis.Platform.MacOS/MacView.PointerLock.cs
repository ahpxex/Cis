using System.Numerics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>The view's hold of the pointer: disconnected from the mouse, whose events then tell only how far it moved.</summary>
internal sealed unsafe partial class MacView
{
    // Whether the pointer is locked for the view (PointerLock.Locked); macOS has no way to confine it.
    private bool _pointerLocked;

    public bool TrySetPointerLock(PointerLock mode)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (mode == PointerLock.None)
        {
            ReleasePointerLock();
            return true;
        }
        if (mode != PointerLock.Locked || !_keyWindow || _ignoresPointer) return false;
        if (_pointerLocked) return true;
        // Only the app in front may: a panel can have the keyboard while another app is.
        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        if (!Msg.SendBool(app, Sel.Get("isActive")) || Native.CGAssociateMouseAndMouseCursorPosition(0) != 0) return false;
        _pointerLocked = true;
        ShowCursor();
        return true;
    }

    /// <summary>Has the pointer follow the mouse again, from where it stayed.</summary>
    private void ReleasePointerLock()
    {
        if (!_pointerLocked) return;
        _pointerLocked = false;
        _ = Native.CGAssociateMouseAndMouseCursorPosition(1);
        if (!_closed) ShowCursor();
    }

    /// <summary>The window lost the keyboard: the pointer is the user's again, and the handler hears it.</summary>
    private void EndPointerLock()
    {
        if (!_pointerLocked) return;
        ReleasePointerLock();
        _handler.OnPointerLockEnded();
    }

    /// <summary>A mouse event while the pointer is locked: how far the mouse moved (AppKit's deltas, y down here).</summary>
    private void OnMouseMotion(nint e)
    {
        var delta = new Vector2((float)Msg.SendDouble(e, Sel.Get("deltaX")), (float)Msg.SendDouble(e, Sel.Get("deltaY")));
        if (delta == Vector2.Zero) return;
        _handler.OnPointerMotion(new PointerMotion(delta, _pointer.Buttons, EventTranslation.Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))),
            EventTranslation.Timestamp(e)));
    }
}
