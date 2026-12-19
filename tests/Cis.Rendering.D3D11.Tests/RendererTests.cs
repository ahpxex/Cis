using Cis.Graphics;
using Cis.Graphics.Rasterization;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>The first things a renderer must get right, each telling apart a different way of getting it wrong.</summary>
/// <remarks>The colors are pure primaries rather than <see cref="Colors"/>' system tints, so each channel is all or nothing.</remarks>
public class RendererTests
{
    /// <summary>
    /// Where the debug layer is installed (CI's machines have it), a renderer made for tests (validating) runs on it, so
    /// the checks of what the layer reports, made after every frame and when a device goes, are made rather than
    /// quietly skipped; a renderer for an app's frames never runs on it.
    /// </summary>
    [Fact]
    public void A_validating_renderer_runs_on_the_debug_layer_where_it_is_installed()
    {
        using var validating = Gpu.CreateRenderer();
        using var plain = D3D11Renderer.TryCreate(null, new MaskAtlas()) ?? throw new InvalidOperationException("The Direct3D 11 device went away.");
        var installed = IsDebugLayerInstalled();
        TestContext.Current.TestOutputHelper?.WriteLine($"The debug layer is {(installed ? "" : "not ")}installed.");
        Assert.Equal(installed, validating.OnDebugLayer);
        Assert.False(plain.OnDebugLayer);
    }

    /// <summary>Whether the system makes a device on the debug layer, asked directly rather than through the renderer.</summary>
    private static unsafe bool IsDebugLayerInstalled()
    {
        var wanted = Interop.Windows.D3DFeatureLevel.Level11_0;
        Interop.Windows.ID3D11Device* device;
        Interop.Windows.ID3D11DeviceContext* context;
        Interop.Windows.D3DFeatureLevel level;
        var hr = Interop.Windows.D3D11.D3D11CreateDevice(null, Interop.Windows.D3DDriverType.Hardware, 0,
            Interop.Windows.D3D11CreateDeviceFlags.BgraSupport | Interop.Windows.D3D11CreateDeviceFlags.Debug,
            &wanted, 1, Interop.Windows.D3D11.SdkVersion, &device, &level, &context);
        if (hr < 0) return false;
        Interop.Windows.Com.Release(ref context);
        Interop.Windows.Com.Release(ref device);
        return true;
    }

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
