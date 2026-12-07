using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// The guarantees that renderers and the layers above them build on: ink stays within recorded bounds, a partial
/// redraw equals a full one, and steady-state frames do not allocate.
/// </summary>
public class ContractTests
{
    public static TheoryData<string> Operations => [.. RendererContracts.Operations];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation) =>
        RendererContracts.InkStaysWithinBounds(() => new SoftwareHarness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new SoftwareHarness(), damage, scale);
    }

    [Fact]
    public void Steady_state_frames_do_not_allocate()
    {
        var renderer = new SoftwareRenderer();
        // Everything, plus a fill too large to cache, which is rasterized again on every draw.
        var huge = Path.Circle(new Point(50, 3040), 3000);
        var scene = Record(ctx =>
        {
            Everything(ctx);
            ctx.FillPath(huge, Color.FromRgba(0, 0, 255, 60));
        }, Colors.White);
        var size = new Size(100, 76);
        // The first frames fill the caches and grow the buffers.
        renderer.Render(scene, size, 1.5f, null);
        renderer.Render(scene, size, 1.5f, null);

        var before = GC.GetAllocatedBytesForCurrentThread();
        renderer.Render(scene, size, 1.5f, null);
        renderer.Render(scene, size, 1.5f, new Rect(20, 20, 40, 30));
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
