using System.Numerics;
using Cis.Graphics;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// A shadow left out inside its box is not shaded where the box covers pixels whole, and leaving them out changes no
/// pixel: there it adds nothing.
/// </summary>
public abstract class GpuShadowTests : GpuRendererTests
{
    /// <summary>
    /// Shadows left out inside their boxes over a background that varies, so a pixel wrongly left out or drawn twice shows:
    /// rounded and square, corners larger than the box, fractional positions, offsets past the blur, spread either way,
    /// no blur, flipped, turned a quarter and a little, scaled unevenly, clipped, and in a group.
    /// </summary>
    private static void Shadows(DrawingContext ctx)
    {
        var gradient = Brush.LinearGradient(new Point(0, 0), new Point(240, 160), Colors.White, Color.FromRgb(120, 160, 220));
        ctx.FillRectangle(new Rect(0, 0, 240, 160), gradient);
        var black = Color.FromRgba(0, 0, 0, 180);
        ctx.DrawBoxShadow(new Rect(8, 8, 40, 28), 6, new BoxShadow(black, 0, 3, 10, 0), outsideOnly: true);
        ctx.DrawBoxShadow(new Rect(60.5f, 8.25f, 36.5f, 27.75f), 0, new BoxShadow(Colors.Red, 2, 2, 6, 1), outsideOnly: true);
        ctx.DrawBoxShadow(new Rect(110, 10, 30, 24), 30, new BoxShadow(Colors.Blue, 0, 2, 8, 0), outsideOnly: true);
        ctx.DrawBoxShadow(new Rect(150, 8, 34, 30), 8, new BoxShadow(Colors.Green, 20, 14, 4, -3), outsideOnly: true);
        ctx.DrawBoxShadow(new Rect(196, 8, 30, 30), new CornerRadius(12, 0, 4, 0), new BoxShadow(black, 0, 0, 0, 3), outsideOnly: true);
        using (ctx.PushTransform(Matrix3x2.CreateScale(-1, 1) * Matrix3x2.CreateTranslation(60, 50)))
        {
            ctx.DrawBoxShadow(new Rect(4, 0, 44, 30), new CornerRadius(10, 2, 2, 2), new BoxShadow(black, 3, 4, 9, 1), outsideOnly: true);
        }
        using (ctx.PushTransform(Matrix3x2.CreateRotation(MathF.PI / 2, new Vector2(100, 70))))
        {
            ctx.DrawBoxShadow(new Rect(80, 50, 46, 30), 7, new BoxShadow(Colors.Purple, 2, 5, 8, 0), outsideOnly: true);
        }
        using (ctx.PushTransform(Matrix3x2.CreateRotation(0.3f, new Vector2(170, 75))))
        {
            ctx.DrawBoxShadow(new Rect(150, 60, 40, 28), 6, new BoxShadow(black, 2, 3, 8, 0), outsideOnly: true);
        }
        using (ctx.PushTransform(Matrix3x2.CreateScale(1.6f, 0.7f) * Matrix3x2.CreateTranslation(4, 100)))
        {
            ctx.DrawBoxShadow(new Rect(4, 4, 50, 60), 6, new BoxShadow(Colors.Blue, 2, 2, 8, -1), outsideOnly: true);
        }
        using (ctx.PushClip(new Rect(110, 108, 40, 30), 6))
        {
            ctx.DrawBoxShadow(new Rect(100, 104, 60, 40), 8, new BoxShadow(black, 0, 4, 12, 2), outsideOnly: true);
        }
        using (ctx.PushOpacity(0.6f))
        {
            ctx.DrawBoxShadow(new Rect(170, 110, 56, 36), 10, new BoxShadow(Colors.Red, 0, 4, 10, 0), outsideOnly: true);
            ctx.FillRectangle(new Rect(180, 120, 10, 10), Colors.Teal);
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Leaving_out_what_the_box_covers_changes_no_pixel(float scale)
    {
        var scene = Record(Shadows, Colors.White);
        var size = new Size(240, 160);
        using var whole = CreateRenderer();
        whole.Core.SkipsCoveredShadowInterior = false;
        Assert.Equal(RenderResult.Presented, whole.Render(scene, size, scale, null));
        using var cut = CreateRenderer();
        Assert.Equal(RenderResult.Presented, cut.Render(scene, size, scale, null));

        Assert.Equal(whole.Read().Pixels, cut.Read().Pixels);
        Assert.True(cut.Core.LastFrameWork.PixelsShaded < whole.Core.LastFrameWork.PixelsShaded, $"Shaded {cut.Core.LastFrameWork.PixelsShaded} pixels, {whole.Core.LastFrameWork.PixelsShaded} without leaving any out.");
    }

    [Fact]
    public void A_cards_shadow_is_not_shaded_where_the_card_covers_pixels_whole()
    {
        // A card 300 by 200 with corners of 12: whole between its corners' rows (300 x 176) and columns (276 x 200).
        var scene = Record(ctx => ctx.DrawBoxShadow(new Rect(20, 20, 300, 200), 12, new BoxShadow(Color.FromRgba(0, 0, 0, 60), 0, 2, 8, 0), outsideOnly: true), Colors.White);
        var size = new Size(340, 240);
        using var whole = CreateRenderer();
        whole.Core.SkipsCoveredShadowInterior = false;
        whole.Render(scene, size, 1, null);
        using var cut = CreateRenderer();
        cut.Render(scene, size, 1, null);

        Assert.Equal((300 * 176) + (276 * 24), whole.Core.LastFrameWork.PixelsShaded - cut.Core.LastFrameWork.PixelsShaded);
        Assert.Equal(whole.Read().Pixels, cut.Read().Pixels);
    }
}
