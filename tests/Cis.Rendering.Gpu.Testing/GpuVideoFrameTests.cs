using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// Video frames go up into one texture per surface, updated in place through upload buffers sized once: a playing
/// stream shows each new picture, makes no texture or buffer per picture, and allocates no managed memory. They read
/// the device's memory: where a device is shared by every renderer (Metal's), the backend's derived class runs them in
/// a collection that runs alone.
/// </summary>
public abstract class GpuVideoFrameTests : GpuRendererTests
{
    [Fact]
    public void A_video_frame_draws_exactly_as_a_bitmap_of_the_same_pixels()
    {
        var bitmaps = Render(ReferenceScenes.Get("bitmaps"));
        var frames = Render(ReferenceScenes.Get("video_frames"));
        Assert.True(bitmaps.Pixels.SequenceEqual(frames.Pixels));
    }

    [Fact]
    public void Each_frame_shows_the_newest_picture_through_one_texture_updated_in_place()
    {
        var stream = new VideoPlayback();
        using var renderer = CreateRenderer();
        using var fresh = new Software.SoftwareRenderer();
        for (var i = 0; i < 8; i++)
        {
            var (scene, value) = stream.Next();
            renderer.Render(scene, VideoPlayback.Size, 2, i == 0 ? null : VideoPlayback.Damage);
            var shown = renderer.Read();
            // The picture's pixel, opaque gray, in the middle of the video's rectangle.
            Assert.Equal(value, shown.Pixels[((30 * shown.Width) + 40) * 4]);
            // Partly redrawn, the frame is what drawing all of it gives.
            fresh.Render(scene, VideoPlayback.Size, 2, null);
            Assert.True(shown.Pixels.SequenceEqual(fresh.Pixels));
        }
        Assert.Equal(1, renderer.Core.VideoTextureCount);
    }

    [Fact]
    public void A_stream_of_full_size_pictures_allocates_no_managed_memory_and_no_gpu_memory_per_picture()
    {
        // 1920 x 1080 pixels: eight megabytes a picture, more than gets a buffer of its own when a bitmap goes up.
        var stream = new VideoPlayback(1920, 1080);
        using var renderer = CreateRenderer();
        void Frames(int count)
        {
            for (var i = 0; i < count; i++) renderer.Render(stream.Next().Scene, VideoPlayback.Size, 2, VideoPlayback.Damage);
        }
        Frames(20);
        var settled = false;
        long managed = 0;
        for (var attempt = 0; attempt < 40 && !settled; attempt++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            Frames(10);
            managed = GC.GetAllocatedBytesForCurrentThread() - start;
            settled = managed == 0;
        }
        Assert.True(settled, $"Frames kept allocating: {managed} bytes in the last 10 frames.");

        Assert.True(renderer.Core.FinishFrames());
        var gpuBefore = GpuMemory.Settled(renderer);
        var allocated = Allocations.Measure(() => Frames(60));
        Assert.True(renderer.Core.FinishFrames());
        Assert.Equal(0, allocated);
        Assert.Equal(gpuBefore, GpuMemory.WaitFor(renderer, gpuBefore));
        // The pictures went up through the surface's own buffers: neither the staging array nor the frames' shared
        // upload buffers grew to their size.
        Assert.InRange(renderer.Core.StagingCapacity, 0, 1 << 20);
        Assert.InRange(renderer.Backend.UploadBufferCapacity, 0, 2 << 20);
        Assert.Equal(1, renderer.Core.VideoTextureCount);
    }

    [Fact]
    public void A_stream_that_changes_size_gets_a_texture_of_the_new_size_and_gives_up_the_old()
    {
        using var renderer = CreateRenderer();
        var plain = TestScenes.Record(ctx => ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Teal), Colors.White);
        renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.True(renderer.Core.FinishFrames());
        var before = GpuMemory.Settled(renderer);

        var surface = new VideoSurface();
        foreach (var (width, height, value) in new[] { (640, 360, 50), (320, 240, 120), (320, 240, 200) })
        {
            surface.Write(width, height, (byte)value, static (pixels, v) =>
            {
                pixels.Fill(v);
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            });
            var frame = surface.Acquire()!;
            var scene = TestScenes.Record(ctx => ctx.DrawVideoFrame(frame, VideoPlayback.Damage), Colors.White);
            renderer.Render(scene, VideoPlayback.Size, 2, null);
            var shown = renderer.Read();
            Assert.Equal(value, shown.Pixels[((30 * shown.Width) + 40) * 4]);
            Assert.Equal(1, renderer.Core.VideoTextureCount);
        }
        // The first size's texture and upload buffer (0.9 MB each) are given up; the second's texture and two buffers
        // (0.3 MB each) are kept, as its surface may show again. Upload buffers count where they are device memory.
        for (var i = 0; i < 4; i++) renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.True(renderer.Core.FinishFrames());
        var kept = GpuMemory.Settled(renderer) - before;
        var buffers = renderer.Backend.CountsUploadBuffers ? 1 : 0;
        Assert.InRange(kept, 320 * 240 * 4 * (1 + (2 * buffers)), 640 * 360 * 4 * (1 + buffers));
    }

    [Fact]
    public void A_picture_too_large_to_keep_is_drawn_and_leaves_no_gpu_memory_behind()
    {
        using var renderer = CreateRenderer();
        var plain = TestScenes.Record(ctx => ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Teal), Colors.White);
        // Every frame in flight has its buffers before the baseline.
        for (var i = 0; i < renderer.Backend.FramesInFlight; i++) renderer.Render(plain, VideoPlayback.Size, 2, null);
        _ = renderer.Read();
        Assert.True(renderer.Core.FinishFrames());
        var before = GpuMemory.Settled(renderer);

        // 4800 x 4800 pixels: with its upload buffers, more than the video budget, so it is drawn and not kept.
        var surface = new VideoSurface();
        foreach (var value in new[] { 60, 160 })
        {
            surface.Write(4800, 4800, (byte)value, static (pixels, v) =>
            {
                pixels.Fill(v);
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            });
            var frame = surface.Acquire()!;
            var scene = TestScenes.Record(ctx => ctx.DrawVideoFrame(frame, VideoPlayback.Damage), Colors.White);
            renderer.Render(scene, VideoPlayback.Size, 2, null);
            var shown = renderer.Read();
            Assert.Equal(value, shown.Pixels[((30 * shown.Width) + 40) * 4]);
            Assert.Equal(0, renderer.Core.VideoTextureCount);
        }
        for (var i = 0; i < 4; i++) renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.True(renderer.Core.FinishFrames());
        Assert.Equal(before, GpuMemory.WaitFor(renderer, before));
    }

    [Fact]
    public void A_surface_not_drawn_for_a_while_gives_up_its_texture_and_goes_up_again_when_drawn()
    {
        using var renderer = CreateRenderer();
        var plain = TestScenes.Record(ctx => ctx.FillRectangle(new Rect(0, 0, 10, 10), Colors.Teal), Colors.White);
        var surface = new VideoSurface();
        surface.Write(640, 360, (byte)90, static (pixels, v) =>
        {
            pixels.Fill(v);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        });
        var frame = surface.Acquire()!;
        var video = TestScenes.Record(ctx => ctx.DrawVideoFrame(frame, VideoPlayback.Damage), Colors.White);
        renderer.Render(video, VideoPlayback.Size, 2, null);
        Assert.Equal(1, renderer.Core.VideoTextureCount);
        renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.True(renderer.Core.FinishFrames());
        var held = GpuMemory.Settled(renderer);

        // Kept while other frames are drawn, up to the limit; then given up, its memory with it.
        for (var i = 1; i < GpuRenderer.VideoIdleFrames; i++) renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.Equal(1, renderer.Core.VideoTextureCount);
        renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.Equal(0, renderer.Core.VideoTextureCount);
        for (var i = 0; i < 4; i++) renderer.Render(plain, VideoPlayback.Size, 2, null);
        Assert.True(renderer.Core.FinishFrames());
        // The texture and its upload buffers (0.9 MB each, the buffers counted where they are device memory) are given
        // up; the frames' own buffers stay as they were.
        var buffers = renderer.Backend.CountsUploadBuffers ? 1 : 0;
        Assert.InRange(held - GpuMemory.Settled(renderer), 640 * 360 * 4 * (1 + buffers), 640 * 360 * 4 * (1 + (2 * buffers)));

        // The frame its view still holds goes up again.
        renderer.Render(video, VideoPlayback.Size, 2, null);
        var shown = renderer.Read();
        Assert.Equal(90, shown.Pixels[((30 * shown.Width) + 40) * 4]);
        Assert.Equal(1, renderer.Core.VideoTextureCount);
    }
}
