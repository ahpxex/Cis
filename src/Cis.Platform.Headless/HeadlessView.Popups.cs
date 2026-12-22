namespace Cis.Platform.Headless;

// Popup windows the platform places itself (HeadlessOptions.PlacesPopupWindows), as Wayland's compositors do.
public sealed partial class HeadlessView
{
    // Whether a placement is posted, and whether one waits for its parent to be placed first.
    private bool _placementPosted;
    private bool _waitsForParent;

    /// <summary>Whether the platform places this view itself: a popup window, where it places them (<see cref="IPlatform.PlacesPopupWindows"/>).</summary>
    private bool IsPlacedBySystem => Kind == WindowKind.Popup && _platform.PlacesPopupWindows;

    /// <summary>
    /// The latest placement the app asked for (<see cref="TryPlacePopup"/>), kept while the view is hidden; null before
    /// the first.
    /// </summary>
    public PopupPosition? PopupRequest { get; private set; }

    /// <summary>How many placements the app asked for (<see cref="TryPlacePopup"/>).</summary>
    public int PopupRequests { get; private set; }

    /// <summary>
    /// Where the platform placed the view, a popup window it places itself: the part asked for, in the coordinates of
    /// <see cref="PopupParent"/>; null while it isn't placed (not yet, hidden, or taken off the screen).
    /// </summary>
    public Rect? PopupBounds { get; private set; }

    /// <summary>The view the popup window was placed beside, as its request said; null while it isn't placed.</summary>
    public HeadlessView? PopupParent { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Placed from posted work (<see cref="HeadlessPlatform.RunPending"/>), once its parent is placed and on the screen:
    /// inside the work area of the screen the anchor's center is on (the parent's screen, else the main screen), as
    /// <see cref="PopupPosition.PlaceIn"/> says. The view then takes that size and the outset, its desktop bounds go
    /// there, and it shows (unless hidden).
    /// </remarks>
    public bool TryPlacePopup(PopupPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        ThrowIfClosed();
        position.Validate();
        if (!IsPlacedBySystem) return false;
        if (position.Parent is not HeadlessView parent || parent._platform != _platform || parent.IsClosed || parent == this
            || !(parent == Owner || (parent.Kind == WindowKind.Popup && parent.Owner == Owner)))
        {
            throw new ArgumentException("A popup window goes beside its owner, or another open popup window of the same owner.", nameof(position));
        }
        PopupRequest = position;
        PopupRequests++;
        if (!IsHidden) PostPlacement();
        return true;
    }

    private void PostPlacement()
    {
        if (_placementPosted) return;
        _placementPosted = true;
        _platform.Dispatcher.Post(Place);
    }

    /// <summary>Places the view as last asked, if it is still shown and its parent is placed; else waits for the parent.</summary>
    private void Place()
    {
        _placementPosted = false;
        if (IsClosed || IsHidden || PopupRequest is not { } request) return;
        var parent = (HeadlessView)request.Parent;
        if (parent.IsClosed) return;
        if (parent.DesktopBounds is not { } parentBounds || (parent.IsPlacedBySystem && parent.PopupBounds is null))
        {
            _waitsForParent = true;
            return;
        }
        _waitsForParent = false;
        using var app = _platform.EnterAppCode();
        // The work area of the screen the anchor is on, seen from the parent.
        var origin = parentBounds.Position;
        var center = request.Anchor.Center + origin;
        Screen? on = null;
        foreach (var screen in _platform.ScreenList)
        {
            if (screen.Bounds.Contains(center))
            {
                on = screen;
                break;
            }
        }
        on ??= parent.Screen ?? _platform.ScreenList[0];
        var bounds = request.PlaceIn(on.WorkArea.Offset(-origin.X, -origin.Y));
        var outset = request.Outset;
        var was = IsVisible;
        PopupParent = parent;
        PopupBounds = bounds;
        _bounds = new Rect(origin.X + bounds.X - outset.Left, origin.Y + bounds.Y - outset.Top, bounds.Width + outset.Horizontal, bounds.Height + outset.Vertical);
        var size = _bounds.Value.Size;
        if (size != _metrics.Size) ApplyMetrics(_metrics with { Size = size });
        if (IsClosed) return;
        IsFrameRequested = true;
        _handler.OnPopupPlaced(bounds);
        if (IsClosed) return;
        TellVisibility(was);
        // Its own popups waiting for it go beside it now.
        foreach (var view in _platform.Views)
        {
            if (view._waitsForParent && view.PopupRequest?.Parent == this) view.PostPlacement();
        }
    }

    /// <summary>
    /// Takes the popup window off the screen on the platform's own, as a compositor dismisses a popup (its parent went):
    /// the handler hears it (<see cref="IViewHandler.OnPopupPlaced"/> with null), and the view is hidden. Its own popups
    /// go first.
    /// </summary>
    /// <exception cref="InvalidOperationException">It isn't a popup window the platform places, placed now.</exception>
    public void Dismiss()
    {
        using var app = _platform.EnterAppCode();
        ThrowIfClosed();
        if (!IsPlacedBySystem || PopupBounds is null) throw new InvalidOperationException("Only a placed popup window that the platform places is dismissed.");
        DismissSelf();
    }

    private void DismissSelf()
    {
        DismissPopupsOn();
        var was = IsVisible;
        Unplace();
        IsHidden = true;
        TellVisibility(was);
        if (!IsClosed) _handler.OnPopupPlaced(null);
    }

    /// <summary>The view is about to be hidden or to close: the popups placed beside it are taken off the screen first, as a compositor dismisses them.</summary>
    private void DismissPopupsOn()
    {
        foreach (var view in _platform.Views.ToArray())
        {
            if (!view.IsClosed && view.PopupParent == this && view.PopupBounds is not null) view.DismissSelf();
        }
    }

    /// <summary>The view, a popup window the platform places, leaves its place: hidden, it is placed anew as it shows.</summary>
    private void Unplace()
    {
        PopupBounds = null;
        PopupParent = null;
        _waitsForParent = false;
    }
}
