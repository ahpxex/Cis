using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>Rendering helpers for the CPU renderer's tests. Scene content comes from <see cref="TestScenes"/>.</summary>
internal static class Scenes
{
    /// <summary>Records <paramref name="draw"/> and renders it, by default into a new renderer with a full redraw.</summary>
    public static SoftwareRenderer Render(
        float width,
        float height,
        Action<DrawingContext> draw,
        float scale = 1,
        Color? background = null,
        SoftwareRenderer? renderer = null,
        Rect? damage = null)
    {
        renderer ??= new SoftwareRenderer();
        var scene = TestScenes.Record(draw, background ?? Colors.White);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(width, height), scale, damage));
        return renderer;
    }

    /// <summary>The premultiplied B, G, R, A bytes of one pixel.</summary>
    public static (byte B, byte G, byte R, byte A) PixelAt(SoftwareRenderer renderer, int x, int y)
    {
        var i = ((y * renderer.PixelWidth) + x) * 4;
        var p = renderer.Pixels;
        return (p[i], p[i + 1], p[i + 2], p[i + 3]);
    }
}

/// <summary>The CPU renderer behind the renderer-agnostic checks of <see cref="RendererContracts"/>.</summary>
internal sealed class SoftwareHarness : IRenderHarness
{
    private readonly SoftwareRenderer _renderer = new();

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    public RenderedImage Read() => new(_renderer.Pixels.ToArray(), _renderer.PixelWidth, _renderer.PixelHeight);

    public void Dispose() => _renderer.Dispose();
}
