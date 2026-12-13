using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;
using static Cis.Rendering.Software.Tests.Scenes;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Software.Tests;

/// <summary>Exact pixel values that follow from the scene contract, and the renderer's lifecycle.</summary>
public class RendererTests
{
    [Fact]
    public void A_half_covered_pixel_gets_half_the_alpha()
    {
        var r = Render(16, 4, ctx => ctx.FillRectangle(new Rect(0, 0, 10.5f, 4), Colors.Black), background: Colors.Transparent);
        Assert.Equal(255, PixelAt(r, 9, 1).A);
        Assert.Equal(128, PixelAt(r, 10, 1).A);
        Assert.Equal(0, PixelAt(r, 11, 1).A);
    }

    [Fact]
    public void Translucent_colors_blend_source_over_on_premultiplied_values()
    {
        var r = Render(4, 4, ctx => ctx.FillRectangle(new Rect(0, 0, 4, 4), new Color(1, 0, 0, 0.5f)));
        // White * 0.5 + red * 0.5, premultiplied, in B, G, R, A order.
        Assert.Equal(((byte)128, (byte)128, (byte)255, (byte)255), PixelAt(r, 1, 1));

        r = Render(4, 4, ctx => ctx.FillRectangle(new Rect(0, 0, 4, 4), new Color(0, 0, 1, 0.25f)), background: Colors.Transparent);
        Assert.Equal(((byte)64, (byte)0, (byte)0, (byte)64), PixelAt(r, 1, 1));
    }

    [Fact]
    public void Gradients_reproduce_their_stop_colors_exactly_beyond_their_ends()
    {
        var red = Color.FromRgb(200, 10, 30);
        var blue = Color.FromRgb(6, 60, 250);
        // From the center of pixel 10 to the center of pixel 90.
        var r = Render(100, 4, ctx => ctx.FillRectangle(new Rect(0, 0, 100, 4), Brush.LinearGradient(new(10.5f, 0), new(90.5f, 0), red, blue)));
        for (var x = 0; x <= 10; x++) Assert.Equal(((byte)30, (byte)10, (byte)200, (byte)255), PixelAt(r, x, 2));
        for (var x = 90; x < 100; x++) Assert.Equal(((byte)250, (byte)60, (byte)6, (byte)255), PixelAt(r, x, 2));
        // Pixel 50 sits exactly halfway: the average of the stops.
        Assert.Equal(((byte)140, (byte)35, (byte)103, (byte)255), PixelAt(r, 50, 2));
    }

    [Fact]
    public void Fading_one_primitive_directly_matches_fading_it_through_a_layer()
    {
        void Direct(DrawingContext ctx)
        {
            using (ctx.PushOpacity(0.4f))
            {
                ctx.FillRectangle(new Rect(2.5f, 2.5f, 20, 12), Brush.LinearGradient(new(0, 0), new(24, 0), Colors.Red, Colors.Blue), 4);
            }
        }
        void Layered(DrawingContext ctx)
        {
            using (ctx.PushOpacity(0.4f))
            {
                ctx.FillRectangle(new Rect(2.5f, 2.5f, 20, 12), Brush.LinearGradient(new(0, 0), new(24, 0), Colors.Red, Colors.Blue), 4);
                // A second primitive off the canvas forces a layer without adding visible content.
                ctx.FillRectangle(new Rect(500, 500, 1, 1), Colors.Black);
            }
        }
        Assert.False(RecordList(Direct).Ops[0].RequiresLayer);
        Assert.True(RecordList(Layered).Ops[0].RequiresLayer);

        var direct = Render(24, 18, Direct).Pixels.ToArray();
        var layered = Render(24, 18, Layered).Pixels.ToArray();
        for (var i = 0; i < direct.Length; i++) Assert.InRange(direct[i] - layered[i], -1, 1);
    }

    [Fact]
    public void Clips_on_pixel_boundaries_up_to_float_noise_cover_exactly_those_pixels()
    {
        var r = Render(24, 4, ctx =>
        {
            using (ctx.PushClip(Rect.FromLTRB(9.9995f, 0, 19.9995f, 4)))
            {
                ctx.FillRectangle(new Rect(0, 0, 24, 4), Colors.Black);
            }
        });
        Assert.Equal(255, PixelAt(r, 9, 1).R);
        Assert.Equal(0, PixelAt(r, 10, 1).R);
        Assert.Equal(0, PixelAt(r, 19, 1).R);
        Assert.Equal(255, PixelAt(r, 20, 1).R);
    }

    [Fact]
    public void Scale_maps_logical_units_to_device_pixels()
    {
        var r = Render(10, 5, ctx => ctx.FillRectangle(new Rect(2, 1, 3, 2), Colors.Black), scale: 2);
        Assert.Equal((20, 10), (r.PixelWidth, r.PixelHeight));
        // The rectangle covers device pixels 4..9 by 2..5: black there, white around it.
        Assert.Equal(0, PixelAt(r, 4, 2).R);
        Assert.Equal(0, PixelAt(r, 9, 5).R);
        Assert.Equal(255, PixelAt(r, 10, 5).R);
        Assert.Equal(255, PixelAt(r, 4, 1).R);
        Assert.Equal(100, SoftwareRenderer.ToPixels(100.00001f, 1));
        Assert.Equal(151, SoftwareRenderer.ToPixels(100.5f, 1.5f));
        Assert.Equal(0, SoftwareRenderer.ToPixels(-3, 1));
    }

    [Fact]
    public void Size_or_scale_changes_redraw_everything_despite_damage()
    {
        var r = Render(10, 10, ctx => ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Red));
        Render(20, 20, ctx => ctx.FillRectangle(new Rect(0, 0, 20, 20), Colors.Blue), renderer: r, damage: new Rect(0, 0, 1, 1));
        Assert.Equal(PixelAt(r, 0, 0), PixelAt(r, 19, 19));
        Render(20, 20, ctx => ctx.FillRectangle(new Rect(0, 0, 20, 20), Colors.Green), scale: 1.5f, renderer: r, damage: new Rect(0, 0, 1, 1));
        Assert.Equal(PixelAt(r, 0, 0), PixelAt(r, 29, 29));
    }

    [Fact]
    public void Empty_damage_and_empty_targets_draw_nothing()
    {
        var r = Render(8, 8, ctx => ctx.FillRectangle(new Rect(0, 0, 8, 8), Colors.Red));
        var before = r.Pixels.ToArray();
        Render(8, 8, ctx => ctx.FillRectangle(new Rect(0, 0, 8, 8), Colors.Blue), renderer: r, damage: new Rect(50, 50, 4, 4));
        Assert.Equal(before, r.Pixels.ToArray());

        Render(0, 5, ctx => ctx.FillRectangle(new Rect(0, 0, 8, 8), Colors.Blue), renderer: r);
        Assert.Equal(0, r.Pixels.Length);
    }

    [Fact]
    public void Invalid_use_is_rejected()
    {
        var r = new SoftwareRenderer();
        var scene = Record(_ => { }, Colors.White);
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Render(scene, new Size(4, 4), 0, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Render(scene, new Size(4, 4), float.NaN, null));
        r.Render(scene, new Size(4, 4), 1, null);
        r.Dispose();
        r.Dispose();
        Assert.Equal(0, r.Pixels.Length);
        Assert.Throws<ObjectDisposedException>(() => r.Render(scene, new Size(4, 4), 1, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_full_atlas_evicts_pages_without_changing_the_image(int pages)
    {
        // Many glyph sizes overflow a single small page several times within one frame.
        static void ManySizes(DrawingContext ctx)
        {
            for (var i = 0; i < 24; i++)
            {
                var run = Face.CreateRun(8 + i, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot);
                ctx.DrawGlyphRun(run, new Point((i % 4) * 60, 30 + ((i / 4) * 34)), Colors.Black);
            }
        }
        var tiny = new MaskAtlas(pageSize: 64, maxPages: pages);
        var reference = Render(240, 240, ManySizes).Pixels.ToArray();
        var renderer = new SoftwareRenderer(tiny);
        var constrained = Render(240, 240, ManySizes, renderer: renderer);
        Assert.True(tiny.Evictions > 2, "The atlas should have evicted pages several times during the frame.");
        Assert.Equal(reference, constrained.Pixels.ToArray());
        // Drawn again from what the atlas kept and what it makes again.
        constrained = Render(240, 240, ManySizes, renderer: renderer);
        Assert.Equal(reference, constrained.Pixels.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_full_color_glyph_atlas_evicts_pages_without_changing_the_image(int pages)
    {
        // Color glyphs at many sizes, among outline glyphs, overflow a small RGBA page several times in one frame.
        static void ManySizes(DrawingContext ctx)
        {
            for (var i = 0; i < 24; i++)
            {
                var run = Face.CreateRun(8 + i, TestTypeface.Badge, TestTypeface.Ring, TestTypeface.Picture, TestTypeface.Giant);
                ctx.DrawGlyphRun(run, new Point((i % 4) * 60, 30 + ((i / 4) * 34)), Color.FromRgba(30, 60, 200, 255));
            }
        }
        var tiny = new MaskAtlas(64, pages, 4);
        var reference = Render(240, 240, ManySizes).Pixels.ToArray();
        var renderer = new SoftwareRenderer(new MaskAtlas(), tiny);
        var constrained = Render(240, 240, ManySizes, renderer: renderer);
        Assert.Equal(reference, constrained.Pixels.ToArray());
        constrained = Render(240, 240, ManySizes, renderer: renderer);
        Assert.True(tiny.Evictions > 2, "The color atlas should have evicted pages several times during the frame.");
        Assert.Equal(reference, constrained.Pixels.ToArray());
    }

    [Fact]
    public void A_color_glyph_wider_than_a_tile_draws_whole()
    {
        // The giant glyph's color form is a 400-unit square: at 3000 pixels per em it spans 1200 pixels, past one
        // 1024-pixel tile and too large to cache, so it is rendered in two tiles side by side.
        static void Huge(DrawingContext ctx) =>
            ctx.DrawGlyphRun(Face.CreateRun(3000, TestTypeface.Giant), new Point(-250, 1230), Colors.Black);
        var r = Render(1300, 60, Huge);
        var green = ((byte)0x57, (byte)0x8b, (byte)0x2e, (byte)255);
        // The square covers x 50..1250 and y 30..1230 of a canvas 60 pixels tall.
        for (var x = 0; x < 1300; x++)
        {
            for (var y = 0; y < 60; y++)
            {
                var inside = x is >= 50 and < 1250 && y >= 30;
                Assert.True(PixelAt(r, x, y) == (inside ? green : ((byte)255, (byte)255, (byte)255, (byte)255)), $"Pixel ({x}, {y}) is {PixelAt(r, x, y)}.");
            }
        }
    }

    [Fact]
    public void Color_glyphs_take_the_brush_alpha_and_draw_nothing_with_a_transparent_brush()
    {
        static Action<DrawingContext> Square(Color color) =>
            ctx => ctx.DrawGlyphRun(Face.CreateRun(100, TestTypeface.Giant), new Point(0, 50), color);
        // The giant's square covers x 10..50, y 10..50: green over white, faded by the brush's alpha.
        Assert.Equal(((byte)0x57, (byte)0x8b, (byte)0x2e, (byte)255), PixelAt(Render(60, 60, Square(Colors.Black)), 30, 30));
        Assert.Equal(((byte)171, (byte)197, (byte)151, (byte)255), PixelAt(Render(60, 60, Square(new Color(0, 0, 0, 0.5f))), 30, 30));
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), PixelAt(Render(60, 60, Square(Colors.Transparent)), 30, 30));
    }

    [Fact]
    public void Paths_too_large_for_the_atlas_render_like_paths_inside_it()
    {
        // With 64-pixel pages the star (120 pixels) takes the large-mask route; the default atlas holds it.
        static void BigStar(DrawingContext ctx)
        {
            using (ctx.PushTransform(Matrix3x2.CreateScale(3) * Matrix3x2.CreateTranslation(0.3f, 0.6f)))
            {
                ctx.FillPath(Star, Colors.Blue);
                ctx.StrokePath(Star, new StrokeStyle(1, Join: LineJoin.Round), Colors.Black);
            }
        }
        var reference = Render(124, 124, BigStar).Pixels.ToArray();
        var renderer = new SoftwareRenderer(new MaskAtlas(pageSize: 64, maxPages: 1));
        Assert.Equal(reference, Render(124, 124, BigStar, renderer: renderer).Pixels.ToArray());
        // The second frame draws the cached masks.
        Assert.Equal(reference, Render(124, 124, BigStar, renderer: renderer).Pixels.ToArray());
    }

    [Fact]
    public void Paths_too_large_to_cache_are_rasterized_within_the_clip()
    {
        // 6000 pixels across: rasterized every frame, only where the 64-pixel canvas can show it.
        var circle = Path.Circle(new Point(32, 3032), 3000);
        Assert.True(circle.Bounds.Width > MaskCache.MaxLargeMaskSide);
        var r = Render(64, 64, ctx => ctx.FillPath(circle, Colors.Black), background: Colors.Transparent);
        Assert.Equal(0, PixelAt(r, 32, 20).A);
        Assert.Equal(255, PixelAt(r, 32, 40).A);
        Assert.Equal(255, PixelAt(r, 2, 63).A);
    }
}
