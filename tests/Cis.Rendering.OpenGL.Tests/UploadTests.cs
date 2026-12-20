using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <inheritdoc cref="GpuUploadTests"/>
public sealed class UploadTests : GpuUploadTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);
}
