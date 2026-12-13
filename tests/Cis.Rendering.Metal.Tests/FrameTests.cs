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
        // The first frames fill the caches and grow the buffers. Afterwards the runtime still allocates now and then on
        // the thread that triggers its own work (seen in the CPU renderer's test: a few KB, once, with no GC or JIT on
        // the thread, also with tiered compilation off): warm up until frames run allocation-free, which they never
        // would if rendering itself allocated.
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
        var allocated = Allocations.Measure(() => Frames(500, 0));
        var gpuAfter = Msg.Send(device, Sel.Get("currentAllocatedSize"));
        Assert.Equal(0, allocated);
        Assert.Equal(gpuBefore, gpuAfter);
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
        using var renderer = Gpu.CreateRenderer();
        for (var i = 0; i < 3; i++) renderer.Render(plain, size, 2, null);
        long Allocated() => GpuMemory.Allocated(renderer.Device);
        // Earlier tests' renderers may still be giving their memory back.
        var plainMemory = GpuMemory.Settled(renderer.Device);

        renderer.Render(deep, size, 2, null);
        Assert.Equal(6, renderer.LayerPageCount);
        Assert.True(Allocated() > plainMemory);
        // A layer every other frame keeps its page, never making another; the five deeper levels' go.
        var created = renderer.LayerPagesCreated;
        for (var i = 0; i < 300; i++) renderer.Render(i % 2 == 0 ? shallow : plain, size, 2, null);
        Assert.Equal(1, renderer.LayerPageCount);
        Assert.Equal(created, renderer.LayerPagesCreated);
        for (var i = 0; i < 200; i++) renderer.Render(plain, size, 2, null);
        Assert.Equal(0, renderer.LayerPageCount);
        Assert.Equal(plainMemory, GpuMemory.WaitFor(renderer.Device, plainMemory));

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

    /// <summary>Layers whose sizes follow the target's, with masks, a bitmap and a large path inside.</summary>
    private static Scene Churn(Size size) => Record(ctx =>
    {
        using (ctx.PushOpacity(0.8f))
        {
            ctx.FillRectangle(new Rect(0, 0, size.Width, size.Height), Colors.Teal);
            using (ctx.PushOpacity(0.5f))
            {
                ctx.FillRectangle(new Rect(10, 10, size.Width / 2, size.Height / 2), Colors.Yellow, 6);
                ctx.DrawBitmap(Checker, new Rect(20, 20, size.Width / 3, size.Height / 3));
                ctx.DrawGlyphRun(Face.CreateRun(size.Height / 6, TestTypeface.Ring, TestTypeface.Wedge), new Point(20, size.Height - 10), Colors.Black);
            }
        }
        using (ctx.PushTransform(Matrix3x2.CreateScale(size.Width / 30)))
        {
            ctx.FillPath(Star, Color.FromRgba(0, 0, 200, 100));
        }
    }, Colors.White);

    [Fact]
    public void Gpu_memory_plateaus_across_resizes_and_returns_to_its_level_when_renderers_are_disposed()
    {
        Size[] sizes = [new(300, 200), new(800, 600), new(120, 90), new(1000, 300), new(640, 480)];
        var scenes = sizes.Select(Churn).ToArray();
        // The shared context (device, pipelines) outlives renderers; measure from a point where it exists.
        nint device;
        using (var first = Gpu.CreateRenderer())
        {
            first.Render(scenes[0], sizes[0], 1, null);
            device = first.Device;
        }
        var empty = GpuMemory.Settled(device);

        void Cycle(MetalRenderer renderer)
        {
            for (var i = 0; i < sizes.Length; i++)
            {
                renderer.Render(scenes[i], sizes[i], 2, null);
                renderer.Render(scenes[i], sizes[i], 2, new Rect(5, 5, 50, 50));
                renderer.Render(scenes[i], sizes[i], 1.5f, null);
            }
            Assert.True(renderer.TryReadPixels(new byte[renderer.PixelWidth * renderer.PixelHeight * 4]));
        }
        using (var renderer = Gpu.CreateRenderer())
        {
            // Masks are kept from the second time they are drawn: the second cycle keeps those the first drew.
            Cycle(renderer);
            Cycle(renderer);
            // Resizing replaced textures, whose memory may still be on its way back.
            var plateau = GpuMemory.Settled(device);
            for (var i = 0; i < 3; i++)
            {
                Cycle(renderer);
                Assert.Equal(plateau, GpuMemory.WaitFor(device, plateau));
            }
        }
        for (var i = 0; i < 50; i++)
        {
            using var renderer = Gpu.CreateRenderer();
            renderer.Render(scenes[i % scenes.Length], sizes[i % sizes.Length], 1 + (i % 3 * 0.5f), null);
        }
        Assert.Equal(empty, GpuMemory.WaitFor(device, empty));
    }

    /// <summary>
    /// The frame-time baseline: a full redraw of <see cref="Screen"/> at 2400 x 1520 device pixels, measured from
    /// <see cref="MetalRenderer.Render"/> until the GPU finishes. On an M-series Mac this takes about 3.5 ms; the budget
    /// is generous so that only a real regression fails it.
    /// </summary>
    [Fact]
    [Trait("Category", "Timed")]
    public void A_full_frame_of_ui_content_stays_within_budget()
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        const double BudgetMilliseconds = 12;
        var scene = Screen(withHugePath: false);
        using var renderer = Gpu.CreateRenderer();
        var pixels = new byte[2400 * 1520 * 4];
        // Render runs once a frame: the JIT optimizes it (and what it calls) only after some 30 calls, so the frames
        // timed are those after it has, not the first ones run in unoptimized code.
        for (var i = 0; i < 60; i++) renderer.Render(scene, s_screen, 2, null);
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

    /// <summary>The damage of the partial repaints measured here: 150 x 100 points, moving a point a frame.</summary>
    private static Rect PartialDamage(int frame) => new(100 + (frame % 50), 100, 150, 100);

    /// <summary>
    /// What a frame asks of the GPU follows its content and its damage. A full frame of <see cref="Screen"/> draws in
    /// two passes (the opacity layers' pages, then the frame) and about ten draw calls a tile: a batch binds one texture,
    /// and each tile switches between the glyph atlas, the color glyph atlas, a bitmap and layer pages. A partial repaint
    /// draws only what meets its damage. Presenting adds one pass that copies the whole frame into the drawable, since a
    /// drawable does not keep what was last shown in it; measured, the copy takes about 0.1 ms of GPU time at 2400 x 1520
    /// (M5 Pro), so it is not worth a swap chain of the renderer's own to copy only the damage.
    /// </summary>
    [Fact]
    public void A_frames_work_follows_its_content_and_its_damage()
    {
        var scene = Screen(withHugePath: false);
        using var offscreen = Gpu.CreateRenderer();
        using var presenter = new TestPresenter();
        using var presenting = Gpu.CreateRenderer(presenter: presenter);
        offscreen.Render(scene, s_screen, 2, null);
        var full = offscreen.LastFrameWork;
        Assert.Equal(2, full.Passes);
        Assert.InRange(full.DrawCalls, 1, 1250);

        presenting.Render(scene, s_screen, 2, null);
        for (var i = 0; i < 3; i++)
        {
            offscreen.Render(scene, s_screen, 2, PartialDamage(i));
            presenting.Render(scene, s_screen, 2, PartialDamage(i));
        }
        var partial = offscreen.LastFrameWork;
        Assert.InRange(partial.DrawCalls, 1, 40);
        Assert.True(partial.PixelsShaded * 40 < full.PixelsShaded, $"A partial repaint shaded {partial.PixelsShaded} pixels, a full frame {full.PixelsShaded}.");
        // Only the color glyph drawn turned, which is rasterized for each draw, is uploaded again.
        Assert.InRange(partial.UploadedBytes, 0, 4096);
        Assert.Equal(partial with
        {
            Passes = partial.Passes + 1,
            DrawCalls = partial.DrawCalls + 1,
            Instances = partial.Instances + 1,
            PixelsShaded = partial.PixelsShaded + (2400L * 1520),
        }, presenting.LastFrameWork);

        // Nothing damaged: nothing drawn.
        offscreen.Render(scene, s_screen, 2, Rect.Empty);
        Assert.Equal(default, offscreen.LastFrameWork);
    }

    /// <summary>
    /// The start-up baselines: creating the shared context (device, queue, shaders compiled from source, pipelines),
    /// measured at about 0.3 ms with the system's shader cache warm; and a new renderer's first frame of
    /// <see cref="Screen"/>, with every cache empty (glyphs and paths rasterized, the atlas uploaded), until the GPU
    /// finishes: about 9 to 16 ms (M5 Pro). The fastest of three is taken, each from a new renderer, and the budgets are
    /// generous so that only a real regression fails them.
    /// </summary>
    [Fact]
    [Trait("Category", "Timed")]
    public void Starting_up_and_the_first_frame_stay_within_budget()
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        const double ContextBudget = 100;
        const double FirstFrameBudget = 60;
        var scene = Screen(withHugePath: false);
        // Optimize what a frame runs, and what creating a context runs, before timing them.
        using (var warm = Gpu.CreateRenderer())
        {
            for (var i = 0; i < 60; i++) warm.Render(scene, s_screen, 2, null);
        }
        for (var i = 0; i < 3; i++) MetalContext.Create()!.ReleaseObjects();

        double context = double.MaxValue, first = double.MaxValue;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var clock = Stopwatch.StartNew();
            var created = MetalContext.Create();
            context = Math.Min(context, clock.Elapsed.TotalMilliseconds);
            Assert.NotNull(created);
            created.ReleaseObjects();

            clock.Restart();
            using var renderer = Gpu.CreateRenderer();
            Assert.Equal(RenderResult.Presented, renderer.Render(scene, s_screen, 2, null));
            Assert.True(renderer.FinishFrames());
            first = Math.Min(first, clock.Elapsed.TotalMilliseconds);
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"Context: {context:F2} ms, first frame: {first:F2} ms");
        Assert.True(context < ContextBudget, $"Creating the context took {context:F2} ms, over the {ContextBudget} ms budget.");
        Assert.True(first < FirstFrameBudget, $"The first frame took {first:F2} ms, over the {FirstFrameBudget} ms budget.");
    }

    /// <summary>
    /// The partial-repaint baseline: <see cref="PartialDamage"/> redrawn over <see cref="Screen"/> at 2400 x 1520 device
    /// pixels and presented, measured per frame from <see cref="MetalRenderer.Render"/> until the GPU finishes them all
    /// (about 0.16 ms) and as GPU time (about 0.22 ms, half of it the copy into the drawable) on an M5 Pro.
    /// </summary>
    [Fact]
    [Trait("Category", "Timed")]
    public void A_partial_repaint_stays_within_budget()
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        const double BudgetMilliseconds = 1;
        var scene = Screen(withHugePath: false);
        using var presenter = new TestPresenter();
        using var renderer = Gpu.CreateRenderer(presenter: presenter);
        for (var i = 0; i < 100; i++)
        {
            renderer.Render(scene, s_screen, 2, null);
            renderer.Render(scene, s_screen, 2, PartialDamage(i));
        }
        Assert.True(renderer.FinishFrames());
        var before = renderer.GpuTimeSpent;
        const int Frames = 300;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Frames; i++) renderer.Render(scene, s_screen, 2, PartialDamage(i));
        Assert.True(renderer.FinishFrames());
        var perFrame = clock.Elapsed.TotalMilliseconds / Frames;
        var after = renderer.GpuTimeSpent;
        Assert.Equal(Frames, after.Frames - before.Frames);
        var gpuPerFrame = (after.Milliseconds - before.Milliseconds) / Frames;
        TestContext.Current.TestOutputHelper?.WriteLine($"Partial repaint: {perFrame:F3} ms, GPU {gpuPerFrame:F3} ms");
        Assert.True(perFrame < BudgetMilliseconds, $"A partial repaint took {perFrame:F3} ms, over the {BudgetMilliseconds} ms budget.");
        Assert.True(gpuPerFrame < BudgetMilliseconds, $"A partial repaint took {gpuPerFrame:F3} ms of GPU time, over the {BudgetMilliseconds} ms budget.");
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

    [Fact]
    public async Task Renderers_on_separate_threads_share_the_device_and_recover_from_its_loss_together()
    {
        // One render thread per window: renderers share the context from different threads, and a lost device makes
        // every renderer on it report the loss, so each window recreates its renderer on the new context.
        var scene = Record(Everything, Colors.White);
        var size = new Size(100, 76);
        using var reference = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, reference.Render(scene, size, 1, null));
        var expected = Gpu.Read(reference).Pixels;

        using var start = new Barrier(2);
        using var rendered = new Barrier(2);
        using var lost = new Barrier(2);
        // A thread whose assertion failed never reaches the barrier: the other gives up instead of hiding the failure.
        static void Meet(Barrier barrier) =>
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(20)), "The other render thread did not arrive (it failed).");
        void Window(bool simulateLoss)
        {
            var renderer = Gpu.CreateRenderer();
            try
            {
                Meet(start);
                for (var i = 0; i < 20; i++) Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
                // Both rendered on the healthy device before one loses it for both.
                Meet(rendered);
                if (simulateLoss) renderer.SimulateDeviceLoss();
                Meet(lost);
                Assert.Equal(RenderResult.DeviceLost, renderer.Render(scene, size, 1, null));
                renderer.Dispose();
                renderer = Gpu.CreateRenderer();
                for (var i = 0; i < 20; i++) Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 1, null));
                Assert.Equal(expected, Gpu.Read(renderer).Pixels);
            }
            finally
            {
                renderer.Dispose();
            }
        }
        var threads = new[] { Task.Factory.StartNew(() => Window(true), TaskCreationOptions.LongRunning), Task.Factory.StartNew(() => Window(false), TaskCreationOptions.LongRunning) };
        await Task.WhenAll(threads).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }
}
