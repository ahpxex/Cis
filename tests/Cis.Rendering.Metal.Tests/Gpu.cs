using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <summary>Access to the Metal device for tests, which skip when the machine has none.</summary>
internal static class Gpu
{
    /// <summary>
    /// Set to <c>1</c> to fail instead of skip when there is no Metal device, so a machine that has one cannot pass
    /// these tests without running them.
    /// </summary>
    public const string RequireVariable = "CIS_REQUIRE_METAL";

    public static void Require()
    {
        if (MetalRenderer.IsSupported) return;
        if (Environment.GetEnvironmentVariable(RequireVariable) == "1")
            Assert.Fail($"No Metal device, and {RequireVariable}=1 requires one.");
        Assert.Skip("No Metal device on this machine.");
    }

    public static MetalRenderer CreateRenderer(MaskAtlas? atlas = null, IMetalPresenter? presenter = null, MaskAtlas? colorAtlas = null)
    {
        Require();
        return MetalRenderer.TryCreate(presenter, atlas ?? new MaskAtlas(), colorAtlas) ?? throw new InvalidOperationException("The Metal device went away.");
    }

    public static RenderedImage Read(MetalRenderer renderer)
    {
        var pixels = new byte[renderer.PixelWidth * renderer.PixelHeight * 4];
        Assert.True(renderer.TryReadPixels(pixels), "Reading the frame back failed.");
        return new RenderedImage(pixels, renderer.PixelWidth, renderer.PixelHeight);
    }

    /// <summary>Records and renders a reference scene in a new renderer and reads it back.</summary>
    public static RenderedImage Render(ReferenceScene scene, MaskAtlas? atlas = null)
    {
        using var renderer = CreateRenderer(atlas);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene.Record(), scene.Size, scene.Scale, null));
        return Read(renderer);
    }
}

/// <summary>The Metal renderer behind the renderer-agnostic checks of <see cref="RendererContracts"/>.</summary>
internal sealed class MetalHarness(MaskAtlas? atlas = null) : IRenderHarness
{
    private readonly MetalRenderer _renderer = Gpu.CreateRenderer(atlas);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    public RenderedImage Read() => Gpu.Read(_renderer);

    public void Dispose() => _renderer.Dispose();
}
