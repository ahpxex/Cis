using System.Diagnostics.CodeAnalysis;
using Cis.Threading;

namespace Cis.UI;

/// <summary>Tooltips (<see cref="Element.ToolTip"/>): shown for the element the mouse rests on, one at a time.</summary>
/// <remarks>
/// The window follows the mouse (the pointer that shapes the cursor) as hover moves: the nearest element under it with
/// a tooltip is the one whose tooltip waits to show, on one timer, and then shows in one bubble, both made the first
/// time and kept. Moving within that element changes nothing, so resting and moving allocate nothing.
/// </remarks>
[SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "A window ends when its view closes, not when disposed: it lets go of the tooltip's bubble and timer then (IViewHandler.OnClosed), as it disposes its content.")]
public partial class Window
{
    private DispatcherTimer? _toolTipTimer;
    private ToolTipView? _toolTipView;
    private Popup? _toolTipPopup;
    // The element whose tooltip shows, or waits to.
    private Element? _toolTipOwner;
    // The element whose tooltip a press, a scroll or a key put away: it doesn't show again until the mouse leaves it.
    private Element? _toolTipDismissed;
    // When a shown tooltip last went because the mouse moved off its element (a timestamp of the dispatcher's clock):
    // another shows at once soon after, as the mouse runs along a toolbar.
    private long? _toolTipLeftAt;
    // Whether a button of the mouse is down.
    private bool _cursorPressed;

    /// <summary>The popup showing a tooltip, while one shows.</summary>
    internal Popup? ToolTipPopup => _toolTipPopup;

    /// <summary>The element whose tooltip shows or waits to, if any.</summary>
    internal Element? ToolTipOwner => _toolTipOwner;

    /// <summary>Whether a tooltip waits to show.</summary>
    internal bool IsToolTipPending => _toolTipTimer is { IsScheduled: true };

    /// <summary>
    /// The element whose tooltip may show now: the nearest with one under the mouse, while the window has the keyboard,
    /// no button is down and nothing holds the pointer, inside the modal shown if there is one; none while picking an
    /// element for developer tools.
    /// </summary>
    private Element? ToolTipCandidate()
    {
        if (!IsOpen || !_viewFocused || _cursorPressed || _overlay is { IsPicking: true }) return null;
        if (_cursorPointer is not { } id || !_pointers.ContainsKey(id) || _captures.ContainsKey(id) || _dismissingPointers.Contains(id)) return null;
        var modal = _modals.Count > 0 ? ActiveModal : null;
        for (var at = _hovered.GetValueOrDefault(id); at is not null; at = at.Parent)
        {
            if (at.ToolTip is not { Length: > 0 }) continue;
            return modal is null || IsLogicallyWithin(at, modal) ? at : null;
        }
        return null;
    }

    /// <summary>The nearest element with a tooltip under the mouse, as hover last found it, whether or not it may show.</summary>
    private Element? ToolTipElementUnderCursor()
    {
        if (_cursorPointer is not { } id) return null;
        for (var at = _hovered.GetValueOrDefault(id); at is not null; at = at.Parent)
        {
            if (at.ToolTip is { Length: > 0 }) return at;
        }
        return null;
    }

    /// <summary>Whether the mouse is over <paramref name="element"/> or something in it, as hover last found it.</summary>
    private bool IsUnderCursor(Element element)
    {
        if (_cursorPointer is not { } id) return false;
        for (var at = _hovered.GetValueOrDefault(id); at is not null; at = at.Parent)
        {
            if (at == element) return true;
        }
        return false;
    }

    /// <summary>The mouse moved, or what is under it: the tooltip of what it is on now waits to show, or shows at once just after another.</summary>
    private void UpdateToolTip()
    {
        var candidate = ToolTipCandidate();
        if (_toolTipDismissed is { } dismissed)
        {
            // Kept away until the mouse is off it, not merely while nothing may show (a button is down).
            if (!IsUnderCursor(dismissed)) _toolTipDismissed = null;
            else if (candidate == dismissed) candidate = null;
        }
        if (candidate == _toolTipOwner) return;
        if (_toolTipPopup is not null)
        {
            HideToolTip();
            _toolTipLeftAt = Dispatcher.Time.GetTimestamp();
        }
        _toolTipOwner = candidate;
        if (candidate is null)
        {
            _toolTipTimer?.Stop();
            return;
        }
        if (_toolTipLeftAt is { } left && Dispatcher.Time.GetElapsedTime(left) < ToolTipView.ReshowPeriod)
        {
            _toolTipTimer?.Stop();
            ShowToolTip();
            return;
        }
        _toolTipTimer ??= Dispatcher.CreateTimer(ShowToolTip);
        _toolTipTimer.Start(InputSettingsNow.ToolTipDelay);
    }

    /// <summary>
    /// A press, a scroll, a key, or the window turning away puts the tooltip away, and keeps it away until the mouse has
    /// left its element.
    /// </summary>
    private void DismissToolTip()
    {
        // The element under the mouse with a tooltip, even with none waiting yet: a press with no move before it.
        if ((_toolTipOwner ?? ToolTipElementUnderCursor()) is not { } owner) return;
        _toolTipDismissed = owner;
        _toolTipOwner = null;
        _toolTipLeftAt = null;
        _toolTipTimer?.Stop();
        HideToolTip();
    }

    /// <summary>Shows the tooltip of the element the mouse rests on, below the mouse (above it where there is no room).</summary>
    private void ShowToolTip()
    {
        if (_toolTipPopup is not null || _toolTipOwner is not { } owner) return;
        // What it was for may have gone, or changed, since it was asked for: then none waits, and the next move looks again.
        if (ToolTipCandidate() != owner || owner.ToolTip is not { Length: > 0 } text || _cursorPointer is not { } id || !_pointers.TryGetValue(id, out var position))
        {
            _toolTipOwner = null;
            return;
        }
        // Made outside any block, so it is the window's alone.
        if (_toolTipView is null) Reactive.Reactive.Detached(this, static window => window._toolTipView = new ToolTipView());
        _toolTipView!.Text = text;
        var bounds = owner.BoundsInWindow;
        var pointer = new Rect(position.X - bounds.X, position.Y - bounds.Y, 0, ToolTipView.PointerHeight);
        _toolTipPopup = ShowPopupCore(_toolTipView, owner, PopupPlacement.Below, takesFocus: false, lightDismiss: false, matchAnchorWidth: false,
            holdsAnchorFocus: false, PopupAlignment.Start, pointer, gap: 0, offset: 0, passesThrough: true);
    }

    private void HideToolTip()
    {
        if (_toolTipPopup is { } popup) ClosePopup(popup, PopupCloseReason.Closed);
    }

    /// <summary><paramref name="element"/>'s tooltip changed: the one shown says the new text, or goes, or another shows.</summary>
    internal void OnToolTipChanged(Element element)
    {
        if (element == _toolTipOwner && _toolTipView is { } view && _toolTipPopup is not null && element.ToolTip is { Length: > 0 } text) view.Text = text;
        UpdateToolTip();
    }

    /// <summary>The window closed: the tooltip went with the other popups, and what showed it is let go.</summary>
    private void ReleaseToolTips()
    {
        _toolTipTimer?.Dispose();
        _toolTipTimer = null;
        _toolTipView?.Dispose();
        _toolTipView = null;
        _toolTipOwner = null;
        _toolTipDismissed = null;
        _toolTipLeftAt = null;
        _cursorPressed = false;
    }
}
