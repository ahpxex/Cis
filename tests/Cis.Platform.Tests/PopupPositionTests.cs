namespace Cis.Platform.Tests;

/// <summary>
/// Where a popup the system places goes (<see cref="PopupPosition"/>): beside its anchor as asked, and kept inside an
/// area as its adjustments allow, as an <c>xdg_positioner</c> is constrained.
/// </summary>
public class PopupPositionTests
{
    private static readonly Rect s_area = new(0, 0, 400, 300);

    private static PopupPosition At(Rect anchor, Size size, PopupSide side = PopupSide.Below, PopupAlign align = PopupAlign.Start,
        PopupAdjustments adjustments = PopupAdjustments.None, float gap = 0, float offset = 0) => new()
        {
            Parent = null!,
            Anchor = anchor,
            Size = size,
            Side = side,
            Align = align,
            Gap = gap,
            Offset = offset,
            Adjustments = adjustments,
        };

    [Theory]
    [InlineData(PopupSide.Below, PopupAlign.Start, 50, 74)]
    [InlineData(PopupSide.Below, PopupAlign.Center, 55, 74)]
    [InlineData(PopupSide.Below, PopupAlign.End, 60, 74)]
    [InlineData(PopupSide.Above, PopupAlign.Start, 50, 6)]
    [InlineData(PopupSide.Right, PopupAlign.Start, 104, 50)]
    [InlineData(PopupSide.Left, PopupAlign.End, 6, 30)]
    public void It_goes_on_its_side_lined_up_as_asked(PopupSide side, PopupAlign align, float x, float y)
    {
        var position = At(new Rect(50, 50, 50, 20), new Size(40, 40), side, align, gap: 4);
        Assert.Equal(new Rect(x, y, 40, 40), position.Unadjusted);
    }

    [Fact]
    public void Without_adjustments_it_stays_where_it_goes_off_the_area()
    {
        var position = At(new Rect(380, 280, 10, 10), new Size(100, 100));
        Assert.Equal(position.Unadjusted, position.PlaceIn(s_area));
    }

    [Fact]
    public void Flipped_only_where_the_other_side_has_room()
    {
        var flips = At(new Rect(50, 200, 40, 20), new Size(80, 90), adjustments: PopupAdjustments.FlipY, gap: 4);
        Assert.Equal(new Rect(50, 200 - 4 - 90, 80, 90), flips.PlaceIn(s_area));
        // No room above either: it stays below, off the area.
        var tall = flips with { Size = new Size(80, 250) };
        Assert.Equal(tall.Unadjusted, tall.PlaceIn(s_area));
        // Beside it, across: to the anchor's left.
        var right = At(new Rect(330, 50, 40, 20), new Size(60, 40), PopupSide.Right, adjustments: PopupAdjustments.FlipX);
        Assert.Equal(new Rect(270, 50, 60, 40), right.PlaceIn(s_area));
    }

    [Fact]
    public void Flipped_along_the_anchor_its_alignment_is_mirrored_and_its_offset_kept()
    {
        // A submenu at the right, rising by 6, near the foot: flipped up along its item, ending level with it, still
        // risen by 6 (as Wayland's compositors keep a positioner's offset through a flip).
        var submenu = At(new Rect(100, 270, 80, 20), new Size(60, 100), PopupSide.Right, adjustments: PopupAdjustments.FlipY, offset: -6);
        Assert.Equal(new Rect(180, 290 - 100 - 6, 60, 100), submenu.PlaceIn(s_area));
    }

    [Fact]
    public void Slid_its_start_edge_first_then_made_smaller()
    {
        var slides = At(new Rect(350, 50, 40, 20), new Size(120, 40), adjustments: PopupAdjustments.SlideX);
        Assert.Equal(new Rect(280, 70, 120, 40), slides.PlaceIn(s_area));
        // Wider than the area: its left edge on the area's.
        var wide = slides with { Size = new Size(500, 40) };
        Assert.Equal(new Rect(0, 70, 500, 40), wide.PlaceIn(s_area));
        // Made smaller, it is cut where it goes off.
        var resized = slides with { Size = new Size(500, 40), Adjustments = PopupAdjustments.SlideX | PopupAdjustments.ResizeX };
        Assert.Equal(new Rect(0, 70, 400, 40), resized.PlaceIn(s_area));
        var cut = At(new Rect(50, 200, 40, 20), new Size(80, 250), adjustments: PopupAdjustments.FlipY | PopupAdjustments.ResizeY);
        Assert.Equal(new Rect(50, 220, 80, 80), cut.PlaceIn(s_area));
    }

    [Fact]
    public void Lengths_that_cant_be_are_refused()
    {
        At(new Rect(0, 0, 0, 0), new Size(0, 0)).Validate();
        Assert.Throws<ArgumentException>(() => At(new Rect(0, 0, -1, 0), new Size(1, 1)).Validate());
        Assert.Throws<ArgumentException>(() => At(new Rect(float.PositiveInfinity, 0, 1, 1), new Size(1, 1)).Validate());
        Assert.Throws<ArgumentException>(() => At(new Rect(0, 0, 1, 1), new Size(1, -1)).Validate());
        Assert.Throws<ArgumentException>(() => At(new Rect(0, 0, 1, 1), new Size(1, 1), gap: -2).Validate());
        Assert.Throws<ArgumentException>(() => At(new Rect(0, 0, 1, 1), new Size(1, 1), offset: float.NaN).Validate());
        Assert.Throws<ArgumentException>(() => (At(new Rect(0, 0, 1, 1), new Size(1, 1)) with { Outset = new Thickness(0, -1, 0, 0) }).Validate());
    }
}
