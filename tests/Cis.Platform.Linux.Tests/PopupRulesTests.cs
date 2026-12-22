namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The <c>xdg_positioner</c> rules a popup window is asked for with: whole units relative to the parent's window
/// geometry, the anchor grown by the gap and kept inside it, the anchor point and gravity for each side and alignment,
/// the offset along the anchor's side. The anchor points, gravities and adjustments are given as the protocol's numbers, the generated
/// types being internal.
/// </summary>
public class PopupRulesTests
{
    private static readonly Rect s_window = new(0, 0, 400, 300);

    private static PopupPosition At(Rect anchor, PopupSide side = PopupSide.Below, PopupAlign align = PopupAlign.Start, float gap = 0, float offset = 0) => new()
    {
        Parent = null!,
        Anchor = anchor,
        Size = new Size(120.4f, 80),
        Side = side,
        Align = align,
        Gap = gap,
        Offset = offset,
        Adjustments = PopupAdjustments.FlipY | PopupAdjustments.SlideX | PopupAdjustments.ResizeY,
        Outset = new Thickness(6, 2.2f, 6, 10),
    };

    [Fact]
    public void A_popup_below_its_anchor_starts_at_its_bottom_left_and_grows_right_and_down_with_the_gap_in_the_anchor()
    {
        // The gap grows the anchor at both ends of the axis it goes out along, so a flip above keeps it too: compositors
        // keep the offset as they flip.
        var rules = PopupRules.From(At(new Rect(20.5f, 40, 60, 20.2f), gap: 4), s_window);
        Assert.Equal((121, 80, 20, 36, 61, 29), (rules.Width, rules.Height, rules.AnchorX, rules.AnchorY, rules.AnchorWidth, rules.AnchorHeight));
        Assert.Equal((6u /* BottomLeft */, 8u /* BottomRight */, 0, 0), ((uint)rules.Anchor, (uint)rules.Gravity, rules.OffsetX, rules.OffsetY));
        Assert.Equal(8u /* FlipY */ | 1u /* SlideX */ | 32u /* ResizeY */, (uint)rules.Adjustment);
        Assert.Equal(new Thickness(6, 3, 6, 10), PopupRules.Whole(At(default).Outset));
    }

    [Theory]
    [InlineData(PopupSide.Below, PopupAlign.Center, 2u /* Bottom */, 2u /* Bottom */, 3, 0)]
    [InlineData(PopupSide.Below, PopupAlign.End, 8u /* BottomRight */, 6u /* BottomLeft */, 3, 0)]
    [InlineData(PopupSide.Above, PopupAlign.Start, 5u /* TopLeft */, 7u /* TopRight */, 3, 0)]
    [InlineData(PopupSide.Above, PopupAlign.End, 7u /* TopRight */, 5u /* TopLeft */, 3, 0)]
    [InlineData(PopupSide.Right, PopupAlign.Start, 7u /* TopRight */, 8u /* BottomRight */, 0, 3)]
    [InlineData(PopupSide.Right, PopupAlign.End, 8u /* BottomRight */, 7u /* TopRight */, 0, 3)]
    [InlineData(PopupSide.Left, PopupAlign.Start, 5u /* TopLeft */, 6u /* BottomLeft */, 0, 3)]
    [InlineData(PopupSide.Left, PopupAlign.Center, 3u /* Left */, 3u /* Left */, 0, 3)]
    public void Each_side_and_alignment_has_its_anchor_point_and_gravity(PopupSide side, PopupAlign align, uint anchor, uint gravity,
        int offsetX, int offsetY)
    {
        var rules = PopupRules.From(At(new Rect(20, 40, 60, 20), side, align, gap: 4, offset: 3), s_window);
        Assert.Equal((anchor, gravity, offsetX, offsetY), ((uint)rules.Anchor, (uint)rules.Gravity, rules.OffsetX, rules.OffsetY));
        // The gap grows the anchor along the axis the popup goes out along.
        var grown = side is PopupSide.Below or PopupSide.Above ? (20, 36, 60, 28) : (16, 40, 68, 20);
        Assert.Equal(grown, (rules.AnchorX, rules.AnchorY, rules.AnchorWidth, rules.AnchorHeight));
    }

    [Fact]
    public void The_anchor_is_in_the_parent_s_window_geometry_and_kept_inside_it()
    {
        // A button at the window's foot: the gap below it doesn't fit and is left out, the one above it stays.
        var foot = PopupRules.From(At(new Rect(20, 278, 60, 20), gap: 4), s_window);
        Assert.Equal((20, 274, 60, 26), (foot.AnchorX, foot.AnchorY, foot.AnchorWidth, foot.AnchorHeight));
        // A submenu's item, in its menu's view, whose geometry starts past an outset of 8.
        var item = PopupRules.From(At(new Rect(8, 48, 160, 24), PopupSide.Right), new Rect(8, 8, 160, 100));
        Assert.Equal((0, 40, 160, 24), (item.AnchorX, item.AnchorY, item.AnchorWidth, item.AnchorHeight));
        // Scrolled partly out of the window, and a point: inside it, a unit at least each way.
        var partly = PopupRules.From(At(new Rect(-30, 280, 60, 40)), s_window);
        Assert.Equal((0, 280, 30, 20), (partly.AnchorX, partly.AnchorY, partly.AnchorWidth, partly.AnchorHeight));
        var point = PopupRules.From(At(new Rect(50, 60, 0, 0)), s_window);
        Assert.Equal((50, 60, 1, 1), (point.AnchorX, point.AnchorY, point.AnchorWidth, point.AnchorHeight));
        var past = PopupRules.From(At(new Rect(450, 320, 10, 10)), s_window);
        Assert.Equal((399, 299, 1, 1), (past.AnchorX, past.AnchorY, past.AnchorWidth, past.AnchorHeight));
    }
}
