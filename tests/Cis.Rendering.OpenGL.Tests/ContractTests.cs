using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// The scene contract on OpenGL (the same checks the CPU reference and the other GPU renderers pass), and the frame
/// mechanics every GPU backend shares (<see cref="GpuFrameMechanicsTests"/>), presenting into a real Wayland window of
/// the test compositor (<see cref="WaylandTestPresenter"/>), read back from its framebuffer as each frame is swapped.
/// </summary>
public sealed class ContractTests : GpuFrameMechanicsTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);

    protected override (GpuTestRenderer Renderer, ITestDisplay Display) CreatePresenting()
    {
        var (renderer, window) = Gpu.CreatePresenting();
        return (new GpuTestRenderer(renderer, renderer.Core, renderer.TryReadPixels), window);
    }

    public static TheoryData<string> Operations => [.. RendererContracts.Operations];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation) =>
        RendererContracts.InkStaysWithinBounds(() => new GLHarness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new GLHarness(), damage, scale);
    }
}
