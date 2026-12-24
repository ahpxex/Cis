using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// What kind of window the view is (<see cref="ViewOptions.Kind"/>), the view it belongs to (<see cref="ViewOptions.Owner"/>),
/// and whether what is behind it shows through (<see cref="ViewOptions.Transparent"/>, <see cref="ViewOptions.Backdrop"/>,
/// <see cref="ViewOptions.IgnoresPointer"/>).
/// </summary>
/// <remarks>
/// <para>
/// A standard window has a taskbar button and is in Alt+Tab. A panel (<see cref="WindowKind.Utility"/>,
/// <see cref="WindowKind.NonActivating"/>) is a topmost tool window: in neither, above other windows. A utility panel
/// hides as the app goes into the background and comes back with it; activating a non-activating panel doesn't count
/// as the app being active (<see cref="WinPlatform.IsActive"/>), as on macOS, where it takes the keyboard without
/// activating the app. A popup window (<see cref="WindowKind.Popup"/>) is a pop-up window owned by its owner that never
/// activates (<c>WS_EX_NOACTIVATE</c>, and a press answered <c>MA_NOACTIVATE</c>): the owner keeps the keyboard and stays
/// the active window, so the keys go on to it.
/// </para>
/// <para>
/// An owned window is made with its owner as the window's owner: Windows keeps it above the owner, hides it while the
/// owner is minimized (showing it again only if it wasn't hidden meanwhile), and keeps it off the taskbar. The rest of
/// the contract is kept here: it moves with its owner (by as much as the owner moved), hides while the owner is hidden
/// (<see cref="_hiddenWithOwner"/>), and closes before it (the owner closes what it owns before its own window goes, each
/// render thread stopped before its window is destroyed).
/// </para>
/// <para>
/// A see-through window (<see cref="IsComposed"/>) has no surface of its own (<c>WS_EX_NOREDIRECTIONBITMAP</c>): its
/// frames are shown by DirectComposition with their alpha (<see cref="Rendering.D3D11.SwapChainPresenter.Composed"/>),
/// and a material of the DWM's (Mica, Acrylic) shows under them where they are transparent. Whether a window has a
/// surface of its own can't change once it is made, so it is decided first, from whether this session can compose
/// (<see cref="WinPlatform.CanCompose"/>): where it can't, the window is opaque, and says so. The pointer passes through a
/// window that ignores it because it is layered and transparent to hit testing (<c>WS_EX_LAYERED | WS_EX_TRANSPARENT</c>),
/// which with DirectComposition's content needs nothing else.
/// </para>
/// <para>
/// A popup window shown with a frame asked for (Cis.UI asks for its popup's first frame, then shows the window it moved and
/// resized while hidden, perhaps one kept from another popup) goes on the screen only once that frame is drawn
/// (<see cref="_showWhenDrawn"/>): its swap chain still holds what it showed last, which shown first would flash the last
/// popup's picture at the new place. The frame is produced at the next refresh, as any, and the window shows as the render
/// thread has presented it.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private readonly WindowKind _kind;
    private readonly WinView? _owner;
    private readonly List<WinView> _owned = new();
    private readonly bool _composed;
    private readonly bool _transparent;
    private readonly WindowBackdrop _backdrop;
    private readonly bool _ignoresPointer;
    // Hidden while its owner is: it shows again with the owner, unless the app hid it meanwhile.
    private bool _hiddenWithOwner;
    // A utility panel hidden while the app is in the background: it shows again as the app comes back.
    private bool _hiddenWithApp;

    // Whether the window is to show once it has drawn the frame its handler asked for (see the remarks).
    private bool _showWhenDrawn;
    // Where the window's outer rectangle was last seen, while not minimized: the windows it owns move as it moves from there.
    private POINT _lastOrigin;

    /// <summary>The view <paramref name="options"/> say owns the window, checked: a view of this platform, open; a popup window needs one.</summary>
    private static WinView? OwnerOf(WinPlatform platform, ViewOptions options)
    {
        if (options.Owner is { } owner)
        {
            if (owner is not WinView view || view._platform != platform) throw new ArgumentException("A view's owner is a view of the same platform.", nameof(options));
            ObjectDisposedException.ThrowIf(view._closed, view);
            return view;
        }
        if (options.Kind == WindowKind.Popup) throw new ArgumentException("A popup window is shown over its owner: give one.", nameof(options));
        return null;
    }

    /// <summary>The material shown for what was asked: none where the system has no materials (before Windows 11 22H2).</summary>
    private static WindowBackdrop BackdropShown(WindowBackdrop asked) => WinPlatform.HasBackdrops ? asked : WindowBackdrop.None;

    /// <summary>Whether the window's frames are shown by DirectComposition, with their alpha (see the remarks).</summary>
    internal bool IsComposed => _composed;

    internal WindowKind Kind => _kind;

    /// <summary>A standard window with the system's frame: one that can be minimized, maximized and put in full screen.</summary>
    private bool HasStandardFrame => _kind == WindowKind.Standard && !_borderless;

    /// <summary>The views the window owns, in the order they opened (for the window tests).</summary>
    internal IReadOnlyList<WinView> Owned => _owned;

    /// <summary>Whether the window is hidden while its owner is (for the window tests).</summary>
    internal bool IsHiddenWithOwner => _hiddenWithOwner;

    /// <summary>Whether a utility panel is hidden while the app is in the background (for the window tests).</summary>
    internal bool IsHiddenWithApp => _hiddenWithApp;

    /// <summary>Whether the windows it owns are hidden with it: it isn't shown, for any reason but being minimized.</summary>
    private bool HidesOwned => _hidden || _hiddenWithOwner || _hiddenWithApp;

    private uint ExStyle
    {
        get
        {
            uint style = 0;
            // On the taskbar and in Alt+Tab: a standard window of its own. An owned window is on neither.
            if (_kind == WindowKind.Standard && _owner is null && _listed) style |= WS_EX_APPWINDOW;
            // A panel, a popup window or one the app left out (TrySetListed): on neither, and its caption is the small one.
            if (_kind != WindowKind.Standard || !_listed) style |= WS_EX_TOOLWINDOW;
            // A panel floats above other windows, whatever it is asked; a popup window is just above its owner, so
            // topmost only if the owner is (Windows makes owned windows topmost with their owner later).
            if (_topmost || _kiosk || _kind is WindowKind.Utility or WindowKind.NonActivating || (_kind == WindowKind.Popup && _owner!.IsTopmostNow)) style |= WS_EX_TOPMOST;
            if (_kind == WindowKind.Popup) style |= WS_EX_NOACTIVATE;
            if (_composed) style |= WS_EX_NOREDIRECTIONBITMAP;
            if (_ignoresPointer) style |= WS_EX_LAYERED | WS_EX_TRANSPARENT;
            if (_opacity < 1) style |= WS_EX_LAYERED;
            return style;
        }
    }

    /// <summary>Whether the window is topmost now (a panel always is), which a popup window it owns takes as it opens.</summary>
    private bool IsTopmostNow => (GetWindowLongPtrW(Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

    /// <summary>
    /// Right after the window is made: an opaque layered window that ignores the pointer is given its opacity (one that
    /// is composed needs none), the material under it, and the owner learns of it.
    /// </summary>
    private void ApplyShape()
    {
        if (_ignoresPointer && !_composed) _ = SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
        if (_backdrop != WindowBackdrop.None)
        {
            // The frame reaches over the whole client area, so the material is under all of it.
            var margins = new Dwm.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            _ = Dwm.DwmExtendFrameIntoClientArea(Handle, &margins);
            var type = _backdrop switch
            {
                WindowBackdrop.Window => Dwm.DWMSBT_MAINWINDOW,
                WindowBackdrop.Sidebar => Dwm.DWMSBT_TABBEDWINDOW,
                _ => Dwm.DWMSBT_TRANSIENTWINDOW,
            };
            _ = Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_SYSTEMBACKDROP_TYPE, &type, sizeof(uint));
        }
        _owner?._owned.Add(this);
        _lastOrigin = Origin();
    }

    private POINT Origin()
    {
        RECT rect;
        _ = GetWindowRect(Handle, &rect);
        return new POINT { X = rect.Left, Y = rect.Top };
    }

    /// <summary>
    /// Shows the window, activating it if <paramref name="activate"/> (a popup window never), unless its owner is
    /// hidden: then it waits for the owner (<see cref="_hiddenWithOwner"/>). The windows it hid with it show again.
    /// </summary>
    private void ShowIn(bool activate)
    {
        if (_owner is { HidesOwned: true })
        {
            _hiddenWithOwner = true;
            return;
        }
        _hiddenWithOwner = false;
        if (_hiddenWithApp) return;
        if (_kind == WindowKind.Popup && _frameRequested && _ready && IsWindowVisible(Handle) == 0)
        {
            _showWhenDrawn = true;
            _platform.WantFrames();
            return;
        }
        _ = ShowWindow(Handle, !activate || _kind == WindowKind.Popup ? SW_SHOWNA : _minimized ? SW_RESTORE : SW_SHOW);
        ShowOwned();
    }

    /// <summary>
    /// The frame a popup window waited for was submitted (see the remarks): once the render thread presented it, the
    /// window shows.
    /// </summary>
    private void ShowDrawn()
    {
        _loop.WaitIdle();
        _showWhenDrawn = false;
        if (_closed) return;
        _ = ShowWindow(Handle, SW_SHOWNA);
        ShowOwned();
        ReportVisibility();
    }

    /// <summary>Hides the window, and the windows it owns that show with it (they come back as it does).</summary>
    private void HideOut()
    {
        _showWhenDrawn = false;
        HideOwned();
        _ = ShowWindow(Handle, SW_HIDE);
    }

    private void HideOwned()
    {
        foreach (var owned in _owned.ToArray())
        {
            if (owned._closed || owned.HidesOwned) continue;
            owned.HideOut();
            owned._hiddenWithOwner = true;
            owned.ReportVisibility();
        }
    }

    private void ShowOwned()
    {
        foreach (var owned in _owned.ToArray())
        {
            if (owned._closed || !owned._hiddenWithOwner || owned._hidden) continue;
            owned.ShowIn(activate: false);
            owned.ReportVisibility();
        }
    }

    /// <summary>
    /// The app became active or stopped being it (<see cref="WinPlatform.IsActive"/>): a utility panel hides with it and
    /// comes back with it.
    /// </summary>
    internal void OnAppActiveChanged(bool active)
    {
        if (_closed || _kind != WindowKind.Utility) return;
        if (!active)
        {
            if (_hidden || _hiddenWithOwner || _hiddenWithApp || IsWindowVisible(Handle) == 0) return;
            HideOut();
            _hiddenWithApp = true;
        }
        else
        {
            if (!_hiddenWithApp) return;
            _hiddenWithApp = false;
            if (!_hidden) ShowIn(activate: false);
        }
        ReportVisibility();
    }

    /// <summary>The window moved: the windows it owns move by as much, unless it was minimized (or is being restored from it).</summary>
    private void MoveOwned()
    {
        if (_minimized || IsIconic(Handle) != 0) return;
        var origin = Origin();
        var (dx, dy) = (origin.X - _lastOrigin.X, origin.Y - _lastOrigin.Y);
        _lastOrigin = origin;
        if (dx == 0 && dy == 0) return;
        foreach (var owned in _owned.ToArray())
        {
            if (owned._closed) continue;
            var at = owned.Origin();
            _ = SetWindowPos(owned.Handle, 0, at.X + dx, at.Y + dy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
        }
    }

    /// <summary>Closes the windows the view owns, last opened first, before its own goes.</summary>
    private void CloseOwned()
    {
        while (_owned.Count > 0)
        {
            var owned = _owned[^1];
            owned.Dispose();
            _ = _owned.Remove(owned);
        }
    }

    /// <summary>The window went: its owner no longer has it.</summary>
    private void LeaveOwner() => _ = _owner?._owned.Remove(this);
}
