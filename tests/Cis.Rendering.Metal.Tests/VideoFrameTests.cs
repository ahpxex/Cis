using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <inheritdoc cref="GpuVideoFrameTests"/>
[Collection(nameof(WholeDevice))]
public sealed class VideoFrameTests : GpuVideoFrameTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);
}
