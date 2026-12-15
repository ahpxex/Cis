using Cis.Graphics;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>The first things a renderer must get right, each telling apart a different way of getting it wrong.</summary>
/// <remarks>The colors are pure primaries rather than <see cref="Colors"/>' system tints, so each channel is all or nothing.</remarks>
public class RendererTests
{
    [Fact]
    public void A_rectangle_fills_exactly_the_pixels_it_covers_over_the_background()
    {
        var scene = Record(ctx => ctx.FillRectangle(new Rect(2, 1, 3, 2), Color.FromRgba(255, 0, 0, 255)), Colors.White);
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(8, 4), 1, null));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"The process's first device got its shaders in {D3D11Renderer.ShaderCompileTime.TotalMilliseconds:F0} ms, " +
            (D3D11Device.CompiledShaders.FromDisk ? "read back from the disk." : "compiling them."));
        var image = Gpu.Read(renderer);
        Assert.Equal((8, 4), (image.Width, image.Height));
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var inside = x is >= 2 and < 5 && y is >= 1 and < 3;
                Assert.Equal(inside ? ((byte)0, (byte)0, (byte)255, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255), image.PixelAt(x, y));
            }
        }
    }

    [Fact]
    public void Half_transparent_color_blends_over_what_is_drawn_before_it()
    {
        var scene = Record(ctx =>
        {
            ctx.FillRectangle(new Rect(0, 0, 4, 4), Color.FromRgba(0, 0, 255, 255));
            ctx.FillRectangle(new Rect(0, 0, 4, 4), Color.FromRgba(255, 0, 0, 128));
        }, Colors.White);
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(4, 4), 1, null));
        var (b, g, r, a) = Gpu.Read(renderer).PixelAt(1, 1);
        Assert.Equal(255, a);
        Assert.Equal(0, g);
        Assert.InRange(r, 127, 129);
        Assert.InRange(b, 126, 128);
    }

    [Fact]
    public void Frames_are_drawn_again_into_the_same_texture_and_read_back_each_time()
    {
        using var renderer = Gpu.CreateRenderer();
        foreach (var (r, g, b) in new (byte, byte, byte)[] { (255, 0, 0), (0, 200, 0), (10, 20, 250) })
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Color.FromRgba(r, g, b, 255)), new Size(3, 2), 1, null));
            Assert.Equal((b, g, r, (byte)255), Gpu.Read(renderer).PixelAt(2, 1));
        }
        Assert.True(renderer.FinishFrames());
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"The GPU finished {renderer.GpuTimeSpent.Frames} frames in {renderer.GpuTimeSpent.Milliseconds:F3} ms.");
    }
}
