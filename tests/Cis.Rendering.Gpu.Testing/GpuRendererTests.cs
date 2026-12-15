using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// The base of the GPU tests every backend runs: the core's work (caches, uploads, layers, video, the frame's cost)
/// checked through a real device, which each backend's test project gives by deriving from the test classes and saying
/// how to make its renderer.
/// </summary>
public abstract class GpuRendererTests
{
    /// <summary>
    /// A new renderer of the backend under test, checking that the core keeps the backend's contract (the validating
    /// backend); skips or fails the test, as the backend's tests do, when the machine has no device.
    /// </summary>
    protected abstract GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null);

    /// <summary>Records and renders a reference scene in a new renderer and reads it back.</summary>
    protected RenderedImage Render(ReferenceScene scene)
    {
        using var renderer = CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene.Record(), scene.Size, scene.Scale, null));
        return renderer.Read();
    }
}
