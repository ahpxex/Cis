using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// The scene contract on Direct3D 11 (the same checks the CPU reference and the Metal renderer pass), and the frame
/// mechanics of a GPU renderer that need no window: atlas resets mid-frame, buffers growing, reading back. Skipped
/// frames and presenting come with the swap chain (roadmap 2.2).
/// </summary>
public class ContractTests
{
    public static TheoryData<string> Operations => [.. RendererContracts.Operations];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation) =>
        RendererContracts.InkStaysWithinBounds(() => new D3D11Harness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new D3D11Harness(), damage, scale);
    }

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
        using (var renderer = Gpu.CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            expected = Gpu.Read(renderer);
        }
        var tiny = new MaskAtlas(pageSize: 96, maxPages: pages);
        using (var renderer = Gpu.CreateRenderer(tiny))
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = Gpu.Read(renderer);
            Assert.True(tiny.Evictions > 2, "The atlas should have evicted pages several times during the frame.");
            Assert.Equal(expected.Pixels, actual.Pixels);
            // Drawn again from what the atlas kept and what it makes again.
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = Gpu.Read(renderer);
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
        using (var renderer = Gpu.CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            expected = Gpu.Read(renderer);
        }
        var tiny = new MaskAtlas(64, pages, 4);
        using (var renderer = Gpu.CreateRenderer(colorAtlas: tiny))
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = Gpu.Read(renderer);
            Assert.True(tiny.Evictions > 2, "The color atlas should have evicted pages several times during the frame.");
            Assert.Equal(expected.Pixels, actual.Pixels);
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            actual = Gpu.Read(renderer);
        }
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    [Fact]
    public void A_color_glyph_wider_than_a_tile_draws_whole()
    {
        // 1200 pixels of the giant glyph's square: two tiles, neither cached.
        var scene = Record(ctx => ctx.DrawGlyphRun(Face.CreateRun(3000, TestTypeface.Giant), new Point(-250, 1230), Colors.Black), Colors.White);
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(1300, 60), 1, null));
        var image = Gpu.Read(renderer);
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
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
        var first = Gpu.Read(renderer);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
        Assert.Equal(first.Pixels, Gpu.Read(renderer).Pixels);
        // Spot-check one of the last squares.
        var (b, g, r, a) = first.PixelAt(397, 247);
        Assert.Equal((255, 200), (a, b));
        Assert.Equal((3999 & 255, (3999 >> 4) & 255), (r, g));
    }

    [Fact]
    public void Reading_back_needs_a_frame()
    {
        using var renderer = Gpu.CreateRenderer();
        Assert.False(renderer.TryReadPixels([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(new Scene(), new Size(10, 10), 0, null));
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => renderer.Render(new Scene(), new Size(10, 10), 1, null));
    }
}
