using System.Numerics;
using Cis.Graphics;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// Steady-state costs and failure handling of whole frames. They read the device's memory: where a device is shared by
/// every renderer (Metal's), the backend's derived class runs them in a collection that runs alone.
/// </summary>
public abstract class GpuFrameTests : GpuRendererTests
{
    /// <summary>
    /// A screenful of UI-like content: <see cref="TestScenes.Everything"/> tiled 12 x 10 (about 1 300 primitives and
    /// 360 opacity layers), optionally under a path too large to cache, which is rasterized on every draw.
    /// </summary>
    protected static Scene Screen(bool withHugePath)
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

    /// <summary>The size of <see cref="Screen"/>, in points.</summary>
    protected static readonly Size ScreenSize = new(1200, 760);

    [Fact]
    public void Steady_state_frames_allocate_no_managed_memory_and_no_gpu_memory()
    {
        var scene = Screen(withHugePath: true);
        using var renderer = CreateRenderer();
        void Frames(int count, int phase)
        {
            for (var i = 0; i < count; i++)
            {
                renderer.Render(scene, ScreenSize, 2, null);
                renderer.Render(scene, ScreenSize, 2, new Rect(100 + ((phase + i) % 50), 100, 300, 200));
            }
        }
        // The first frames fill the caches and grow the buffers. Afterwards the runtime still allocates now and then on
        // the thread that triggers its own work (seen in the CPU renderer's test: a few KB, once, with no GC or JIT on
        // the thread, also with tiered compilation off): warm up until frames run allocation-free, which they never
        // would if rendering itself allocated.
        Frames(100, 0);
        var settled = false;
        long managed = 0;
        for (var attempt = 0; attempt < 40 && !settled; attempt++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            Frames(25, attempt);
            managed = GC.GetAllocatedBytesForCurrentThread() - start;
            settled = managed == 0;
        }
        Assert.True(settled, $"Frames kept allocating: {managed} bytes in the last 25 frames.");

        // GPU memory is compared with the GPU idle: a frame still running holds what it uploaded in a buffer of its own
        // (the huge path's mask, rasterized every draw), released once the GPU is done with it, so a reading taken while
        // the last frame runs counts that buffer. On a slow GPU (CI's) it was still there for one of the two readings.
        Assert.True(renderer.Core.FinishFrames());
        var gpuBefore = GpuMemory.Settled(renderer);
        var allocated = Allocations.Measure(() => Frames(500, 0));
        Assert.True(renderer.Core.FinishFrames());
        Assert.Equal(0, allocated);
        Assert.Equal(gpuBefore, GpuMemory.WaitFor(renderer, gpuBefore));
    }

    /// <summary>
    /// A frame that nests opacity layers six deep (a page per level), then frames without layers: once the deep frame's
    /// pages have gone unused for a while they are given up, and GPU memory returns to the plain frames' level. Pages
    /// still in use every other frame are kept.
    /// </summary>
    [Fact]
    public void Layer_pages_left_unused_are_given_up_and_pages_in_use_are_kept()
    {
        var size = new Size(600, 400);
        var deep = Record(ctx => Nest(ctx, 6), Colors.White);
        var shallow = Record(ctx => Nest(ctx, 1), Colors.White);
        var plain = Record(ctx => ctx.FillRectangle(new Rect(20, 20, 300, 200), Colors.Teal), Colors.White);
        using var renderer = CreateRenderer();
        for (var i = 0; i < 3; i++) renderer.Render(plain, size, 2, null);
        long Allocated() => GpuMemory.Allocated(renderer);
        // Earlier tests' renderers may still be giving their memory back.
        var plainMemory = GpuMemory.Settled(renderer);

        renderer.Render(deep, size, 2, null);
        Assert.Equal(6, renderer.Core.LayerPageCount);
        Assert.True(Allocated() > plainMemory);
        // A layer every other frame keeps its page, never making another; the five deeper levels' go.
        var created = renderer.Core.LayerPagesCreated;
        for (var i = 0; i < 300; i++) renderer.Render(i % 2 == 0 ? shallow : plain, size, 2, null);
        Assert.Equal(1, renderer.Core.LayerPageCount);
        Assert.Equal(created, renderer.Core.LayerPagesCreated);
        for (var i = 0; i < 200; i++) renderer.Render(plain, size, 2, null);
        Assert.Equal(0, renderer.Core.LayerPageCount);
        Assert.Equal(plainMemory, GpuMemory.WaitFor(renderer, plainMemory));

        static void Nest(DrawingContext ctx, int depth)
        {
            if (depth == 0) return;
            using (ctx.PushOpacity(0.9f))
            {
                ctx.FillRectangle(new Rect(10 * depth, 10 * depth, 400, 300), Color.FromRgb((byte)(40 * depth), 90, 160));
                ctx.FillRectangle(new Rect((10 * depth) + 20, (10 * depth) + 20, 400, 300), Colors.Orange);
                Nest(ctx, depth - 1);
            }
        }
    }

    [Fact]
    public void A_lost_device_is_reported_and_a_new_renderer_recovers()
    {
        var scene = Record(Everything, Colors.White);
        var size = new Size(100, 76);
        using (var renderer = CreateRenderer())
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
            renderer.Core.SimulateDeviceLoss();
            Assert.Equal(RenderResult.DeviceLost, renderer.Render(scene, size, 1, null));
            Assert.Equal(RenderResult.DeviceLost, renderer.Render(scene, size, 1, null));
            Assert.False(renderer.TryReadPixels(new byte[100 * 76 * 4]));
        }
        // A renderer made after the loss draws on a device that works.
        using var recovered = CreateRenderer();
        Assert.Equal(RenderResult.Presented, recovered.Render(scene, size, 1, null));
        var image = recovered.Read();
        Snapshot.MatchReference(image.Pixels, image.Width, image.Height,
            System.IO.Path.Combine(ReferenceScenes.BaselineDirectory, "everything_1x.png"), Directory.CreateTempSubdirectory().FullName,
            "everything_1x", new SnapshotTolerance(2, 20));
    }
}
