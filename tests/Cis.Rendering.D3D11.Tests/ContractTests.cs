using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// The scene contract on Direct3D 11 (the same checks the CPU reference and the Metal renderer pass), and the frame
/// mechanics every GPU backend shares (<see cref="GpuFrameMechanicsTests"/>), presenting into a stand-in for a swap
/// chain (<see cref="TestPresenter"/>). A real window's swap chain is in <see cref="SwapChainTests"/>.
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
        RendererContracts.InkStaysWithinBounds(() => new D3D11Harness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new D3D11Harness(), damage, scale);
    }
}
