using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>Copies the last frame into a buffer, as a backend's renderer does (<c>TryReadPixels</c>).</summary>
internal delegate bool ReadPixels(Span<byte> destination);

/// <summary>
/// A backend's renderer under the shared GPU tests: the renderer itself, which frames go through as an app's do, and
/// its <see cref="GpuRenderer"/> core, whose caches and counts the tests read.
/// </summary>
public sealed class GpuTestRenderer : IRenderHarness
{
    private readonly IRenderer _renderer;
    private readonly ReadPixels _read;

    internal GpuTestRenderer(IRenderer renderer, GpuRenderer core, ReadPixels read)
    {
        _renderer = renderer;
        Core = core;
        _read = read;
    }

    internal GpuRenderer Core { get; }

    /// <summary>The backend under the core, seen through the validating wrapper when the renderer validates.</summary>
    internal IGpuBackend Backend => Core.Backend;

    public int PixelWidth => Core.PixelWidth;

    public int PixelHeight => Core.PixelHeight;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    /// <summary>What the renderer's caches hold, as an app's platform reads it (<see cref="IRenderer.Caches"/>).</summary>
    public RendererCaches Caches => _renderer.Caches;

    public bool TryReadPixels(Span<byte> destination) => _read(destination);

    public RenderedImage Read()
    {
        var pixels = new byte[PixelWidth * PixelHeight * 4];
        Assert.True(TryReadPixels(pixels), "Reading the frame back failed.");
        return new RenderedImage(pixels, PixelWidth, PixelHeight);
    }

    public void Dispose() => _renderer.Dispose();
}
