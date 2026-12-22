namespace Cis.Platform;

/// <summary>
/// Where to put a popup window the system places itself (<see cref="IPlatform.PlacesPopupWindows"/>,
/// <see cref="IPlatformView.TryPlacePopup"/>): beside a rectangle of its parent, on a side of it, lined up with it, and
/// what the system may do where the screen has no room there. The system answers where it put it
/// (<see cref="IViewHandler.OnPopupPlaced"/>), as Wayland's compositors place an <c>xdg_popup</c> by its
/// <c>xdg_positioner</c>.
/// </summary>
/// <remarks>
/// Lengths are logical units, in the parent view's coordinates (its content's top-left corner at 0, 0, y down). Where
/// the system places in whole units (Wayland), the anchor is rounded out to them, the size and the outset up.
/// </remarks>
public sealed record PopupPosition
{
    /// <summary>
    /// The view the popup goes beside, which the anchor is on: the popup window's owner (<see cref="ViewOptions.Owner"/>),
    /// or another popup window of the same owner that is placed and shown (a menu, for its submenu). It may change from
    /// one placement to the next (a popup window kept for another popup).
    /// </summary>
    public required IPlatformView Parent { get; init; }

    /// <summary>
    /// The rectangle of the parent the popup goes beside (a button, a menu item; an empty one for a point, such as
    /// where a context menu was asked for), in the parent's coordinates.
    /// </summary>
    public required Rect Anchor { get; init; }

    /// <summary>
    /// The size the popup asks for, the part of its view that is placed (without <see cref="Outset"/>). The system may
    /// make it smaller where <see cref="Adjustments"/> let it resize, never larger.
    /// </summary>
    public required Size Size { get; init; }

    /// <summary>Which side of the anchor it goes on, unless the system flips it (<see cref="PopupAdjustments.FlipX"/>, <see cref="PopupAdjustments.FlipY"/>).</summary>
    public PopupSide Side { get; init; }

    /// <summary>How it lines up with the anchor along that side: across for one below or above, down for one at the right or left.</summary>
    public PopupAlign Align { get; init; }

    /// <summary>The space between it and the anchor, on whichever side it goes (flipped too): zero or more.</summary>
    public float Gap { get; init; }

    /// <summary>
    /// How far it moves along the anchor's side from where <see cref="Align"/> puts it, right or down for more than
    /// zero: a submenu rising by its own top padding, so its first item is level with the item it hangs from. A flip
    /// along the anchor's side keeps it as it is (as Wayland's compositors do), mirroring only the alignment.
    /// </summary>
    public float Offset { get; init; }

    /// <summary>
    /// What the system may do where the popup, so placed, wouldn't be wholly on the screen: flip it to the other side of
    /// the anchor, slide it along, make it smaller. Each is tried in that order, and a flip only where the other side
    /// has room. None, as at first, leaves it where it goes, cut off by the screen's edge.
    /// </summary>
    public PopupAdjustments Adjustments { get; init; }

    /// <summary>
    /// How far its view reaches past the placed part on each side, for what it draws around it (a shadow): the view is
    /// that much larger than the placed part, and only the placed part is kept on the screen. Zero or more on each side.
    /// </summary>
    public Thickness Outset { get; init; }

    /// <summary>Throws where a length isn't finite, or is negative where it can't be.</summary>
    /// <exception cref="ArgumentException">A length isn't finite, or the anchor's size, the size, the gap or a side of the outset is negative.</exception>
    public void Validate()
    {
        if (!(IsFinite(Anchor.X) && IsFinite(Anchor.Y) && IsFinite(Anchor.Width) && IsFinite(Anchor.Height) && Anchor.Width >= 0 && Anchor.Height >= 0))
            throw new ArgumentException("A popup's anchor is a finite rectangle of a size zero or more.", nameof(Anchor));
        if (!(IsFinite(Size.Width) && IsFinite(Size.Height) && Size.Width >= 0 && Size.Height >= 0))
            throw new ArgumentException("A popup's size is finite, zero or more.", nameof(Size));
        if (!(IsFinite(Gap) && Gap >= 0)) throw new ArgumentException("A popup's gap is finite, zero or more.", nameof(Gap));
        if (!IsFinite(Offset)) throw new ArgumentException("A popup's offset is finite.", nameof(Offset));
        if (!(IsFinite(Outset.Left) && IsFinite(Outset.Top) && IsFinite(Outset.Right) && IsFinite(Outset.Bottom)
            && Outset.Left >= 0 && Outset.Top >= 0 && Outset.Right >= 0 && Outset.Bottom >= 0))
        {
            throw new ArgumentException("A popup's outset is finite, zero or more on each side.", nameof(Outset));
        }

        static bool IsFinite(float value) => float.IsFinite(value);
    }

    /// <summary>
    /// Where the popup goes as asked, before any adjustment: on its side of the anchor, the gap away, lined up as asked
    /// and moved along by the offset; in the parent's coordinates.
    /// </summary>
    public Rect Unadjusted => Beside(Side);

    /// <summary>Where the popup goes on <paramref name="side"/> of the anchor, before sliding or resizing.</summary>
    public Rect Beside(PopupSide side)
    {
        var (width, height) = (Size.Width, Size.Height);
        if (side is PopupSide.Below or PopupSide.Above)
        {
            var x = Along(Anchor.X, Anchor.Width, width) + Offset;
            var y = side == PopupSide.Below ? Anchor.Bottom + Gap : Anchor.Y - Gap - height;
            return new Rect(x, y, width, height);
        }
        var top = Along(Anchor.Y, Anchor.Height, height) + Offset;
        var left = side == PopupSide.Right ? Anchor.Right + Gap : Anchor.X - Gap - width;
        return new Rect(left, top, width, height);
    }

    /// <summary>
    /// Where the popup goes kept inside <paramref name="area"/> (a screen's work area, in the parent's coordinates) as
    /// <see cref="Adjustments"/> allow, as Wayland's <c>xdg_positioner</c> describes it: on each axis where it doesn't
    /// fit, flipped to the anchor's other side if it fits there (on the axis it goes out from the anchor, the gap kept
    /// between them; on the other, its alignment mirrored and its offset kept), then slid inside (its start edge first), then cut to the area. For a
    /// platform placing popups itself without a compositor to do it (the headless platform).
    /// </summary>
    public Rect PlaceIn(Rect area)
    {
        var rect = Unadjusted;
        var across = Side is PopupSide.Below or PopupSide.Above;
        // Across: flipping is to the other side for one beside the anchor, mirroring the alignment for one below or above it.
        if (Overflows(rect.X, rect.Right, area.X, area.Right) && (Adjustments & PopupAdjustments.FlipX) != 0)
        {
            var flipped = across ? Mirrored().Beside(Side) : Beside(Side == PopupSide.Right ? PopupSide.Left : PopupSide.Right);
            if (!Overflows(flipped.X, flipped.Right, area.X, area.Right)) rect = rect with { X = flipped.X };
        }
        if (Overflows(rect.Y, rect.Bottom, area.Y, area.Bottom) && (Adjustments & PopupAdjustments.FlipY) != 0)
        {
            var flipped = across ? Beside(Side == PopupSide.Below ? PopupSide.Above : PopupSide.Below) : Mirrored().Beside(Side);
            if (!Overflows(flipped.Y, flipped.Bottom, area.Y, area.Bottom)) rect = rect with { Y = flipped.Y };
        }
        if (Overflows(rect.X, rect.Right, area.X, area.Right) && (Adjustments & PopupAdjustments.SlideX) != 0)
            rect = rect with { X = MathF.Max(area.X, MathF.Min(rect.X, area.Right - rect.Width)) };
        if (Overflows(rect.Y, rect.Bottom, area.Y, area.Bottom) && (Adjustments & PopupAdjustments.SlideY) != 0)
            rect = rect with { Y = MathF.Max(area.Y, MathF.Min(rect.Y, area.Bottom - rect.Height)) };
        if (Overflows(rect.X, rect.Right, area.X, area.Right) && (Adjustments & PopupAdjustments.ResizeX) != 0)
        {
            var left = MathF.Max(rect.X, area.X);
            var right = MathF.Min(rect.Right, area.Right);
            if (right > left) rect = rect with { X = left, Width = right - left };
        }
        if (Overflows(rect.Y, rect.Bottom, area.Y, area.Bottom) && (Adjustments & PopupAdjustments.ResizeY) != 0)
        {
            var top = MathF.Max(rect.Y, area.Y);
            var bottom = MathF.Min(rect.Bottom, area.Bottom);
            if (bottom > top) rect = rect with { Y = top, Height = bottom - top };
        }
        return rect;

        static bool Overflows(float start, float end, float areaStart, float areaEnd) => start < areaStart - Slack || end > areaEnd + Slack;
    }

    // What a placement may be off by and still fit: the rounding of lengths in logical units.
    private const float Slack = 0.001f;

    /// <summary>
    /// The position with its alignment mirrored, for a flip along the anchor's side: the offset stays as it is, as
    /// wlroots, Mutter and KWin keep an <c>xdg_positioner</c>'s offset as they flip its anchor and gravity.
    /// </summary>
    private PopupPosition Mirrored() => this with
    {
        Align = Align switch
        {
            PopupAlign.Start => PopupAlign.End,
            PopupAlign.End => PopupAlign.Start,
            _ => PopupAlign.Center,
        },
    };

    private float Along(float start, float span, float length) => Align switch
    {
        PopupAlign.Center => start + ((span - length) / 2),
        PopupAlign.End => start + span - length,
        _ => start,
    };
}

/// <summary>Which side of its anchor a system-placed popup goes on (<see cref="PopupPosition.Side"/>).</summary>
public enum PopupSide : byte
{
    /// <summary>Below the anchor.</summary>
    Below,

    /// <summary>Above the anchor.</summary>
    Above,

    /// <summary>At the anchor's right, as a submenu beside its item.</summary>
    Right,

    /// <summary>At the anchor's left.</summary>
    Left,
}

/// <summary>How a system-placed popup lines up with its anchor along the side it goes on (<see cref="PopupPosition.Align"/>).</summary>
public enum PopupAlign : byte
{
    /// <summary>Their start edges (left, or top) in line.</summary>
    Start,

    /// <summary>Centered on each other.</summary>
    Center,

    /// <summary>Their end edges (right, or bottom) in line.</summary>
    End,
}

/// <summary>
/// What the system may do to keep a popup on the screen (<see cref="PopupPosition.Adjustments"/>), on each axis, in this
/// order: flip, slide, resize (Wayland's <c>xdg_positioner</c> constraint adjustments).
/// </summary>
[Flags]
public enum PopupAdjustments : byte
{
    /// <summary>Nothing: it goes where it is asked to.</summary>
    None = 0,

    /// <summary>To the anchor's other side across, where it goes off the screen at the right or left and the other side has room.</summary>
    FlipX = 1 << 0,

    /// <summary>To the anchor's other side down, where it goes off the screen at the foot or top and the other side has room.</summary>
    FlipY = 1 << 1,

    /// <summary>Slide it across until it is on the screen (its left edge first, where it is wider than the screen).</summary>
    SlideX = 1 << 2,

    /// <summary>Slide it down or up until it is on the screen (its top edge first, where it is taller than the screen).</summary>
    SlideY = 1 << 3,

    /// <summary>Make it narrower, cutting off what goes off the screen at the right or left.</summary>
    ResizeX = 1 << 4,

    /// <summary>Make it shorter, cutting off what goes off the screen at the foot or top.</summary>
    ResizeY = 1 << 5,
}
