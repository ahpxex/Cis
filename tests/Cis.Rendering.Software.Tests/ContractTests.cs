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
        using var renderer = new SoftwareRenderer();
        // Everything, plus a fill too large to cache, which is rasterized again on every draw.
        var huge = Path.Circle(new Point(50, 3040), 3000);
        var scene = Record(ctx =>
        {
            Everything(ctx);
            ctx.FillPath(huge, Color.FromRgba(0, 0, 255, 60));
        }, Colors.White);
        var size = new Size(100, 76);
        // The first frames fill the caches and grow the buffers. Afterwards the runtime still allocates now and then on
        // the thread that triggers its own work, more often under load from other tests (seen: a few KB, once, with no
        // GC or JIT on this thread, never repeating). So warm up until frames run allocation-free, which they never
        // would if rendering itself allocated, then require that a long run allocates nothing.
        renderer.Render(scene, size, 1.5f, null);
        var settled = false;
        for (var attempt = 0; attempt < 40 && !settled; attempt++) settled = MeasureFrames(5).Allocated == 0;
        Assert.True(settled, $"Frames kept allocating: {MeasureFrames(5)}.");

        var measured = MeasureFrames(50);
        if (measured.Allocated == 0) return;
        // Say whether the allocation repeats (a per-frame allocation in the renderer) or was a one-off.
        var again = string.Join("; ", Enumerable.Range(0, 3).Select(_ => MeasureFrames(50).ToString()));
        Assert.Fail($"Steady-state frames allocated. Measured: {measured}. Again: {again}.");

        // Full frames, each followed by a partial redraw.
        Measurement MeasureFrames(int count)
        {
            long full = 0, partial = 0;
            var gcs = GC.CollectionCount(0);
            var jitted = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            for (var i = 0; i < count; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                renderer.Render(scene, size, 1.5f, null);
                var afterFull = GC.GetAllocatedBytesForCurrentThread();
                renderer.Render(scene, size, 1.5f, new Rect(20 + (i % 10), 20, 40, 30));
                partial += GC.GetAllocatedBytesForCurrentThread() - afterFull;
                full += afterFull - before;
            }
            return new Measurement(full, partial, GC.CollectionCount(0) - gcs,
                System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitted);
        }
    }

    private readonly record struct Measurement(long Full, long Partial, int Collections, long MethodsJitted)
    {
        public long Allocated => Full + Partial;

        public override string ToString() =>
            $"full frames {Full} bytes, partial frames {Partial} bytes, {Collections} gen0 collections, {MethodsJitted} methods jitted on this thread";
    }
}
