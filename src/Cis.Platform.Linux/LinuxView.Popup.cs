using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// A popup window (<see cref="WindowKind.Popup"/>): an <c>xdg_popup</c> the compositor places beside a rectangle of its
/// parent, the owner's window or another popup window of the same owner (a menu, for its submenu).
/// </summary>
/// <remarks>
/// <para>
/// A Wayland client knows neither where its windows are nor where the screens are, so the compositor places popups
/// itself (<see cref="IPlatform.PlacesPopupWindows"/>): the view is asked for one (<see cref="TryPlacePopup"/>) with an
/// <c>xdg_positioner</c> made from the request (<see cref="PopupRules"/>), and the compositor's configure says where it
/// put it and at what size, flipped, slid or made smaller as the request allowed. The view takes that size and the
/// outset the request asked for (its shadow, outside the window geometry, which is only the placed part, so only that
/// is kept on the screen and takes input), tells the handler where it is (<see cref="IViewHandler.OnPopupPlaced"/>), and
/// answers the configure with a frame of that size at once, as a toplevel answers its own. Asked again, it is moved
/// through <c>xdg_popup.reposition</c> (xdg-shell 3 and later; before that it is made anew), and only the configure that
/// answers the latest request is followed: one that comes before it is left unacknowledged.
/// </para>
/// <para>
/// It never takes a grab (<c>xdg_popup.grab</c>): the keyboard stays with the owner, whose handler closes its popups
/// as a press lands elsewhere, the window loses the keyboard or Escape is pressed. Without a grab the compositor
/// dismisses a popup only as its parent goes (<c>popup_done</c>), which hides the view and tells the handler (null).
/// A popup is shown beside a parent that is shown and placed: one asked for beside a popup that isn't yet waits for
/// it, and the popups beside a view are dismissed before it hides or closes (a parent's popups go before it, as the
/// protocol has it), the popup windows an owner has closing with it.
/// </para>
/// <para>
/// The gap is in the positioner's anchor rectangle, not its offset, so it stays a gap on the anchor's other side after
/// a flip (<see cref="PopupRules"/>).
/// </para>
/// </remarks>
internal sealed partial class LinuxView : XdgPopup.IEvents
{
    // For a popup window: the view that owns it; its xdg_popup while it has one, and the view that is beside.
    private LinuxView? _popupOwner;
    private nint _popup;
    private LinuxView? _popupParent;
    // The latest placement asked for (kept while hidden), and the one the compositor was asked for last with the token
    // of its reposition (0 for the get_popup itself); the token of the repositioned event that came last.
    private PopupPosition? _popupRequest;
    private PopupPosition? _popupSent;
    private uint _popupToken;
    private uint _popupAnsweredToken;
    private uint _popupTokens;
    // What the latest xdg_popup.configure said, followed when its xdg_surface.configure comes.
    private (int X, int Y, int Width, int Height) _popupConfigure;
    // Where the compositor put it, in its parent's coordinates (null while it isn't placed), and its window
    // geometry's place in its surface (the outset asked for), in whole units.
    private Rect? _popupBounds;
    private Thickness _popupOutset;
    // Whether it waits for the parent it is asked beside to be placed.
    private bool _popupWaits;

    /// <summary>Takes a popup window's owner, which it can't be without.</summary>
    /// <exception cref="ArgumentException">A popup window without an owner, or with one that isn't an open view of the platform.</exception>
    private void TakeOwner(ViewOptions options)
    {
        if (options.Kind != WindowKind.Popup) return;
        if (options.Owner is not LinuxView owner || owner._platform != _platform || owner._closed)
            throw new ArgumentException("A popup window has an owner: an open view of the same platform.", nameof(options));
        _popupOwner = owner;
    }

    /// <summary>Whether a popup window may be placed beside the view now: it is shown, and placed itself if it is a popup.</summary>
    private bool HoldsPopups => _mapped && _configured && !_hidden && !_closed && (Kind != WindowKind.Popup || _popupBounds is not null);

    /// <summary>
    /// The view's window geometry: where its part placed or sized by the compositor is in its surface, which popups
    /// beside it are placed relative to; the whole surface for a window, the part inside the outset for a popup.
    /// </summary>
    private Rect PopupParentGeometry => Kind == WindowKind.Popup && _popupBounds is { } placed
        ? new Rect(_popupOutset.Left, _popupOutset.Top, placed.Width, placed.Height)
        : new Rect(Point.Zero, _size);

    /// <inheritdoc/>
    /// <remarks>The compositor places it (see the remarks on this class); for a window that isn't a popup, false.</remarks>
    public bool TryPlacePopup(PopupPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        ObjectDisposedException.ThrowIf(_closed, this);
        position.Validate();
        if (Kind != WindowKind.Popup) return false;
        if (position.Parent is not LinuxView parent || parent._platform != _platform || parent._closed || parent == this
            || !(parent == _popupOwner || (parent.Kind == WindowKind.Popup && parent._popupOwner == _popupOwner)))
        {
            throw new ArgumentException("A popup window goes beside its owner, or another open popup window of the same owner.", nameof(position));
        }
        _popupRequest = position;
        if (_hidden) return true;
        if (_popup != 0 && _popupParent == parent && _wayland.WmBaseVersion >= XdgPopup.RepositionSince)
        {
            // Moved where it is: the configure answering this token places it.
            var positioner = CreatePositioner(position, parent);
            _popupToken = ++_popupTokens;
            _popupSent = position;
            XdgPopup.Reposition(_popup, positioner, _popupToken);
            XdgPositioner.Destroy(positioner);
            return true;
        }
        // Beside another view, or a compositor that can't move a popup: made anew there.
        if (_popup != 0) Unmap();
        MapPopup();
        return true;
    }

    /// <summary>
    /// Gives the surface its popup role beside the view the latest request names, once that is placed: until then it
    /// waits (<see cref="PlaceWaitingPopups"/>). Nothing without a request.
    /// </summary>
    private void MapPopup()
    {
        if (_popupRequest is not { } request || _closed || _hidden || _popup != 0) return;
        var parent = (LinuxView)request.Parent;
        if (!parent.HoldsPopups)
        {
            _popupWaits = !parent._closed;
            return;
        }
        _popupWaits = false;
        // Drawn at the parent's scale until the compositor says the popup's own, as it enters its outputs.
        if (_scale120 == 0) _scale120 = parent._scale120;
        if (_bufferScale == 1) _bufferScale = parent._bufferScale;
        _xdgSurface = XdgWmBase.GetXdgSurface(_wayland.WmBase, _surface);
        XdgSurface.Listen(_xdgSurface, this);
        var positioner = CreatePositioner(request, parent);
        _popup = XdgSurface.GetPopup(_xdgSurface, parent._xdgSurface, positioner);
        XdgPositioner.Destroy(positioner);
        XdgPopup.Listen(_popup, this);
        _popupParent = parent;
        _popupSent = request;
        _popupToken = _popupAnsweredToken = 0;
        _configured = false;
        WlSurface.Commit(_surface);
        _mapped = true;
    }

    private nint CreatePositioner(PopupPosition request, LinuxView parent)
    {
        var rules = PopupRules.From(request, parent.PopupParentGeometry);
        var positioner = XdgWmBase.CreatePositioner(_wayland.WmBase);
        XdgPositioner.SetSize(positioner, rules.Width, rules.Height);
        XdgPositioner.SetAnchorRect(positioner, rules.AnchorX, rules.AnchorY, rules.AnchorWidth, rules.AnchorHeight);
        XdgPositioner.SetAnchor(positioner, rules.Anchor);
        XdgPositioner.SetGravity(positioner, rules.Gravity);
        XdgPositioner.SetConstraintAdjustment(positioner, rules.Adjustment);
        XdgPositioner.SetOffset(positioner, rules.OffsetX, rules.OffsetY);
        // Placed again by the compositor where its parent moves or changes size.
        if (_wayland.WmBaseVersion >= XdgPositioner.SetReactiveSince) XdgPositioner.SetReactive(positioner);
        return positioner;
    }

    /// <summary>The view was placed or shown: the popups waiting to go beside it go now.</summary>
    private void PlaceWaitingPopups()
    {
        foreach (var view in _platform.Views.ToArray())
        {
            if (view._popupWaits && !view._closed && view._popupRequest?.Parent == this) view.MapPopup();
        }
    }

    void XdgPopup.IEvents.Configure(nint proxy, int x, int y, int width, int height) => _popupConfigure = (x, y, width, height);

    void XdgPopup.IEvents.Repositioned(nint proxy, uint token) => _popupAnsweredToken = token;

    void XdgPopup.IEvents.PopupDone(nint proxy)
    {
        if (_closed || proxy != _popup) return;
        DismissPopup();
    }

    /// <summary>
    /// The popup's xdg_surface configure: where the compositor put it, followed when it answers the latest request (a
    /// configure before that one's is left). The view takes the placed size and the outset, its window geometry and
    /// input region the placed part; the handler hears its size, then where it is; a frame answers it at once.
    /// </summary>
    private void OnPopupConfigured(nint proxy, uint serial)
    {
        if (_closed || _popupAnsweredToken != _popupToken || _popupSent is not { } request || _popupParent is not { } parent) return;
        XdgSurface.AckConfigure(proxy, serial);
        var (x, y, width, height) = _popupConfigure;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var outset = PopupRules.Whole(request.Outset);
        _popupOutset = outset;
        var origin = parent.PopupParentGeometry.TopLeft;
        var bounds = new Rect(origin.X + x, origin.Y + y, width, height);
        XdgSurface.SetWindowGeometry(proxy, (int)outset.Left, (int)outset.Top, width, height);
        SetInputRegion((int)outset.Left, (int)outset.Top, width, height);
        _size = new Size(width + outset.Horizontal, height + outset.Vertical);
        _configured = true;
        UpdateMetrics();
        if (_closed) return;
        _popupBounds = bounds;
        if (!_platform.Failed) _handler.OnPopupPlaced(bounds);
        if (_closed) return;
        ReportVisibility();
        if (_closed) return;
        _frameRequested = true;
        // The configure is answered with a frame of its size, now: the first one maps the popup.
        if (Visible) ProduceFrame(synchronous: true);
        if (_closed) return;
        PlaceWaitingPopups();
    }

    /// <summary>
    /// The compositor dismissed the popup (its parent went): the popups beside it go first, its role goes, and it is
    /// hidden until shown and placed again; the handler hears it.
    /// </summary>
    private void DismissPopup()
    {
        Unmap();
        _hidden = true;
        ReportVisibility();
        if (!_closed && !_platform.Failed) _handler.OnPopupPlaced(null);
    }

    /// <summary>
    /// The view is about to lose its role (hidden, dismissed, closed): the popups placed beside it are dismissed first,
    /// as the compositor would, and as it has a parent's popups destroyed before it.
    /// </summary>
    private void DismissPopupsOn()
    {
        foreach (var view in _platform.Views.ToArray())
        {
            if (view._popupParent == this && view._popup != 0 && !view._closed) view.DismissPopup();
        }
    }

    /// <summary>Takes the surface's popup role away (<see cref="Unmap"/>, which dismisses the popups beside it first).</summary>
    private void UnmapPopup()
    {
        XdgPopup.Destroy(_popup);
        _popup = 0;
        _popupParent = null;
        _popupBounds = null;
        _popupSent = null;
        _popupToken = _popupAnsweredToken = 0;
    }

    /// <summary>The view closes: the popup windows it owns close first, as the system closes child windows with theirs.</summary>
    private void CloseOwnedPopups()
    {
        foreach (var view in _platform.Views.ToArray())
        {
            if (view._popupOwner == this && !view._closed) view.Dispose();
        }
    }
}

/// <summary>
/// An <c>xdg_positioner</c>'s rules for a <see cref="PopupPosition"/>, in whole units relative to the parent's window
/// geometry: the size, the anchor rectangle (inside the geometry, at least a unit each way), the anchor point and
/// gravity for the side and alignment, the adjustments, and the offset along the anchor's side.
/// </summary>
/// <remarks>
/// The gap is in the anchor rectangle, grown by it on both ends of the axis the popup goes out along, not in the
/// offset: a compositor flipping a popup to the anchor's other side inverts the anchor point and gravity but keeps the
/// offset (wlroots, Mutter and KWin all do), so a gap given as an offset would push a flipped popup into its anchor.
/// Grown, the rectangle keeps the gap on whichever side the popup ends up. The rectangle has to stay inside the
/// parent's geometry, so the part of the gap past it is left out: a popup whose anchor is that close to its parent's
/// edge touches the anchor there, and never covers it.
/// </remarks>
internal readonly record struct PopupRules(
    int Width, int Height, int AnchorX, int AnchorY, int AnchorWidth, int AnchorHeight,
    XdgPositioner.Anchor Anchor, XdgPositioner.Gravity Gravity, XdgPositioner.ConstraintAdjustment Adjustment, int OffsetX, int OffsetY)
{
    /// <summary>
    /// The rules for <paramref name="position"/>, whose anchor is in the parent's coordinates, the parent's window
    /// geometry being <paramref name="geometry"/> there.
    /// </summary>
    public static PopupRules From(PopupPosition position, Rect geometry)
    {
        // The anchor in the geometry's coordinates, grown by the gap along the axis the popup goes out along, rounded
        // out to whole units and kept inside the geometry (the protocol's rule), at least a unit each way.
        var geometryWidth = Math.Max(1, (int)MathF.Round(geometry.Width));
        var geometryHeight = Math.Max(1, (int)MathF.Round(geometry.Height));
        var anchor = position.Anchor.Offset(-geometry.X, -geometry.Y);
        anchor = position.Side is PopupSide.Below or PopupSide.Above
            ? new Rect(anchor.X, anchor.Y - position.Gap, anchor.Width, anchor.Height + (2 * position.Gap))
            : new Rect(anchor.X - position.Gap, anchor.Y, anchor.Width + (2 * position.Gap), anchor.Height);
        var left = Math.Clamp((int)MathF.Floor(anchor.X + Slack), 0, geometryWidth - 1);
        var top = Math.Clamp((int)MathF.Floor(anchor.Y + Slack), 0, geometryHeight - 1);
        var right = Math.Clamp((int)MathF.Ceiling(anchor.Right - Slack), left + 1, geometryWidth);
        var bottom = Math.Clamp((int)MathF.Ceiling(anchor.Bottom - Slack), top + 1, geometryHeight);
        var offset = (int)MathF.Round(position.Offset);
        var (anchorPoint, gravity, offsetX, offsetY) = (position.Side, position.Align) switch
        {
            (PopupSide.Below, PopupAlign.Start) => (XdgPositioner.Anchor.BottomLeft, XdgPositioner.Gravity.BottomRight, offset, 0),
            (PopupSide.Below, PopupAlign.Center) => (XdgPositioner.Anchor.Bottom, XdgPositioner.Gravity.Bottom, offset, 0),
            (PopupSide.Below, _) => (XdgPositioner.Anchor.BottomRight, XdgPositioner.Gravity.BottomLeft, offset, 0),
            (PopupSide.Above, PopupAlign.Start) => (XdgPositioner.Anchor.TopLeft, XdgPositioner.Gravity.TopRight, offset, 0),
            (PopupSide.Above, PopupAlign.Center) => (XdgPositioner.Anchor.Top, XdgPositioner.Gravity.Top, offset, 0),
            (PopupSide.Above, _) => (XdgPositioner.Anchor.TopRight, XdgPositioner.Gravity.TopLeft, offset, 0),
            (PopupSide.Right, PopupAlign.Start) => (XdgPositioner.Anchor.TopRight, XdgPositioner.Gravity.BottomRight, 0, offset),
            (PopupSide.Right, PopupAlign.Center) => (XdgPositioner.Anchor.Right, XdgPositioner.Gravity.Right, 0, offset),
            (PopupSide.Right, _) => (XdgPositioner.Anchor.BottomRight, XdgPositioner.Gravity.TopRight, 0, offset),
            (PopupSide.Left, PopupAlign.Start) => (XdgPositioner.Anchor.TopLeft, XdgPositioner.Gravity.BottomLeft, 0, offset),
            (PopupSide.Left, PopupAlign.Center) => (XdgPositioner.Anchor.Left, XdgPositioner.Gravity.Left, 0, offset),
            (PopupSide.Left, _) => (XdgPositioner.Anchor.BottomLeft, XdgPositioner.Gravity.TopLeft, 0, offset),
            _ => throw new ArgumentOutOfRangeException(nameof(position), position.Side, "A popup goes below, above, at the right or at the left of its anchor."),
        };
        return new PopupRules(
            Math.Max(1, (int)MathF.Ceiling(position.Size.Width - Slack)), Math.Max(1, (int)MathF.Ceiling(position.Size.Height - Slack)),
            left, top, right - left, bottom - top, anchorPoint, gravity, Adjustments(position.Adjustments), offsetX, offsetY);
    }

    /// <summary>The outset in whole units, each side rounded up.</summary>
    public static Thickness Whole(Thickness outset) => new(
        MathF.Ceiling(outset.Left - Slack), MathF.Ceiling(outset.Top - Slack), MathF.Ceiling(outset.Right - Slack), MathF.Ceiling(outset.Bottom - Slack));

    private static XdgPositioner.ConstraintAdjustment Adjustments(PopupAdjustments adjustments)
    {
        var result = XdgPositioner.ConstraintAdjustment.None;
        if ((adjustments & PopupAdjustments.FlipX) != 0) result |= XdgPositioner.ConstraintAdjustment.FlipX;
        if ((adjustments & PopupAdjustments.FlipY) != 0) result |= XdgPositioner.ConstraintAdjustment.FlipY;
        if ((adjustments & PopupAdjustments.SlideX) != 0) result |= XdgPositioner.ConstraintAdjustment.SlideX;
        if ((adjustments & PopupAdjustments.SlideY) != 0) result |= XdgPositioner.ConstraintAdjustment.SlideY;
        if ((adjustments & PopupAdjustments.ResizeX) != 0) result |= XdgPositioner.ConstraintAdjustment.ResizeX;
        if ((adjustments & PopupAdjustments.ResizeY) != 0) result |= XdgPositioner.ConstraintAdjustment.ResizeY;
        return result;
    }

    // What a length may be off by, from adding up fractions of units, and still be the whole unit it is near.
    private const float Slack = 0.001f;
}
