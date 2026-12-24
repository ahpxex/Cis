namespace Cis.Platform.Tests;

public class AspectRatioTests
{
    private static readonly Size s_any = new(float.PositiveInfinity, float.PositiveInfinity);

    [Fact]
    public void The_side_dragged_is_kept_and_the_other_follows()
    {
        var ratio = new AspectRatio(2, default);
        Assert.Equal(new Size(300, 150), ratio.Follow(new Size(300, 400), dragsWidth: true, dragsHeight: false, default, s_any));
        Assert.Equal(new Size(800, 400), ratio.Follow(new Size(300, 400), dragsWidth: false, dragsHeight: true, default, s_any));
        // From a corner, the one that makes it larger.
        Assert.Equal(new Size(800, 400), ratio.Follow(new Size(300, 400), dragsWidth: true, dragsHeight: true, default, s_any));
        Assert.Equal(new Size(900, 450), ratio.Follow(new Size(900, 400), dragsWidth: true, dragsHeight: true, default, s_any));
    }

    [Fact]
    public void What_is_beside_the_content_is_added_to_the_size_of_the_ratio()
    {
        var ratio = new AspectRatio(2, new Size(10, 30));
        Assert.Equal(new Size(210, 130), ratio.Follow(new Size(210, 0), dragsWidth: true, dragsHeight: false, default, s_any));
        Assert.Equal(new Size(210, 130), ratio.Within(new Size(210, 500)));
        Assert.Equal(new Size(210, 130), ratio.Within(new Size(900, 130)));
    }

    [Fact]
    public void The_limits_hold_across_both_sides()
    {
        var ratio = new AspectRatio(2, default);
        // As wide as the least height asks, and no wider than the largest height lets it.
        Assert.Equal(new Size(400, 200), ratio.Follow(new Size(100, 50), dragsWidth: true, dragsHeight: true, new Size(120, 200), s_any));
        Assert.Equal(new Size(600, 300), ratio.Follow(new Size(1000, 50), dragsWidth: true, dragsHeight: false, default, new Size(900, 300)));
    }

    [Fact]
    public void A_ratio_is_positive_and_finite()
    {
        Assert.Null(AspectRatio.Of(null, default));
        Assert.Equal(new AspectRatio(1.5f, default), AspectRatio.Of(1.5f, default));
        foreach (var bad in (float[])[0, -1, float.NaN, float.PositiveInfinity])
            Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatio.Of(bad, default));
    }
}
