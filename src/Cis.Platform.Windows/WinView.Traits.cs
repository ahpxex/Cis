using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>What the app asks of the window beyond its size and place: how it is drawn, whether captures have it, its ratio, kiosk mode, the taskbar, its buttons.</summary>
internal sealed unsafe partial class WinView
{
    private float _opacity = 1;

    /// <remarks>A layered window drawn at an alpha, by the DWM; layered only while it isn't opaque, or ignores the pointer.</remarks>
    public bool TrySetOpacity(float opacity)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!(opacity is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity is from 0 to 1.");
        _opacity = opacity;
        var layered = _ignoresPointer || opacity < 1;
        // Told its opacity before it stops being layered, which it otherwise keeps for the next time.
        if (layered) SetExStyle(WS_EX_LAYERED, true);
        _ = SetLayeredWindowAttributes(Handle, 0, (byte)MathF.Round(opacity * 255), LWA_ALPHA);
        if (!layered) SetExStyle(WS_EX_LAYERED, false);
        return true;
    }

    /// <summary>Sets or clears a bit of the window's extended style, leaving those that are the system's.</summary>
    private void SetExStyle(uint bit, bool on)
    {
        var now = GetWindowLongPtrW(Handle, GWL_EXSTYLE);
        var then = on ? now | (nint)bit : now & ~(nint)bit;
        if (then != now) _ = SetWindowLongPtrW(Handle, GWL_EXSTYLE, then);
    }

    public bool TrySetContentProtected(bool isProtected)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!isProtected) return SetWindowDisplayAffinity(Handle, WDA_NONE) != 0;
        return SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE) != 0 || SetWindowDisplayAffinity(Handle, WDA_MONITOR) != 0;
    }

    private AspectRatio? _aspectRatio;

    public bool TrySetAspectRatio(float? ratio, Size chrome = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _aspectRatio = AspectRatio.Of(ratio, chrome);
        return true;
    }

    /// <summary>
    /// <c>WM_SIZING</c>: the rectangle the user is dragging the window to, by the edge or corner given, made one whose
    /// content has the ratio: the edges dragged move, and for an edge alone, the bottom or the right one with it.
    /// </summary>
    private void KeepRatio(in AspectRatio ratio, nuint edge, RECT* rect)
    {
        var left = edge is WMSZ_LEFT or WMSZ_TOPLEFT or WMSZ_BOTTOMLEFT;
        var top = edge is WMSZ_TOP or WMSZ_TOPLEFT or WMSZ_TOPRIGHT;
        var across = left || edge is WMSZ_RIGHT or WMSZ_TOPRIGHT or WMSZ_BOTTOMRIGHT;
        var down = top || edge is WMSZ_BOTTOM or WMSZ_BOTTOMLEFT or WMSZ_BOTTOMRIGHT;
        // The frame around the content, whatever its size.
        var frame = OuterRect(new System.Drawing.Size(0, 0), _dpi);
        var scale = Scale;
        var size = ratio.Follow(new Size((rect->Width - frame.Width) / scale, (rect->Height - frame.Height) / scale), across, down, _minSize, EffectiveMaxSize);
        var width = (int)MathF.Round(size.Width * scale) + frame.Width;
        var height = (int)MathF.Round(size.Height * scale) + frame.Height;
        if (left) rect->Left = rect->Right - width;
        else rect->Right = rect->Left + width;
        if (top) rect->Top = rect->Bottom - height;
        else rect->Bottom = rect->Top + height;
    }

    /// <remarks>Which desktops show a window is the user's to say in the task view: Windows has nothing public to ask.</remarks>
    public bool TrySetOnAllDesktops(bool onAllDesktops) => false;

    // Whether the window is in kiosk mode, and whether it was in full screen, or going there, as that began.
    private bool _kiosk;
    private bool _fullScreenBeforeKiosk;

    /// <remarks>Full screen above every other window, the taskbar among them, that F11 doesn't leave.</remarks>
    public bool TrySetKiosk(bool kiosk)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!HasStandardFrame) return false;
        if (kiosk == _kiosk) return true;
        if (kiosk) _fullScreenBeforeKiosk = _wantsFullScreen;
        _kiosk = kiosk;
        ApplyTopmost();
        GoFullScreen(kiosk || _fullScreenBeforeKiosk);
        return true;
    }

    // Whether the taskbar and Alt+Tab have the window.
    private bool _listed = true;

    /// <remarks>
    /// Alt+Tab leaves out tool windows, so it is one while it isn't listed; the taskbar, which looks at the style only as
    /// a window shows, is told to take the button away or put it back.
    /// </remarks>
    public bool TrySetListed(bool listed)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_kind != WindowKind.Standard || _owner is not null) return false;
        if (listed == _listed) return true;
        var client = ClientRectOnScreen();
        _listed = listed;
        SetExStyle(WS_EX_APPWINDOW, listed);
        SetExStyle(WS_EX_TOOLWINDOW, !listed);
        RefreshFrame(client);
        _platform.Tile?.ShowButton(Handle, listed);
        return true;
    }

    private bool _buttonsHidden;

    /// <remarks>The system's title bar has its buttons with the window's menu (<c>WS_SYSMENU</c>), icon and all; the user still closes the window with Alt+F4.</remarks>
    public bool TrySetWindowButtons(bool visible, Point? position = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_borderless || _titleBar != TitleBarStyle.Standard || position is not null) return false;
        if (_buttonsHidden != visible) return true;
        _buttonsHidden = !visible;
        RefreshStyle();
        return true;
    }

    /// <summary>
    /// The frame changed with the window's style: drawn anew around the content, which stays where it was,
    /// <paramref name="client"/> on the screen (maximized or in full screen, the window stays and the content gives).
    /// </summary>
    private void RefreshFrame(RECT client)
    {
        var flags = SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED;
        if (_minimized || _fullScreen || IsZoomed(Handle) != 0) flags |= SWP_NOMOVE | SWP_NOSIZE;
        var outer = OuterRect(new System.Drawing.Size(client.Width, client.Height), _dpi);
        _ = SetWindowPos(Handle, 0, client.Left + outer.Left, client.Top + outer.Top, outer.Width, outer.Height, flags);
    }
}
