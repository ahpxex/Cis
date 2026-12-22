using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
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

    /// <summary>
    /// What the caches report holding: each page of an atlas in the managed heap and a texture mirroring it on the
    /// device, and on the device a path's mask too large for the atlas, a bitmap's texture and a video surface's, each
    /// within its cache's limits even as an atlas overflows; the device's memory holds at least what they report, and
    /// what they give up they no longer report.
    /// </summary>
    [Fact]
    public void The_caches_report_what_they_hold_within_their_limits()
    {
        var atlas = new MaskAtlas(pageSize: 256, maxPages: 2);
        var colorAtlas = new MaskAtlas(pageSize: 128, maxPages: 2, bytesPerPixel: 4);
        using var renderer = CreateRenderer(atlas, colorAtlas);
        var nothing = new RendererCaches(
            Masks: new CacheMemory(0, 2 * 256 * 256, 0, 2 * 256 * 256),
            ColorGlyphs: new CacheMemory(0, 2 * 128 * 128 * 4, 0, 2 * 128 * 128 * 4),
            LargeMasks: new CacheMemory(0, 0, 0, 64L << 20),
            Shadows: default,
            Bitmaps: new CacheMemory(0, 0, 0, 256L << 20),
            Video: new CacheMemory(0, 0, 0, 256L << 20));
        Assert.Equal(nothing, renderer.Caches);

        // A small path and a color glyph (kept in the atlases from their second frame), a path too large for an atlas
        // page (kept as a texture of its own from its second frame) and a bitmap.
        var star = Path.Parse("M40 10 L48 34 L72 34 L52 48 L60 72 L40 58 L20 72 L28 48 L8 34 L32 34 Z");
        var large = Path.Circle(new Point(300, 200), 180);
        var bitmap = Bitmap.Create(64, 48, (byte)90, static (pixels, gray) => pixels.Fill(gray));
        var scene = Record(ctx =>
        {
            ctx.FillPath(star, Colors.Teal);
            ctx.FillPath(large, Color.FromRgba(0, 0, 255, 40));
            ctx.DrawGlyphRun(Face.CreateRun(24, TestTypeface.Badge), new Point(100, 40), Colors.Black);
            ctx.DrawBitmap(bitmap, new Rect(400, 20, 64, 48));
        }, Colors.White);
        var size = new Size(600, 400);
        renderer.Render(scene, size, 1, null);
        Assert.True(renderer.Core.FinishFrames());
        var before = GpuMemory.Settled(renderer);
        var once = renderer.Caches;
        Assert.Equal((0, 0), (once.LargeMasks.Gpu, once.Masks.Managed));
        renderer.Render(scene, size, 1, null);
        renderer.Render(scene, size, 1, null);

        var kept = renderer.Caches;
        Assert.Equal(nothing with
        {
            Masks = nothing.Masks with { Managed = 256 * 256, Gpu = 256 * 256 },
            ColorGlyphs = nothing.ColorGlyphs with { Managed = 128 * 128 * 4, Gpu = 128 * 128 * 4 },
            LargeMasks = nothing.LargeMasks with { Gpu = kept.LargeMasks.Gpu },
            Bitmaps = nothing.Bitmaps with { Gpu = 64 * 48 * 4 },
        }, kept);
        // The circle's mask, give or take its anti-aliased edge and the pixel its position falls in.
        Assert.InRange(kept.LargeMasks.Gpu, 360 * 360, 364 * 364);
        Assert.True(kept.IsWithinLimits);
        Assert.Equal(kept.Masks.Managed + kept.ColorGlyphs.Managed, kept.Managed);
        Assert.True(renderer.Core.FinishFrames());
        Assert.True(GpuMemory.Settled(renderer) - before >= kept.Gpu - once.Gpu,
            "The device holds less than the caches say they hold.");

        // A video picture after picture: its texture and, where the device counts them, an upload buffer for each frame
        // in flight; given up once the surface has gone undrawn for a while.
        var stream = new VideoPlayback();
        for (var i = 0; i < 8; i++) renderer.Render(stream.Next().Scene, VideoPlayback.Size, 1, null);
        var picture = 80 * 60 * 4;
        var buffers = renderer.Backend.CountsUploadBuffers ? renderer.Backend.FramesInFlight : 0;
        Assert.Equal(nothing.Video with { Gpu = picture * (1 + buffers) }, renderer.Caches.Video);
        for (var i = 0; i < GpuRenderer.VideoIdleFrames + 2; i++) renderer.Render(scene, size, 1, new Rect(0, 0, 1, 1));
        Assert.Equal(nothing.Video, renderer.Caches.Video);

        // Many paths, each kept, overflow the mask atlas again and again: it holds its two pages, and no more.
        var many = Record(ctx =>
        {
            for (var i = 0; i < 60; i++) ctx.FillPath(Path.Circle(new Point(40 + ((i % 10) * 50), 40 + ((i / 10) * 50)), 20 + (i % 7)), Colors.Black);
        }, Colors.White);
        for (var i = 0; i < 3; i++) renderer.Render(many, size, 1, null);
        Assert.True(atlas.Evictions > 0, "The atlas should have overflowed.");
        Assert.Equal(nothing.Masks with { Managed = 2 * 256 * 256, Gpu = 2 * 256 * 256 }, renderer.Caches.Masks);
        Assert.True(renderer.Caches.IsWithinLimits);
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
