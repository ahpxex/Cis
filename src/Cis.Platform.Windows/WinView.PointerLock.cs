using System.Numerics;
using static Cis.Interop.Windows.NotifyIcon;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The view's hold of the pointer: kept within the content, or on the pixel it is on, the mouse's motion then told as raw input.</summary>
/// <remarks>
/// Windows keeps the pointer within a rectangle of the screen (<c>ClipCursor</c>) until another app comes to the front or
/// the rectangle is set again; it is set anew as the window moves or changes size. Raw input is what the mouse counted,
/// before the user's pointer speed and acceleration; a device that gives places instead (a remote session, a virtual
/// machine's) is told by how far each is from the last.
/// </remarks>
internal sealed unsafe partial class WinView
{
    private PointerLock _pointerLock;
    // Where on the screen the locked pointer stays.
    private POINT _lockedAt;
    // The last place of a device that gives places, once it gave one.
    private Vector2? _rawPlace;

    /// <summary>How the view holds the pointer (for the window tests).</summary>
    internal PointerLock HeldPointer => _pointerLock;

    public bool TrySetPointerLock(PointerLock mode)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (mode == PointerLock.None)
        {
            ReleasePointerLock();
            return true;
        }
        if (_ignoresPointer || !_keyboard) return false;
        if (_pointerLock == mode) return true;
        ReleasePointerLock();
        if (mode == PointerLock.Locked)
        {
            if (!ListenToMouse(true)) return false;
            POINT at;
            _ = GetCursorPos(&at);
            // The pointer may be elsewhere (locked by a key): it is locked over the content, so presses go to the view.
            var content = ClientRectOnScreen();
            at.X = Math.Clamp(at.X, content.Left, Math.Max(content.Left, content.Right - 1));
            at.Y = Math.Clamp(at.Y, content.Top, Math.Max(content.Top, content.Bottom - 1));
            _lockedAt = at;
            _rawPlace = null;
        }
        _pointerLock = mode;
        if (!HoldPointer())
        {
            ReleasePointerLock();
            return false;
        }
        if (mode == PointerLock.Locked) ShowCursor();
        return true;
    }

    /// <summary>The content's bounds on the screen, in pixels.</summary>
    private RECT ClientRectOnScreen()
    {
        RECT client;
        _ = GetClientRect(Handle, &client);
        var origin = new POINT();
        _ = ClientToScreen(Handle, &origin);
        return new RECT { Left = origin.X, Top = origin.Y, Right = origin.X + client.Width, Bottom = origin.Y + client.Height };
    }

    /// <summary>
    /// Keeps the pointer where the hold has it, as the window is now; while the user moves or resizes it, the system
    /// moves the pointer with it. True when nothing is held.
    /// </summary>
    private bool HoldPointer()
    {
        if (_pointerLock == PointerLock.None || _sizing) return true;
        var rect = _pointerLock == PointerLock.Confined ? ClientRectOnScreen()
            : new RECT { Left = _lockedAt.X, Top = _lockedAt.Y, Right = _lockedAt.X + 1, Bottom = _lockedAt.Y + 1 };
        return ClipCursor(&rect) != 0;
    }

    /// <summary>Asks for the mouse's raw input, or for no more of it. The registration is the process's: one view holds the pointer at a time.</summary>
    private bool ListenToMouse(bool listen)
    {
        var device = new RAWINPUTDEVICE
        {
            usUsagePage = HID_USAGE_PAGE_GENERIC,
            usUsage = HID_USAGE_GENERIC_MOUSE,
            dwFlags = listen ? 0 : RIDEV_REMOVE,
            hwndTarget = listen ? Handle : 0,
        };
        return RegisterRawInputDevices(&device, 1, (uint)sizeof(RAWINPUTDEVICE)) != 0;
    }

    /// <summary>Lets the pointer go, telling no one.</summary>
    private void ReleasePointerLock()
    {
        if (_pointerLock == PointerLock.None) return;
        var locked = _pointerLock == PointerLock.Locked;
        _pointerLock = PointerLock.None;
        _ = ClipCursor(null);
        if (!locked) return;
        _ = ListenToMouse(false);
        if (!_closed) ShowCursor();
    }

    /// <summary>The view lost the keyboard: the pointer is the user's again, and the handler hears it.</summary>
    private void EndPointerLock()
    {
        if (_pointerLock == PointerLock.None) return;
        ReleasePointerLock();
        _handler.OnPointerLockEnded();
    }

    /// <summary>Raw input came: how far the mouse moved, to the handler, in the window's logical units.</summary>
    private void OnRawInput(nint input)
    {
        if (_pointerLock != PointerLock.Locked) return;
        RAWINPUTMOUSE data;
        var size = (uint)sizeof(RAWINPUTMOUSE);
        if (GetRawInputData(input, RID_INPUT, &data, &size, (uint)sizeof(RAWINPUTHEADER)) == uint.MaxValue || data.header.dwType != RIM_TYPEMOUSE) return;
        if (MotionOf(data.mouse) is not { } moved || moved == Vector2.Zero) return;
        _handler.OnPointerMotion(new PointerMotion(moved / Scale, _pointer.Buttons, KeyCodes.Modifiers(), MessageTime));
    }

    /// <summary>How far the mouse's input says it moved, in pixels; null for the first place of a device that gives places.</summary>
    private Vector2? MotionOf(in RAWMOUSE mouse)
    {
        var value = new Vector2(mouse.lLastX, mouse.lLastY);
        if ((mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0) return value;
        var whole = (mouse.usFlags & MOUSE_VIRTUAL_DESKTOP) != 0;
        var place = value / 65535 * new Vector2(GetSystemMetrics(whole ? SM_CXVIRTUALSCREEN : SM_CXSCREEN), GetSystemMetrics(whole ? SM_CYVIRTUALSCREEN : SM_CYSCREEN));
        var last = _rawPlace;
        _rawPlace = place;
        return last is null ? null : place - last;
    }
}
