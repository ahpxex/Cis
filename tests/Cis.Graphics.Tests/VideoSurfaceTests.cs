using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// How a video surface hands out pictures: the newest wins, a held picture never changes, and its buffer is written
/// again only once the frame after the one that let it go starts, so a playing stream allocates nothing.
/// </summary>
public class VideoSurfaceTests
{
    // A picture whose every byte is the value.
    private static void WriteSolid(VideoSurface surface, byte value, int width = 4, int height = 3) =>
        surface.Write(width, height, value, static (pixels, v) => pixels.Fill(v));

    [Fact]
    public void A_surface_has_no_picture_until_one_is_written_and_then_gives_the_newest()
    {
        var surface = new VideoSurface();
        Assert.Null(surface.Acquire());
        Assert.False(surface.HasFrame);
        Assert.Equal(0, surface.Version);

        WriteSolid(surface, 10);
        WriteSolid(surface, 20, width: 2, height: 2);
        Assert.Equal(2, surface.Version);
        var frame = surface.Acquire()!;
        Assert.Same(surface, frame.Surface);
        Assert.Equal((2, 2, 8), (frame.Width, frame.Height, frame.Stride));
        Assert.Equal(2, frame.Sequence);
        Assert.All(frame.Pixels.ToArray(), b => Assert.Equal(20, b));
    }

    [Fact]
    public void Written_pixels_are_copied_row_by_row_over_a_stride_and_read_as_bgra()
    {
        var surface = new VideoSurface();
        // Two rows of two pixels, with four bytes of padding after each row.
        byte[] source = [255, 0, 0, 255, 0, 255, 0, 255, 9, 9, 9, 9, 0, 0, 255, 255, 0, 0, 0, 0, 9, 9, 9, 9];
        surface.Write(2, 2, source, stride: 12, TimeSpan.FromSeconds(1.5));
        var frame = surface.Acquire()!;
        Assert.Equal(TimeSpan.FromSeconds(1.5), frame.Timestamp);
        Assert.Equal(Color.FromRgb(0, 0, 255), frame.GetPixel(0, 0));
        Assert.Equal(Color.FromRgb(0, 255, 0), frame.GetPixel(1, 0));
        Assert.Equal(Color.FromRgb(255, 0, 0), frame.GetPixel(0, 1));
        Assert.Equal(Colors.Transparent, frame.GetPixel(1, 1));
        Assert.Throws<ArgumentException>(() => surface.Write(2, 2, source.AsSpan(0, 19), stride: 12));
        Assert.Throws<ArgumentOutOfRangeException>(() => surface.Write(2, 2, source, stride: 4));
    }

    [Fact]
    public void A_held_picture_is_never_written_over_and_goes_back_only_from_the_frame_after_it_was_let_go()
    {
        var surface = new VideoSurface();
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        recycler.NextFrame();
        WriteSolid(surface, 1);
        var held = surface.Acquire()!;
        for (byte v = 2; v < 12; v++) WriteSolid(surface, v);
        Assert.All(held.Pixels.ToArray(), b => Assert.Equal(1, b));

        recycler.NextFrame();
        context.Release(held);
        Assert.Equal(1, recycler.PendingVideoFrames);
        // In the frame it was let go in, the scene before may still be drawing it.
        var free = surface.FreeBuffers;
        for (byte v = 12; v < 20; v++) WriteSolid(surface, v);
        Assert.All(held.Pixels.ToArray(), b => Assert.Equal(1, b));

        recycler.NextFrame();
        Assert.Equal(0, recycler.PendingVideoFrames);
        Assert.Equal(free + 1, surface.FreeBuffers);
    }

    [Fact]
    public void Pictures_nobody_took_are_written_over_with_two_buffers()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        WriteSolid(surface, 2);
        var buffers = new HashSet<VideoFrame>(ReferenceEqualityComparer.Instance);
        for (byte v = 3; v < 30; v++)
        {
            WriteSolid(surface, v);
            var frame = surface.Acquire()!;
            buffers.Add(frame);
            surface.Return(frame);
        }
        Assert.Equal(2, buffers.Count);
    }

    [Fact]
    public void Each_holder_lets_go_of_its_own_hold()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        var first = surface.Acquire()!;
        var second = surface.Acquire()!;
        Assert.Same(first, second);
        WriteSolid(surface, 2);
        surface.Return(first);
        Assert.Equal(0, surface.FreeBuffers);
        surface.Return(second);
        Assert.Equal(1, surface.FreeBuffers);
        Assert.Throws<InvalidOperationException>(() => surface.Return(second));
    }

    [Fact]
    public void Clearing_takes_the_picture_away_until_the_next()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        var version = surface.Version;
        surface.Clear();
        Assert.NotEqual(version, surface.Version);
        Assert.False(surface.HasFrame);
        Assert.Null(surface.Acquire());
        Assert.Equal(1, surface.FreeBuffers);
        WriteSolid(surface, 2);
        Assert.Equal(2, surface.Acquire()!.Pixels[0]);
    }

    [Fact]
    public void Writing_and_clearing_are_told_after_the_fact_with_the_pictures_size()
    {
        var surface = new VideoSurface();
        Assert.Null(surface.PictureSize);
        var told = new List<((int, int)? Size, bool HasFrame)>();
        surface.Changed += s => told.Add((s.PictureSize, s.HasFrame));
        WriteSolid(surface, 1);
        surface.Clear();
        // Clearing an empty surface changes nothing, and tells nothing.
        surface.Clear();
        Assert.Throws<InvalidOperationException>(() =>
            surface.Write(4, 3, 0, static (_, _) => throw new InvalidOperationException("decoder failed")));
        Assert.Equal([((4, 3), true), (null, false)], told);
    }

    [Fact]
    public void A_fill_that_throws_changes_nothing()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        var version = surface.Version;
        Assert.Throws<InvalidOperationException>(() =>
            surface.Write(4, 3, 0, static (_, _) => throw new InvalidOperationException("decoder failed")));
        Assert.Equal(version, surface.Version);
        Assert.Equal(1, surface.Acquire()!.Pixels[0]);
    }

    [Fact]
    public void A_picture_of_another_size_leaves_buffers_of_the_old_one_to_the_collector()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        WriteSolid(surface, 2);
        Assert.Equal(1, surface.FreeBuffers);
        WriteSolid(surface, 3, width: 8, height: 8);
        var frame = surface.Acquire()!;
        Assert.Equal((8, 8), (frame.Width, frame.Height));
        Assert.Equal(1, surface.FreeBuffers);
    }

    [Fact]
    public void A_drawn_picture_is_a_scene_operation_holding_the_frame()
    {
        var surface = new VideoSurface();
        WriteSolid(surface, 1);
        var frame = surface.Acquire()!;
        var context = new DrawingContext();
        context.DrawVideoFrame(frame, new Rect(1, 2, 30, 20), opacity: 0.5f);
        context.DrawVideoFrame(frame, Rect.Empty);
        var list = context.FinishDisplayList();
        var op = Assert.Single(list.Ops.ToArray());
        Assert.Equal(SceneOpKind.VideoFrame, op.Kind);
        Assert.Same(frame, op.Payload);
        Assert.Equal(new Rect(0, 0, 4, 3), op.SourceRect);
        Assert.Equal(0.5f, op.Value);
        Assert.Equal(new Rect(1, 2, 30, 20), list.Bounds);
    }

    [Fact]
    public void Playing_a_stream_through_a_recycler_allocates_nothing()
    {
        var surface = new VideoSurface();
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scene = new Scene();
        VideoFrame? drawn = null;
        byte value = 0;
        void Frame()
        {
            // The writer runs ahead of the frames: two pictures each.
            WriteSolid(surface, value++, width: 64, height: 36);
            WriteSolid(surface, value++, width: 64, height: 36);
            recycler.NextFrame();
            var next = surface.Acquire()!;
            if (drawn is not null) context.Release(drawn);
            drawn = next;
            context.DrawVideoFrame(next, new Rect(0, 0, 64, 36));
            context.FinishScene(scene, Colors.White);
        }
        for (var i = 0; i < 10; i++) Frame();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 100; i++) Frame();
        }));
    }

    [Fact]
    public async Task A_writer_on_another_thread_never_changes_a_held_picture()
    {
        var surface = new VideoSurface();
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            byte value = 0;
            while (!stop.IsCancellationRequested) WriteSolid(surface, value++, width: 32, height: 32);
        }, TestContext.Current.CancellationToken);
        var held = new Queue<(VideoFrame Frame, byte Value)>();
        var deadline = DateTime.UtcNow.AddMilliseconds(500);
        while (DateTime.UtcNow < deadline)
        {
            recycler.NextFrame();
            foreach (var (frame, value) in held)
            {
                foreach (var b in frame.Pixels) Assert.Equal(value, b);
            }
            if (surface.Acquire() is { } next) held.Enqueue((next, next.Pixels[0]));
            if (held.Count > 2) context.Release(held.Dequeue().Frame);
        }
        stop.Cancel();
        await writer;
    }
}
