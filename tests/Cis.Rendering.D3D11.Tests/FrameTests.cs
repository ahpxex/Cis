using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <inheritdoc cref="GpuFrameTests"/>
public sealed class FrameTests : GpuFrameTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);
}
