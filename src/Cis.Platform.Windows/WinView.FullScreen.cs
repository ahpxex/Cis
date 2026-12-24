using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// Full screen: the window covers the whole of its monitor, the taskbar included, without a frame or a caption, as
/// Windows' own apps do with F11 (Edge, File Explorer).
/// </summary>
/// <remarks>
/// <para>
/// Windows has no full screen of its own, so the window becomes a popup (<c>WS_POPUP</c>, no caption, no resizing edge)
/// the size of its monitor; the shell moves the taskbar behind a window that covers a monitor while it is in front.
/// Where it was is kept as Windows keeps it (<c>WINDOWPLACEMENT</c>: the bounds it goes back to, maximized or not), and
/// given back as it leaves, with the window's own style. Neither the user nor the app moves or resizes it meanwhile;
/// a new DPI (moved to another monitor with Windows+Shift+arrow) makes it cover that monitor.
/// </para>
/// <para>
/// The change is made in posted work, as the contract has it told only after the request returned; asked again before
/// then, the last request is the one kept. With no title bar, the safe area is empty: the window's own buttons, drawn
/// in an overlaid title bar's strip, go with it, and the app's menu bar takes a row of its own.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private bool _fullScreen;
    private bool _wantsFullScreen;
    private bool _fullScreenPosted;

    // Where the window was as it went into full screen, given back as it leaves.
    private WINDOWPLACEMENT _beforeFullScreen;

    /// <summary>Whether the window is in full screen, or going in or out.</summary>
    private bool InFullScreenOrGoing => _fullScreen || _fullScreenPosted;

    public bool TrySetFullScreen(bool fullScreen)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A panel or a window without a frame has no full screen of its own.
        if (!HasStandardFrame || _kiosk) return false;
        GoFullScreen(fullScreen);
        return true;
    }

    private void GoFullScreen(bool fullScreen)
    {
        _wantsFullScreen = fullScreen;
        if (!_fullScreenPosted && fullScreen != _fullScreen)
        {
            _fullScreenPosted = true;
            _platform.Dispatcher.Post(ChangeFullScreen);
        }
    }

    private void ChangeFullScreen()
    {
        _fullScreenPosted = false;
        if (_closed || _wantsFullScreen == _fullScreen) return;
        if (_wantsFullScreen) EnterFullScreen();
        else LeaveFullScreen();
        // Told by the size's change already, unless nothing moved (a window that covered its monitor).
        if (!_closed) TellPlacement();
    }

    private void EnterFullScreen()
    {
        // Back from the taskbar first: what Windows keeps of a minimized window is where it goes back to, not where it is.
        if (_minimized) _ = ShowWindow(Handle, SW_RESTORE);
        if (_closed) return;
        var placement = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
        _ = GetWindowPlacement(Handle, &placement);
        _beforeFullScreen = placement;
        _fullScreen = true;
        // The popup's style, without WS_MAXIMIZE: a maximized window is no longer that (IsZoomed), and goes back to it.
        _ = SetWindowLongPtrW(Handle, GWL_STYLE, (nint)(Style | (IsWindowVisible(Handle) != 0 ? WS_VISIBLE : 0)));
        CoverMonitor(MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST));
    }

    private void LeaveFullScreen()
    {
        _fullScreen = false;
        _ = SetWindowLongPtrW(Handle, GWL_STYLE, (nint)(Style | (IsWindowVisible(Handle) != 0 ? WS_VISIBLE : 0)));
        var placement = _beforeFullScreen;
        var maximized = placement.showCmd == SW_SHOWMAXIMIZED;
        // Shown as it was, and hidden or minimized still if it is now, without taking the keyboard.
        placement.showCmd = (uint)(_hidden || IsWindowVisible(Handle) == 0 ? SW_HIDE
            : _minimized ? SW_SHOWMINNOACTIVE
            : maximized ? SW_SHOWMAXIMIZED
            : SW_SHOWNOACTIVATE);
        placement.flags = maximized && _minimized ? WPF_RESTORETOMAXIMIZED : 0;
        _ = SetWindowPlacement(Handle, &placement);
        if (_closed) return;
        _ = SetWindowPos(Handle, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>Puts the window over the whole of <paramref name="monitor"/>, in front of the other windows.</summary>
    private void CoverMonitor(nint monitor)
    {
        var bounds = WinScreens.InfoOf(monitor).rcMonitor;
        _ = SetWindowPos(Handle, HWND_TOP, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_FRAMECHANGED | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// F11, the key Windows' own apps go into full screen and out with, where the handler left it: into it as the user
    /// can maximize the window (<see cref="WindowAbilities.Maximize"/>), out of it always.
    /// </summary>
    private bool ToggleFullScreenByKey(in KeyEvent e)
    {
        if (e.Key != Key.F11 || e.Modifiers != KeyModifiers.None || e.IsRepeat || !HasStandardFrame) return false;
        var into = !(_fullScreenPosted ? _wantsFullScreen : _fullScreen);
        const WindowAbilities CanFill = WindowAbilities.Maximize | WindowAbilities.Resize;
        if (into && (_abilities & CanFill) != CanFill) return false;
        return TrySetFullScreen(into);
    }
}
