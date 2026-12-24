using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The web pages shown over the view (<see cref="WinWebView"/>): child windows of its own, which share the keyboard with it.
/// </summary>
/// <remarks>
/// The view has the keyboard, as its handler hears it, while Windows gave it to the view's window or to a page's in it;
/// which of the two keys go to is Windows' focus. As the user comes back to the app Windows gives the view's window the
/// keyboard, and the page that had it when they left gets it back. What the user types in a page the engine gets itself;
/// shortcuts it asks about first (<see cref="WinWebView"/>), and the handler has them as any others.
/// </remarks>
internal sealed unsafe partial class WinView
{
    private readonly List<WinWebView> _webViews = [];

    // The page that had the keyboard as Windows took it from the app.
    private WinWebView? _pageLeft;

    internal bool IsClosed => _closed;

    // The page automation's button went down in, which has the moves until it goes up.
    private WinWebView? _pagePressed;

    /// <summary>The page the view's keys go to while Windows hasn't given it the keyboard.</summary>
    internal WinWebView? HeldPage { get; private set; }

    internal void HoldForPage(WinWebView? web)
    {
        if (HeldPage == web) return;
        HeldPage?.ActAsFocused(false);
        HeldPage = web;
        web?.ActAsFocused(true);
    }

    /// <summary>The page the window's keys go to; null when they go to the view.</summary>
    internal WinWebView? PageWithKeyboard
    {
        get
        {
            foreach (var web in _webViews)
            {
                if (web.HasKeyboard) return web;
            }
            return null;
        }
    }

    internal void AddWebView(WinWebView web) => _webViews.Add(web);

    internal void RemoveWebView(WinWebView web)
    {
        _webViews.Remove(web);
        ForgetPage(web);
    }

    /// <summary>The keyboard is no longer <paramref name="web"/>'s, nor to be given back to it.</summary>
    internal void ForgetPage(WinWebView web)
    {
        if (HeldPage == web) HoldForPage(null);
        if (_pageLeft == web) _pageLeft = null;
        if (_pagePressed == web) _pagePressed = null;
    }

    /// <summary>The page at <paramref name="position"/>, the pointer there being its; null for none.</summary>
    private WinWebView? PageAt(Point position)
    {
        foreach (var web in _webViews)
        {
            if (web.Covers(position)) return web;
        }
        return null;
    }

    /// <summary>Whether <paramref name="window"/>, which Windows gives the keyboard, is a page's of this view.</summary>
    private bool IsPageWindow(nint window)
    {
        if (window == 0) return false;
        foreach (var web in _webViews)
        {
            if (web.IsShown && IsChild(web.HostHandle, window) != 0) return true;
        }
        return false;
    }

    /// <summary><paramref name="web"/> got Windows' keyboard, or lost it.</summary>
    internal void OnPageKeyboard(WinWebView web, bool focused)
    {
        if (focused)
        {
            _pageLeft = null;
            if (!_keyboard) OnKeyboard(true);
            return;
        }
        var now = GetFocus();
        // To the view itself, or another page of it: the keyboard stays with the view.
        if (now == Handle || IsPageWindow(now)) return;
        _pageLeft = web;
        if (_keyboard) OnKeyboard(false);
    }

    /// <summary>The view's window got the keyboard, as the user came back or first came: the page that had it, or was to, does.</summary>
    private void ReturnKeyboardToPage()
    {
        if ((_pageLeft ?? HeldPage) is not { IsShown: true } web) return;
        _pageLeft = null;
        HoldForPage(null);
        web.Focus(Platform.WebFocus.Current);
    }

    /// <summary>
    /// A key pressed in a page that may be a shortcut: the handler's first, if it is one (with Ctrl or Alt, or a function
    /// key). Whether it was used.
    /// </summary>
    internal bool OnPageKey(KeyEventKind kind, uint virtualKey, int lParam)
    {
        var e = KeyEventOf(kind, virtualKey, lParam);
        if (e.PhysicalKey != Key.Unidentified) _keysDown[(int)e.PhysicalKey] = kind == KeyEventKind.Down ? (int)virtualKey : 0;
        return IsShortcut(e.Key, e.Modifiers) && _handler.OnKey(e);
    }

    /// <summary>Whether automation's mouse is a page's: over one, or let go of where one was pressed. The pointer leaves the view then.</summary>
    private bool SendMouseToPage(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount, TimeSpan time)
    {
        if (_webViews.Count == 0 || _pointer.Buttons != PointerButtons.None) return false;
        if ((_pagePressed ?? PageAt(position)) is not { } page) return false;
        if (_pointer.IsHovering) _pointer.Exited(position, modifiers, time);
        var held = _pagePressed is null ? PointerButtons.None : PointerButtons.Primary;
        if (kind == PointerEventKind.Down) _pagePressed = page;
        else if (kind == PointerEventKind.Up) _pagePressed = null;
        page.SendMouse(kind, position, button, kind == PointerEventKind.Down ? button : kind == PointerEventKind.Up ? PointerButtons.None : held, modifiers, clickCount);
        return true;
    }

    // Ctrl and Alt together are AltGr, which types.
    private static bool IsShortcut(Key key, KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) is KeyModifiers.Control or KeyModifiers.Alt || key is >= Key.F1 and <= Key.F24;

    private void TellPagesMoved()
    {
        foreach (var web in _webViews) web.OnOwnerMoved();
    }

    /// <summary>The view closes: its pages go out of it, and live on for whoever has them.</summary>
    private void TakeOutWebViews()
    {
        while (_webViews.Count > 0) _webViews[^1].TakeOut();
    }
}
