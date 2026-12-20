using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// Access to OpenGL 4.5 core through EGL for tests, which skip when the machine has none, and to a Wayland compositor
/// for the tests that present into a window.
/// </summary>
internal static class Gpu
{
    /// <summary>
    /// Set to <c>1</c> to fail instead of skip when there is no OpenGL 4.5 core context or no Wayland compositor, so a
    /// machine that has them (the virtual machine's Mesa, CI's) cannot pass these tests without running them.
    /// </summary>
    public const string RequireVariable = "CIS_REQUIRE_OPENGL";

    private static bool Required => Environment.GetEnvironmentVariable(RequireVariable) == "1";

    public static void Require()
    {
        if (GLRenderer.IsSupported) return;
        if (Required) Assert.Fail($"EGL makes no OpenGL 4.5 core context here, and {RequireVariable}=1 requires one.");
        Assert.Skip("EGL makes no OpenGL 4.5 core context on this machine.");
    }

    /// <summary>The socket of a Wayland compositor to present into; skips or fails the test when there is none.</summary>
    public static string RequireCompositor()
    {
        Require();
        if (WaylandCompositor.Socket is { } socket) return socket;
        if (Required) Assert.Fail($"{WaylandCompositor.Unavailable} {RequireVariable}=1 requires one.");
        Assert.Skip(WaylandCompositor.Unavailable);
        return "";
    }

    /// <summary>
    /// A validating renderer (on a debug context where the driver offers one), drawing offscreen or presenting through
    /// <paramref name="presenter"/>, which it then owns.
    /// </summary>
    public static GLRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null, IGLPresenter? presenter = null)
    {
        Require();
        return GLRenderer.TryCreate(presenter, atlas ?? new MaskAtlas(), colorAtlas, validate: true)
            ?? throw new InvalidOperationException("EGL made no OpenGL 4.5 core context this time.");
    }

    /// <summary>A new renderer for the GPU tests shared by every backend (<c>Cis.Rendering.Gpu.Testing</c>), validating.</summary>
    public static GpuTestRenderer ForSharedTests(MaskAtlas? atlas, MaskAtlas? colorAtlas)
    {
        var renderer = CreateRenderer(atlas, colorAtlas);
        return new GpuTestRenderer(renderer, renderer.Core, renderer.TryReadPixels);
    }

    /// <summary>A validating renderer presenting into a new window of the test compositor, and the window.</summary>
    public static (GLRenderer Renderer, WaylandTestPresenter Window) CreatePresenting()
    {
        var socket = RequireCompositor();
        var window = new WaylandTestPresenter(socket);
        try
        {
            return (CreateRenderer(presenter: window), window);
        }
        catch
        {
            window.Dispose();
            throw;
        }
    }

    public static RenderedImage Read(GLRenderer renderer)
    {
        var pixels = new byte[renderer.PixelWidth * renderer.PixelHeight * 4];
        Assert.True(renderer.TryReadPixels(pixels), "Reading the frame back failed.");
        return new RenderedImage(pixels, renderer.PixelWidth, renderer.PixelHeight);
    }
}

/// <summary>The OpenGL renderer behind the renderer-agnostic checks of <see cref="RendererContracts"/>.</summary>
internal sealed class GLHarness(MaskAtlas? atlas = null) : IRenderHarness
{
    private readonly GLRenderer _renderer = Gpu.CreateRenderer(atlas);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    public RenderedImage Read() => Gpu.Read(_renderer);

    public void Dispose() => _renderer.Dispose();
}
