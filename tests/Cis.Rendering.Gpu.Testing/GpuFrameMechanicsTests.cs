using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// The frame mechanics of a GPU renderer: atlas pages evicted mid-frame, images wider than a tile, buffers growing
/// within a frame, reading back, and presenting to a display (a stand-in for a window, <see cref="ITestDisplay"/>).
/// </summary>
public abstract class GpuFrameMechanicsTests : GpuRendererTests
{
    /// <summary>A renderer that presents its frames to a new display stand-in (<see cref="ITestDisplay"/>).</summary>
    protected abstract (GpuTestRenderer Renderer, ITestDisplay Display) CreatePresenting();

    /// <summary>Many distinct glyph sizes inside layers nested three deep, enough to fill a small atlas several times.</summary>
    private static void ManyGlyphs(DrawingContext ctx)
    {
        using (ctx.PushOpacity(0.9f))
        {
            ctx.FillRectangle(new Rect(0, 0, 200, 180), Color.FromRgba(250, 240, 200, 255));
            for (var row = 0; row < 6; row++)
            {
                using (ctx.PushOpacity(0.7f))
                {
                    ctx.FillRectangle(new Rect(0, row * 30, 200, 26), Color.FromRgba(220, 220, 220, 255));
                    using (ctx.PushOpacity(0.8f))
                    {
                        for (var i = 0; i < 8; i++)
                        {
                            var run = Face.CreateRun(10 + (row * 8) + i, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot);
                            ctx.DrawGlyphRun(run, new Point(4 + (i * 24), (row * 30) + 22), Colors.Black);
                        }
                        ctx.FillPath(Star, Color.FromRgba(200, 0, 0, 120));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Evicting_pages_of_a_full_atlas_mid_frame_inside_nested_layers_changes_nothing(int pages)
    {
        var scene = Record(ManyGlyphs, Colors.White);
        var size = new Size(200, 180);
        RenderedImage expected, actual;
        using (var renderer = CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            expected = renderer.Read();
        }
        var tiny = new MaskAtlas(pageSize: 96, maxPages: pages);
        using (var renderer = CreateRenderer(tiny))
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = renderer.Read();
            Assert.True(tiny.Evictions > 2, "The atlas should have evicted pages several times during the frame.");
            Assert.Equal(expected.Pixels, actual.Pixels);
            // Drawn again from what the atlas kept and what it makes again.
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = renderer.Read();
        }
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Evicting_pages_of_a_full_color_glyph_atlas_mid_frame_changes_nothing(int pages)
    {
        // Color glyphs at many sizes, among outline glyphs and inside layers, overflow a small RGBA page repeatedly.
        static void ManyColorGlyphs(DrawingContext ctx)
        {
            using (ctx.PushOpacity(0.9f))
            {
                for (var i = 0; i < 24; i++)
                {
                    var run = Face.CreateRun(8 + i, TestTypeface.Badge, TestTypeface.Ring, TestTypeface.Picture, TestTypeface.Giant);
                    ctx.DrawGlyphRun(run, new Point((i % 4) * 60, 30 + ((i / 4) * 34)), Color.FromRgba(30, 60, 200, 255));
                }
            }
        }
        var scene = Record(ManyColorGlyphs, Colors.White);
        var size = new Size(240, 240);
        RenderedImage expected, actual;
        using (var renderer = CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            expected = renderer.Read();
        }
        var tiny = new MaskAtlas(64, pages, 4);
        using (var renderer = CreateRenderer(colorAtlas: tiny))
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = renderer.Read();
            Assert.True(tiny.Evictions > 2, "The color atlas should have evicted pages several times during the frame.");
            Assert.Equal(expected.Pixels, actual.Pixels);
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = renderer.Read();
        }
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    [Fact]
    public void A_color_glyph_wider_than_a_tile_draws_whole()
    {
        // 1200 pixels of the giant glyph's square: two tiles, neither cached.
        var scene = Record(ctx => ctx.DrawGlyphRun(Face.CreateRun(3000, TestTypeface.Giant), new Point(-250, 1230), Colors.Black), Colors.White);
        using var renderer = CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(1300, 60), 1, null));
        var image = renderer.Read();
        var green = ((byte)0x57, (byte)0x8b, (byte)0x2e, (byte)255);
        for (var x = 0; x < 1300; x++)
        {
            for (var y = 0; y < 60; y++)
            {
                var inside = x is >= 50 and < 1250 && y >= 30;
                Assert.True(image.PixelAt(x, y) == (inside ? green : ((byte)255, (byte)255, (byte)255, (byte)255)), $"Pixel ({x}, {y}) is {image.PixelAt(x, y)}.");
            }
        }
    }

    [Fact]
    public void Scenes_larger_than_the_buffers_grow_them_within_a_frame()
    {
        // Thousands of instances and uploads: every per-frame buffer starts small and must grow mid-recording.
        var scene = Record(ctx =>
        {
            for (var i = 0; i < 4000; i++)
            {
                var x = i % 80 * 5f;
                var y = i / 80 * 5f;
                ctx.FillRectangle(new Rect(x + 0.5f, y + 0.5f, 4, 4), Color.FromRgba((byte)i, (byte)(i >> 4), 200, 255), 1);
            }
            using (ctx.PushTransform(Matrix3x2.CreateRotation(0.3f)))
            {
                ctx.DrawGlyphRun(Face.CreateRun(40, TestTypeface.Ring, TestTypeface.Wedge, TestTypeface.Dot), new Point(100, 100), Colors.Black);
            }
        }, Colors.White);
        var size = new Size(400, 250);
        using var renderer = CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
        var first = renderer.Read();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
        Assert.Equal(first.Pixels, renderer.Read().Pixels);
        // Spot-check one of the last squares.
        var (b, g, r, a) = first.PixelAt(397, 247);
        Assert.Equal((255, 200), (a, b));
        Assert.Equal((3999 & 255, (3999 >> 4) & 255), (r, g));
    }

    [Fact]
    public void Reading_back_needs_a_frame()
    {
        using var renderer = CreateRenderer();
        Assert.False(renderer.TryReadPixels([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(new Scene(), new Size(10, 10), 0, null));
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => renderer.Render(new Scene(), new Size(10, 10), 1, null));
    }

    // ---- presenting --------------------------------------------------------------------------------------

    [Fact]
    public void A_skipped_frame_is_drawn_with_the_next_one()
    {
        var size = new Size(60, 40);
        var background = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray), Colors.White);
        var withRed = Record(c =>
        {
            c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray);
            c.FillRectangle(new Rect(5, 5, 10, 10), Colors.Red);
        }, Colors.White);
        var withBoth = Record(c =>
        {
            c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray);
            c.FillRectangle(new Rect(5, 5, 10, 10), Colors.Red);
            c.FillRectangle(new Rect(40, 20, 10, 10), Colors.Blue);
        }, Colors.White);

        var (presenting, display) = CreatePresenting();
        using var shown = display;
        using var renderer = presenting;
        Assert.Equal(RenderResult.Presented, renderer.Render(background, size, 2, null));
        display.Available = false;
        Assert.Equal(RenderResult.Skipped, renderer.Render(withRed, size, 2, new Rect(5, 5, 10, 10)));
        Assert.Equal(1, display.Presented);
        display.Available = true;
        // Only the blue square is new, but the red one was never shown.
        Assert.Equal(RenderResult.Presented, renderer.Render(withBoth, size, 2, new Rect(40, 20, 10, 10)));
        Assert.Equal(2, display.Presented);

        using var reference = CreateRenderer();
        Assert.Equal(RenderResult.Presented, reference.Render(withBoth, size, 2, null));
        var expected = reference.Read();
        Assert.Equal(expected.Pixels, renderer.Read().Pixels);
        Assert.Equal(expected.Pixels, display.Read(renderer.PixelWidth, renderer.PixelHeight));
    }

    [Fact]
    public void A_skipped_frame_is_shown_by_the_next_one_even_without_damage()
    {
        var size = new Size(60, 40);
        var first = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray), Colors.White);
        var second = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Green), Colors.White);

        var (presenting, display) = CreatePresenting();
        using var shown = display;
        using var renderer = presenting;
        Assert.Equal(RenderResult.Presented, renderer.Render(first, size, 1, null));
        display.Available = false;
        Assert.Equal(RenderResult.Skipped, renderer.Render(second, size, 1, null));
        Assert.Equal(RenderResult.Skipped, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        display.Available = true;
        Assert.Equal(RenderResult.Presented, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(2, display.Presented);
        Assert.Equal(renderer.Read().Pixels, display.Read(renderer.PixelWidth, renderer.PixelHeight));
        // Shown: an idle frame presents nothing again.
        Assert.Equal(RenderResult.Presented, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(2, display.Presented);
    }

    [Fact]
    public void A_frame_with_nothing_damaged_presents_nothing()
    {
        var scene = Record(Everything, Colors.White);
        var (presenting, display) = CreatePresenting();
        using var shown = display;
        using var renderer = presenting;
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(100, 76), 1, null));
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(100, 76), 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(1, display.Presented);
    }

    /// <summary>
    /// A frame of a new size is shown whole at that size: the display's image follows the frames (a swap chain resizes
    /// its buffers, which the backend lets go of first), and only what the new frame drew is shown.
    /// </summary>
    [Fact]
    public void Frames_of_a_new_size_are_shown_whole_at_that_size()
    {
        var small = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray), Colors.White);
        var large = Record(c =>
        {
            c.FillRectangle(new Rect(0, 0, 90, 70), Colors.Green);
            c.FillRectangle(new Rect(10, 10, 20, 20), Colors.Red);
        }, Colors.White);

        var (presenting, display) = CreatePresenting();
        using var shown = display;
        using var renderer = presenting;
        var frames = new[] { (small, new Size(60, 40)), (large, new Size(90, 70)), (small, new Size(60, 40)), (large, new Size(90, 70)) };
        for (var i = 0; i < frames.Length; i++)
        {
            var (scene, size) = frames[i];
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 2, null));
            Assert.Equal(i + 1, display.Presented);
            Assert.Equal(((int)size.Width * 2, (int)size.Height * 2), (renderer.PixelWidth, renderer.PixelHeight));
            Assert.Equal(renderer.Read().Pixels, display.Read(renderer.PixelWidth, renderer.PixelHeight));
        }
    }
}
