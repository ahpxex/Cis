using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>What the app asks of the window beyond its size and place: how it is drawn, where it shows and is listed, kiosk mode, its buttons.</summary>
internal sealed unsafe partial class MacView
{
    public bool TrySetOpacity(float opacity)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!(opacity is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity is from 0 to 1.");
        Msg.SendVoid(_window, Sel.Get("setAlphaValue:"), (double)opacity);
        return true;
    }

    public bool TrySetContentProtected(bool isProtected)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        Msg.SendVoid(_window, Sel.Get("setSharingType:"), isProtected ? NS.WindowSharingNone : NS.WindowSharingReadOnly);
        return true;
    }

    /// <summary>AppKit keeps the ratio as the user resizes and zooms the window, of the whole content: with a chrome beside it, it can't.</summary>
    public bool TrySetAspectRatio(float? ratio, Size chrome = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var kept = AspectRatio.Of(ratio, chrome);
        if (kept is not null && chrome != default) return false;
        // The ratio and the increments replace each other: increments of a point are AppKit's own, for no ratio.
        if (kept is { } value) Msg.SendVoid(_window, Sel.Get("setContentAspectRatio:"), new CGSize(value.Ratio, 1));
        else Msg.SendVoid(_window, Sel.Get("setContentResizeIncrements:"), new CGSize(1, 1));
        return true;
    }

    // Whether the window shows on every desktop, and whether macOS lists it for switching.
    private bool _onAllDesktops;
    private bool _listed = true;

    public bool TrySetOnAllDesktops(bool onAllDesktops)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // A popup window goes with its owner.
        if (_kind == WindowKind.Popup) return false;
        _onAllDesktops = onAllDesktops;
        UpdateCollectionBehavior();
        return true;
    }

    public bool TrySetListed(bool listed)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_kind != WindowKind.Standard || _owner is not null) return false;
        _listed = listed;
        UpdateCollectionBehavior();
        Msg.SendVoid(_window, Sel.Get("setExcludedFromWindowsMenu:"), !listed);
        return true;
    }

    /// <summary>
    /// Says which desktops show the window and whether Mission Control and Command+` take it in. A standard window says
    /// both outright: above the normal level (<see cref="TrySetTopmost"/>) it would otherwise follow the user to every
    /// desktop and leave the cycle. (They are the normal level's defaults, so they change nothing there.)
    /// </summary>
    private void UpdateCollectionBehavior()
    {
        var behavior = Msg.Send(_window, Sel.Get("collectionBehavior")) & ~NS.WindowCollectionCanJoinAllSpaces;
        if (_onAllDesktops) behavior |= NS.WindowCollectionCanJoinAllSpaces;
        if (_kind == WindowKind.Standard)
        {
            const nint Listed = NS.WindowCollectionManaged | NS.WindowCollectionParticipatesInCycle;
            const nint Unlisted = NS.WindowCollectionTransient | NS.WindowCollectionIgnoresCycle;
            behavior = (behavior & ~(Listed | Unlisted)) | (_listed ? Listed : Unlisted);
        }
        Msg.SendVoid(_window, Sel.Get("setCollectionBehavior:"), behavior);
    }

    // What kiosk mode holds back while the window is in full screen. AppKit takes these only together with a hidden Dock.
    private const nint KioskPresentation =
        NS.PresentationFullScreen | NS.PresentationHideDock | NS.PresentationHideMenuBar | NS.PresentationDisableAppleMenu |
        NS.PresentationDisableProcessSwitching | NS.PresentationDisableForceQuit | NS.PresentationDisableSessionTermination |
        NS.PresentationDisableHideApplication;

    // Whether the window is in kiosk mode, and whether it was in full screen, or going there, as that began.
    private bool _kiosk;
    private bool _fullScreenBeforeKiosk;

    public bool TrySetKiosk(bool kiosk)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!HasStandardFrame) return false;
        if (kiosk == _kiosk) return true;
        using var pool = AutoreleasePool.Push();
        if (kiosk) _fullScreenBeforeKiosk = _wantsFullScreen;
        _kiosk = kiosk;
        // Going into full screen, AppKit asks what to hold back (PresentationInFullScreen); there already, or staying, it is told.
        if (_fullScreen && !_inTransition && _fullScreenBeforeKiosk) SetPresentation(kiosk ? KioskPresentation : NS.PresentationFullScreen);
        ChangeFullScreen(kiosk || _fullScreenBeforeKiosk);
        return true;
    }

    private static void SetPresentation(nint options) =>
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")), Sel.Get("setPresentationOptions:"), options);

    /// <summary>What the system holds back while the window is in full screen, asked as it goes in.</summary>
    internal nint PresentationInFullScreen(nint proposed) => _kiosk ? KioskPresentation : proposed;

    // The buttons as the app asks for them (TrySetWindowButtons), and where AppKit had them before the first move: the
    // height of the title bar they are in, and the origin of each there.
    private bool _buttonsHidden;
    private Point? _buttonsPosition;
    private double _titleBarHeight;
    private readonly CGPoint[] _buttonOrigins = new CGPoint[3];

    private static readonly nint[] s_windowButtonKinds = [NS.WindowCloseButton, NS.WindowMiniaturizeButton, NS.WindowZoomButton];

    public bool TrySetWindowButtons(bool visible, Point? position = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_movesFromAnywhere || _kind == WindowKind.Popup || (position is not null && !_overlaidTitleBar)) return false;
        using var pool = AutoreleasePool.Push();
        _buttonsHidden = !visible;
        ShowWindowButtons(visible);
        var moved = _buttonsPosition is not null;
        _buttonsPosition = position;
        if (position is not null) PlaceWindowButtons();
        else if (moved) RestoreWindowButtons();
        // The strip the title bar takes from the content is another one now, which AppKit doesn't always tell.
        OnGeometryChanged();
        return true;
    }

    /// <summary>How high the title bar is for the buttons where the app asked for them; 0 where AppKit has them, or none are in the window.</summary>
    private double MovedTitleBarHeight()
    {
        if (_buttonsPosition is not { } position || _fullScreen || _inTransition) return 0;
        var button = Msg.Send(_window, Sel.Get("standardWindowButton:"), NS.WindowCloseButton);
        return button == 0 ? 0 : Msg.SendRect(button, Sel.Get("frame")).Height + (2 * position.Y);
    }

    private void ShowWindowButtons(bool visible)
    {
        foreach (var kind in s_windowButtonKinds)
        {
            var button = Msg.Send(_window, Sel.Get("standardWindowButton:"), kind);
            if (button != 0) Msg.SendVoid(button, Sel.Get("setHidden:"), !visible);
        }
    }

    /// <summary>The view the title bar is in, which is as high as the title bar: the parent of the buttons' parent. 0 without buttons.</summary>
    private nint TitleBarContainer()
    {
        var button = Msg.Send(_window, Sel.Get("standardWindowButton:"), NS.WindowCloseButton);
        var titleBar = button == 0 ? 0 : Msg.Send(button, Sel.Get("superview"));
        return titleBar == 0 ? 0 : Msg.Send(titleBar, Sel.Get("superview"));
    }

    /// <summary>
    /// Puts the buttons where the app asked, if it did. AppKit has no call for it: the title bar is made as high as puts
    /// the row in its middle, so its own layout agrees, and the buttons are moved across in it. AppKit lays the title bar
    /// out anew when the window's style, appearance or key state changes and when it comes back from full screen, so it is
    /// done again then; in full screen the buttons are the menu bar's.
    /// </summary>
    private void PlaceWindowButtons()
    {
        if (_buttonsHidden) ShowWindowButtons(false);
        if (_buttonsPosition is not { } position || _fullScreen || _inTransition) return;
        var container = TitleBarContainer();
        if (container == 0) return;
        if (_titleBarHeight == 0) RememberWindowButtons(container);
        SetTitleBarHeight(container, MovedTitleBarHeight());
        for (var i = 0; i < s_windowButtonKinds.Length; i++)
            MoveWindowButton(i, new CGPoint(position.X + _buttonOrigins[i].X - _buttonOrigins[0].X, position.Y));
    }

    private void RememberWindowButtons(nint container)
    {
        _titleBarHeight = Msg.SendRect(container, Sel.Get("frame")).Height;
        for (var i = 0; i < s_windowButtonKinds.Length; i++)
            _buttonOrigins[i] = Msg.SendRect(Msg.Send(_window, Sel.Get("standardWindowButton:"), s_windowButtonKinds[i]), Sel.Get("frame")).Origin;
    }

    /// <summary>Puts the title bar and its buttons back where AppKit had them.</summary>
    private void RestoreWindowButtons()
    {
        var container = TitleBarContainer();
        if (container == 0 || _titleBarHeight == 0) return;
        SetTitleBarHeight(container, _titleBarHeight);
        for (var i = 0; i < s_windowButtonKinds.Length; i++) MoveWindowButton(i, _buttonOrigins[i]);
        _titleBarHeight = 0;
    }

    private void SetTitleBarHeight(nint container, double height)
    {
        var frame = Msg.SendRect(container, Sel.Get("frame"));
        var window = Msg.SendRect(_window, Sel.Get("frame")).Height;
        Msg.SendVoid(container, Sel.Get("setFrame:"), new CGRect(frame.X, window - height, frame.Width, height));
    }

    private void MoveWindowButton(int index, CGPoint origin)
    {
        var button = Msg.Send(_window, Sel.Get("standardWindowButton:"), s_windowButtonKinds[index]);
        if (button != 0) Msg.SendVoid(button, Sel.Get("setFrameOrigin:"), origin);
    }
}
