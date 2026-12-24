using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The web pages shown over the view (<see cref="MacWebView"/>): subviews of the content view, which share the window's
/// keyboard and pointer with it.
/// </summary>
/// <remarks>
/// The window has the keyboard as before while a page has it; which of the two its keys go to is AppKit's first
/// responder. Command shortcuts still come to the content view first (<c>performKeyEquivalent:</c> starts at the top), so
/// the app's own work wherever the keyboard is; a key the page leaves comes up the responder chain to the content view.
/// </remarks>
internal sealed partial class MacView
{
    private readonly List<MacWebView> _webViews = [];

    /// <summary>
    /// Whether AppKit may give the content view the keyboard: not by a press while a page has it, as where the keyboard
    /// goes then is the handler's to say (a toolbar's button leaves it in the page); it takes it back by
    /// <see cref="MacWebView.Unfocus"/>.
    /// </summary>
    internal bool AcceptsFirstResponder => _movingKeyboard || PageWithKeyboard is null;

    /// <summary>
    /// The way the keyboard is being given to a view, as <c>keyViewSelectionDirection</c> has it: WebKit starts at the
    /// page's first or last stop by it. Null while the window's own answer stands.
    /// </summary>
    internal nint? KeyViewDirection { get; private set; }

    private bool _movingKeyboard;

    /// <summary>The page the window's keys go to; null when they go to the content view.</summary>
    internal MacWebView? PageWithKeyboard
    {
        get
        {
            foreach (var web in _webViews)
            {
                if (web.IsShown && web.HasKeyboard) return web;
            }
            return null;
        }
    }

    internal void AddWebView(MacWebView web) => _webViews.Add(web);

    internal void RemoveWebView(MacWebView web) => _webViews.Remove(web);

    /// <summary>Makes <paramref name="responder"/> (the content view or a page in it) the first responder.</summary>
    internal void GiveKeyboard(nint responder, WebFocus at)
    {
        // NSWindow.h: NSDirectSelection, NSSelectingNext, NSSelectingPrevious.
        KeyViewDirection = at switch
        {
            WebFocus.First => 1,
            WebFocus.Last => 2,
            _ => 0,
        };
        _movingKeyboard = true;
        try
        {
            Msg.SendBool(_window, Sel.Get("makeFirstResponder:"), responder);
        }
        finally
        {
            _movingKeyboard = false;
            KeyViewDirection = null;
        }
    }

    /// <summary>WebKit passes the keyboard on from <paramref name="view"/>, past the last or first stop of its page; whether it was one of these.</summary>
    internal bool OnKeyViewLeaving(nint view, bool forward)
    {
        if (_closed) return false;
        foreach (var web in _webViews)
        {
            if (web.NativeView != view) continue;
            web.FocusLeaving(forward);
            return true;
        }
        return false;
    }

    /// <summary>Whether a page shows at <paramref name="position"/>: the pointer there is the page's.</summary>
    private bool IsOverPage(Point position)
    {
        foreach (var web in _webViews)
        {
            if (web.Covers(position)) return true;
        }
        return false;
    }

    private bool IsPointerOverPage()
    {
        if (_webViews.Count == 0) return false;
        var inWindow = Msg.SendPoint(_window, Sel.Get("mouseLocationOutsideOfEventStream"));
        var inView = Msg.SendPoint(_view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        return IsOverPage(new Point((float)inView.X, (float)inView.Y));
    }

    /// <summary>The view closes: its pages go out of it, and live on for whoever has them.</summary>
    private void TakeOutWebViews()
    {
        while (_webViews.Count > 0) _webViews[^1].TakeOut();
    }
}
