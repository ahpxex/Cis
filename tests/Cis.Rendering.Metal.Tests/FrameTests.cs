using System.Diagnostics;
using System.Numerics;
using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Metal.Tests;

/// <summary>Tests that observe the whole device (its memory, its loss) and so must not run alongside others.</summary>
[CollectionDefinition(nameof(WholeDevice), DisableParallelization = true)]
public sealed class WholeDevice;

/// <summary>Steady-state costs and failure handling of whole frames.</summary>
[Collection(nameof(WholeDevice))]
public class FrameTests
{
    /// <summary>
    /// A screenful of UI-like content: <see cref="TestScenes.Everything"/> tiled 12 x 10 (about 1 300 primitives and
    /// 360 opacity layers), optionally under a path too large to cache, which is rasterized on every draw.
    /// </summary>
    private static Scene Screen(bool withHugePath)
    {
        var everything = RecordList(Everything);
        var huge = Path.Circle(new Point(600, 3400), 3000);
        return Record(ctx =>
        {
            for (var row = 0; row < 10; row++)
            {
                for (var column = 0; column < 12; column++)
                    ctx.DrawDisplayList(everything, Matrix3x2.CreateTranslation(column * 100, row * 76));
            }
            if (withHugePath) ctx.FillPath(huge, Color.FromRgba(0, 0, 255, 40));
        }, Colors.White);
    }

    private static readonly Size s_screen = new(1200, 760);

    [Fact]
    public void Steady_state_frames_allocate_no_managed_memory_and_no_gpu_memory()
    {
        var scene = Screen(withHugePath: true);
        using var renderer = Gpu.CreateRenderer();
        void Frames(int count, int phase)
        {
            for (var i = 0; i < count; i++)
            {
                renderer.Render(scene, s_screen, 2, null);
                renderer.Render(scene, s_screen, 2, new Rect(100 + ((phase + i) % 50), 100, 300, 200));
            }
        }
        // The first frames fill the caches and grow the buffers. While hot methods are being promoted, tiered
        // compilation allocates a little on the thread that triggers it (its worker thread's object): warm up until
        // frames run allocation-free, which they never would if rendering itself allocated.
        Frames(100, 0);
        var settled = false;
        for (var attempt = 0; attempt < 40 && !settled; attempt++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            Frames(25, attempt);
            settled = GC.GetAllocatedBytesForCurrentThread() == start;
        }
        Assert.True(settled, "Frames kept allocating.");

        var device = renderer.Device;
        var gpuBefore = Msg.Send(device, Sel.Get("currentAllocatedSize"));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Frames(500, 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var gpuAfter = Msg.Send(device, Sel.Get("currentAllocatedSize"));
        Assert.Equal(0, allocated);
        Assert.Equal(gpuBefore, gpuAfter);
    }

    /// <summary>
    /// The frame-time baseline: a full redraw of <see cref="Screen"/> at 2400 x 1520 device pixels, measured from
    /// <see cref="MetalRenderer.Render"/> until the GPU finishes. On an M-series Mac this takes about 3.5 ms; the budget
    /// is generous so that only a real regression fails it.
    /// </summary>
    [Fact]
    public void A_full_frame_of_ui_content_stays_within_budget()
    {
        const double BudgetMilliseconds = 12;
        var scene = Screen(withHugePath: false);
        using var renderer = Gpu.CreateRenderer();
        var pixels = new byte[2400 * 1520 * 4];
        for (var i = 0; i < 5; i++) renderer.Render(scene, s_screen, 2, null);
        Assert.True(renderer.TryReadPixels(pixels));

        const int Frames = 60;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Frames; i++) renderer.Render(scene, s_screen, 2, null);
        // Reading back waits for the last frame, so the time covers the GPU work too.
        Assert.True(renderer.TryReadPixels(pixels));
        var perFrame = clock.Elapsed.TotalMilliseconds / Frames;
        TestContext.Current.TestOutputHelper?.WriteLine($"Full frame: {perFrame:F2} ms");
        Assert.True(perFrame < BudgetMilliseconds, $"A full frame took {perFrame:F2} ms, over the {BudgetMilliseconds} ms budget.");
    }

    [Fact]
    public void A_lost_device_is_reported_and_a_new_renderer_recovers()
    {
        var scene = Record(Everything, Colors.White);
        var size = new Size(100, 76);
        using (var renderer = Gpu.CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            renderer.SimulateDeviceLoss();
            Assert.Equal(RenderResult.DeviceLost, renderer.Render(scene, size, 1, null));
            Assert.Equal(RenderResult.DeviceLost, renderer.Render(scene, size, 1, null));
            Assert.False(renderer.TryReadPixels(new byte[100 * 76 * 4]));
        }
        // The lost context was released with its last renderer; the next one starts on a fresh context.
        using var recovered = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, recovered.Render(scene, size, 1, null));
        var image = Gpu.Read(recovered);
        Snapshot.MatchReference(image.Pixels, image.Width, image.Height,
            System.IO.Path.Combine(ReferenceScenes.BaselineDirectory, "everything_1x.png"), Directory.CreateTempSubdirectory().FullName,
            "everything_1x", new SnapshotTolerance(2, 20));
    }
}
