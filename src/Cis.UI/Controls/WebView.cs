using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Shows a web page (<see cref="WebPage"/>) in the space it is given: the system's own browser engine, in the window.
/// </summary>
/// <remarks>
/// <para>
/// The engine draws in a view of the system's over what the window draws, so nothing the window draws could show above
/// it. Where something is to (a dialog and what it dims, a notice), or the page is faded, the element
/// draws a picture of the page in its place, taken just before, and the page is hidden until nothing covers it any
/// more: it shows the same, but still. Menus, tooltips and popovers have windows of their own on the desktop and go over
/// the live page. Overlaps of up to <see cref="CoverAllowance"/> (the focus ring of what is beside it) don't count, nor do
/// scroll bars that show over content as it scrolls, which the page then hides: leave them room beside it.
/// </para>
/// <para>
/// Scrolled in a <see cref="ScrollView"/>, the page is clipped with it, to a rectangle: rounded corners around it aren't
/// followed. It has no size of its own: give it one, or a place that fills it.
/// </para>
/// <para>
/// Focus moves in and out with Tab as with any element. Disabled, a picture of the page stands in, which takes no input. In the page, keys are the page's; the shortcuts of the app's
/// menus still work. To assistive technology it is a group named by its label (else the page's title) with the engine's
/// own tree in it. A page shows in one view at a time: the last given it.
/// </para>
/// </remarks>
public sealed class WebView : Element
{
    /// <summary>How far, in points, what the window draws may reach over the page before a picture stands in for it.</summary>
    public const float CoverAllowance = 4;

    // How long to wait for the engine's picture before the page is hidden without one.
    private static readonly TimeSpan s_stillWait = TimeSpan.FromMilliseconds(500);
    // How long the picture stays under the page after it shows again, while the engine brings its own up.
    private static readonly TimeSpan s_stillLinger = TimeSpan.FromMilliseconds(150);

    private readonly Action _attached;
    private WebPage? _page;
    private EmptyState? _fallback;
    // The surface that drew it last, where the page is.
    private FrameComposer? _surface;
    // Whether the platform's view shows, and the picture standing in for it: asked for, or here and how many frames drew it.
    private bool _showing;
    private bool _capturing;
    private bool _stillOverdue;
    private Bitmap? _still;
    private bool _stillDrawn;
    private int _stillAsk;
    // Whether focus came from the page itself, which has the keyboard already.
    private bool _focusFromPage;

    public WebView()
    {
        _attached = OnPageAttached;
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>The page it shows; null for none. A page shown by another view leaves it.</summary>
    public WebPage? Page
    {
        get => _page;
        set
        {
            if (ReferenceEquals(_page, value)) return;
            Release();
            _page = value;
            if (value is not null)
            {
                value.Element?.Page = null;
                value.Element = this;
                value.Attached += _attached;
            }
            OnPageAttached();
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>Whether the page itself shows now, rather than a picture of it or nothing.</summary>
    internal bool IsLive => _showing;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    protected internal override string? DefaultAccessibilityLabel => _page?.Title.Peek() is { Length: > 0 } title ? title : "Web page";

    /// <summary>The platform's view, whose own tree is read in the element's node.</summary>
    internal IWebView? AccessibleView => _showing ? _page?.View : null;

    protected override void OnAttached()
    {
        base.OnAttached();
        OnPageAttached();
    }

    protected override void OnDetached()
    {
        Withdraw();
        base.OnDetached();
    }

    protected override void OnDisposed()
    {
        Page = null;
        base.OnDisposed();
    }

    protected override Size MeasureOverride(Size available)
    {
        _fallback?.Measure(available);
        return _fallback?.DesiredSize ?? Size.Zero;
    }

    protected override void ArrangeOverride(Rect content) => _fallback?.Arrange(content);

    protected override void OnRender(DrawingContext context)
    {
        if (_still is not { } still) return;
        context.DrawBitmap(still, ContentBounds);
    }

    private protected override void OnEnabledChanged()
    {
        base.OnEnabledChanged();
        InvalidateVisual();
    }

    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        if (_focusFromPage) return;
        _page?.View?.Focus(Window?.TabDirection switch
        {
            > 0 => WebFocus.First,
            < 0 => WebFocus.Last,
            _ => WebFocus.Current,
        });
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        _page?.View?.Unfocus();
    }

    /// <summary>The user pressed in the page: focus is the element's, the keyboard being there already.</summary>
    internal void OnPageFocused()
    {
        if (Window is not { } window) return;
        // A press in the page is one outside whatever shows over the window beside it.
        _ = window.DismissPopupsOutside(BoundsInWindow.Center);
        if (IsFocused) return;
        _focusFromPage = true;
        try
        {
            // Refused (disabled, outside a dialog shown): the page doesn't keep the keyboard either.
            if (!window.CanFocus(this)) _page?.View?.Unfocus();
            else _ = window.Focus(this);
        }
        finally
        {
            _focusFromPage = false;
        }
    }

    /// <summary>Tab left the page: on to the next stop in the window, or round to the page's other end where there is no other.</summary>
    internal void OnPageFocusLeaving(bool forward)
    {
        if (Window is not { } window) return;
        _ = window.MoveFocus(forward);
        if (IsFocused) _page?.View?.Focus(forward ? WebFocus.First : WebFocus.Last);
    }

    /// <summary>The page's title, which names it to assistive technology, changed.</summary>
    internal void OnPageTitleChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);

    internal void OnPageDisposed() => Page = null;

    /// <summary>
    /// <paramref name="surface"/> composed a frame with the element at <paramref name="area"/> of <paramref name="view"/>, showing what
    /// is in <paramref name="clip"/>, <paramref name="covered"/> or not by what it drew over it: the page follows.
    /// </summary>
    internal void Settle(FrameComposer surface, IPlatformView view, Rect area, Rect clip, bool covered)
    {
        _surface = surface;
        if (_page?.View is not { } page) return;
        var content = ContentBounds.Offset(area.X, area.Y);
        var seen = content.Intersect(clip);
        if (seen.IsEmpty)
        {
            Unseen(surface);
            return;
        }
        // Disabled, it takes no input: its picture doesn't.
        if (!covered && IsEffectivelyEnabled)
        {
            page.Show(view, content, seen);
            if (_showing) return;
            _showing = true;
            _stillOverdue = false;
            // It has focus already (given before the page showed, or while its picture stood in): the page takes it up.
            if (IsFocused) page.Focus(WebFocus.Current);
            // The picture stays under the page until it surely shows, then goes.
            if (_still is not null) DropStillLater();
            return;
        }
        if (!_showing)
        {
            // Covered from the start (it scrolled in under something): its picture, as it last showed.
            if (_still is null && !_stillOverdue) TakeStill(page);
            return;
        }
        if ((_still is not null && _stillDrawn) || _stillOverdue)
        {
            page.Hide();
            _showing = false;
            return;
        }
        // Until the picture is here the page moves with its place, still over what covers it.
        page.Show(view, content, seen);
        if (_still is null)
        {
            TakeStill(page);
        }
        else
        {
            // This frame drew it: the next one, which shows after it, hides the page.
            _stillDrawn = true;
            Window?.RequestFrame();
        }
    }

    /// <summary>The next frame of <paramref name="surface"/>, which drew the element, didn't (it is hidden, or scrolled away).</summary>
    internal void Unseen(FrameComposer surface)
    {
        if (!_showing || _surface != surface) return;
        _page?.View?.Hide();
        _showing = false;
    }

    /// <summary>
    /// Has the element draw a new picture of the page, under the page itself, so that the window's own frames show it:
    /// for a capture of the window, which the engine's view isn't in.
    /// </summary>
    internal async Task HoldStillAsync()
    {
        if (!_showing || _page?.View is not { } page) return;
        Bitmap still;
        try
        {
            still = await page.CaptureAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return;
        }
        if (IsDisposed || !_showing) return;
        SetStill(still);
        DropStillLater();
    }

    private void TakeStill(IWebView page)
    {
        if (_capturing) return;
        _capturing = true;
        var ask = ++_stillAsk;
        _ = TakeStillAsync(page, ask);
        Window!.Dispatcher.PostDelayed(s_stillWait, () =>
        {
            if (ask != _stillAsk || !_capturing) return;
            _capturing = false;
            _stillOverdue = true;
            Window?.RequestFrame();
        });
    }

    private async Task TakeStillAsync(IWebView page, int ask)
    {
        Bitmap? still = null;
        try
        {
            still = await page.CaptureAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Hidden without one.
        }
        if (ask != _stillAsk || !_capturing) return;
        _capturing = false;
        if (still is null) _stillOverdue = true;
        else SetStill(still);
        Window?.RequestFrame();
    }

    private void SetStill(Bitmap? still)
    {
        _still = still;
        _stillDrawn = false;
        InvalidateVisual();
    }

    private void DropStillLater()
    {
        if (Window is not { } window) return;
        var ask = ++_stillAsk;
        window.Dispatcher.PostDelayed(s_stillLinger, () =>
        {
            if (ask == _stillAsk && _showing) SetStill(null);
        });
    }

    // The page has its platform's view now, or can have none; or the element joined a window.
    private void OnPageAttached()
    {
        var offers = _page is { View: null } page && page.Problem.Peek() is not null;
        if (offers && _fallback is null)
        {
            _fallback = new EmptyState { Icon = Icons.Info, Title = "This page can't show here", Message = _page!.Problem.Peek()! };
            var open = new Button("Open in Browser");
            open.Click += () => _page?.OpenOutside();
            _fallback.Actions.Add(open);
            AddChild(_fallback);
        }
        else if (!offers && _fallback is { } fallback)
        {
            _fallback = null;
            RemoveChild(fallback);
            fallback.Dispose();
        }
        // The button is the stop then, not the page that isn't there.
        Focusable = !offers;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Withdraw()
    {
        _page?.View?.Hide();
        _showing = false;
        _capturing = false;
        _stillOverdue = false;
        _stillAsk++;
        _still = null;
    }

    private void Release()
    {
        if (_page is not { } page) return;
        Withdraw();
        page.Attached -= _attached;
        page.Element = null;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Address", _page?.Url.Peek()?.ToString() ?? "none");
        details.Add("Showing", _showing ? "the page" : _still is not null ? "a picture of the page" : _page?.Problem.Peek() ?? "nothing");
    }
}
