using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>Access to a Direct3D 11 device for tests, which skip when the machine has none at feature level 11_0.</summary>
internal static class Gpu
{
    /// <summary>
    /// Set to <c>1</c> to fail instead of skip when there is no device, so a machine that has one (CI's, with WARP)
    /// cannot pass these tests without running them.
    /// </summary>
    public const string RequireVariable = "CIS_REQUIRE_D3D11";

    public static void Require()
    {
        if (D3D11Renderer.IsSupported) return;
        if (Environment.GetEnvironmentVariable(RequireVariable) == "1")
            Assert.Fail($"No Direct3D 11 device at feature level 11_0, and {RequireVariable}=1 requires one.");
        Assert.Skip("No Direct3D 11 device at feature level 11_0 on this machine.");
    }

    /// <summary>
    /// A validating renderer (on the debug layer where it is installed), drawing offscreen or presenting through
    /// <paramref name="presenter"/>, which it then owns.
    /// </summary>
    public static D3D11Renderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null, ID3D11Presenter? presenter = null)
    {
        Require();
        return D3D11Renderer.TryCreate(presenter, atlas ?? new MaskAtlas(), colorAtlas, validate: true)
            ?? throw new InvalidOperationException("The Direct3D 11 device went away.");
    }

    /// <summary>A new renderer for the GPU tests shared by every backend (<c>Cis.Rendering.Gpu.Testing</c>), validating.</summary>
    public static GpuTestRenderer ForSharedTests(MaskAtlas? atlas, MaskAtlas? colorAtlas)
    {
        var renderer = CreateRenderer(atlas, colorAtlas);
        return new GpuTestRenderer(renderer, renderer.Core, renderer.TryReadPixels);
    }

    public static RenderedImage Read(D3D11Renderer renderer)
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

/// <summary>The Direct3D 11 renderer behind the renderer-agnostic checks of <see cref="RendererContracts"/>.</summary>
internal sealed class D3D11Harness(MaskAtlas? atlas = null) : IRenderHarness
{
    private readonly D3D11Renderer _renderer = Gpu.CreateRenderer(atlas);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    public RenderedImage Read() => Gpu.Read(_renderer);

    public void Dispose() => _renderer.Dispose();
}
