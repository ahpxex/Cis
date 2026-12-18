using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <summary>
/// The scene contract on Metal (the same checks the CPU reference passes), and the frame mechanics every GPU backend
/// shares (<see cref="GpuFrameMechanicsTests"/>), presenting into a stand-in for a layer's drawables
/// (<see cref="TestPresenter"/>).
/// </summary>
public sealed class ContractTests : GpuFrameMechanicsTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);

    protected override (GpuTestRenderer Renderer, ITestDisplay Display) CreatePresenting()
    {
        var presenter = new TestPresenter();
        var renderer = Gpu.CreateRenderer(presenter: presenter);
        return (new GpuTestRenderer(renderer, renderer.Core, renderer.TryReadPixels), presenter);
    }

    public static TheoryData<string> Operations => [.. RendererContracts.Operations];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation) =>
        RendererContracts.InkStaysWithinBounds(() => new MetalHarness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new MetalHarness(), damage, scale);
    }
}
