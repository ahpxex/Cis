using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// How a bitmap pool reuses a frame's pixels: only once its producer returned it and nothing that draws it (a display
/// list until a recycler empties it, a scene until it is filled again) holds it.
/// </summary>
public class BitmapPoolTests
{
    private static Bitmap Frame(BitmapPool pool, byte value) =>
        pool.Rent(value, static (pixels, value) => pixels.Fill(value));

    private static DisplayList Draw(DrawingContext context, Bitmap frame)
    {
        context.DrawBitmap(frame, new Rect(0, 0, 10, 10));
        return context.FinishDisplayList();
    }

    [Fact]
    public void A_returned_frame_that_nothing_draws_gives_its_pixels_to_the_next_with_a_new_id()
    {
        using var pool = new BitmapPool(4, 2);
        var first = Frame(pool, 1);
        Assert.True(first.IsPooled);
        Assert.Equal((4, 2), (first.Width, first.Height));
        Assert.All(first.Pixels.ToArray(), b => Assert.Equal(1, b));
        pool.Return(first);
        Assert.Equal(1, pool.FreeCount);

        var second = Frame(pool, 2);
        Assert.Equal(1, pool.Created);
        Assert.NotEqual(first.Id, second.Id);
        // One GPU copy for the buffer, written again for the new frame.
        Assert.Equal(first.TextureKey, second.TextureKey);
        Assert.NotEqual(second.Id, second.TextureKey);
        Assert.All(second.Pixels.ToArray(), b => Assert.Equal(2, b));
        // The first frame's pixels are the second's now: reading or drawing it says so instead of showing them.
        Assert.Throws<InvalidOperationException>(() => first.Pixels.Length);
        Assert.Throws<InvalidOperationException>(() => Draw(new DrawingContext(), first));
        Assert.Throws<InvalidOperationException>(() => pool.Return(first));
    }

    [Fact]
    public void A_bitmap_not_of_a_pool_keys_its_texture_by_its_id()
    {
        var bitmap = new Bitmap(1, 1, [1, 2, 3, 4]);
        Assert.False(bitmap.IsPooled);
        Assert.Equal(bitmap.Id, bitmap.TextureKey);
        using var pool = new BitmapPool(1, 1);
        Assert.Throws<ArgumentException>(() => pool.Return(bitmap));
    }

    [Fact]
    public void A_frame_drawn_in_a_list_is_reused_only_once_the_recycler_emptied_the_list()
    {
        using var pool = new BitmapPool(2, 2);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        recycler.NextFrame();
        var first = Frame(pool, 1);
        var list = Draw(context, first);
        pool.Return(first);
        // Drawn: not free, so the next frame takes a new buffer, and the first still reads as it was.
        Assert.Equal(0, pool.FreeCount);
        var second = Frame(pool, 2);
        Assert.Equal(2, pool.Created);
        Assert.All(first.Pixels.ToArray(), b => Assert.Equal(1, b));

        // The element draws the second frame instead and releases its list: the scene of the frame before may still
        // draw it, so it holds the first frame until the recycler empties it in the frame after.
        recycler.NextFrame();
        context.Release(list);
        _ = Draw(context, second);
        Assert.Equal(0, pool.FreeCount);
        recycler.NextFrame();
        Assert.Equal(0, list.Count);
        Assert.Equal(1, pool.FreeCount);
        var third = Frame(pool, 3);
        Assert.Equal(first.TextureKey, third.TextureKey);
        Assert.Equal(2, pool.Created);
    }

    [Fact]
    public void A_returned_frame_still_drawn_can_be_drawn_again_by_what_redraws_it()
    {
        using var pool = new BitmapPool(2, 2);
        var context = new DrawingContext();
        var frame = Frame(pool, 7);
        var list = Draw(context, frame);
        pool.Return(frame);
        // Something drawing it records it again (a resize) while its old list still holds it.
        var again = Draw(context, frame);
        Assert.Equal(2, again.Ops.Length + list.Ops.Length);
        Assert.Equal(0, pool.FreeCount);
    }

    [Fact]
    public void A_scene_holds_the_frames_at_its_root_until_it_is_filled_again()
    {
        using var pool = new BitmapPool(2, 2);
        var context = new DrawingContext();
        var scene = new Scene();
        var frame = Frame(pool, 5);
        context.DrawBitmap(frame, new Rect(0, 0, 2, 2));
        context.FinishScene(scene, Colors.White);
        pool.Return(frame);
        Assert.Equal(0, pool.FreeCount);
        context.FillRectangle(new Rect(0, 0, 2, 2), Colors.Red);
        context.FinishScene(scene, Colors.White);
        Assert.Equal(1, pool.FreeCount);
    }

    [Fact]
    public void A_recording_discarded_lets_go_of_the_frames_it_drew()
    {
        using var pool = new BitmapPool(2, 2);
        var context = new DrawingContext();
        var frame = Frame(pool, 5);
        context.DrawBitmap(frame, new Rect(0, 0, 2, 2));
        context.Reset();
        pool.Return(frame);
        Assert.Equal(1, pool.FreeCount);
    }

    [Fact]
    public void A_returned_frame_nothing_drew_cannot_be_drawn_afresh_nor_returned_twice()
    {
        using var pool = new BitmapPool(2, 2);
        var frame = Frame(pool, 5);
        pool.Return(frame);
        var context = new DrawingContext();
        var error = Assert.Throws<InvalidOperationException>(() => context.DrawBitmap(frame, new Rect(0, 0, 2, 2)));
        Assert.Contains("Copy one to keep it", error.Message);
        Assert.Throws<InvalidOperationException>(() => pool.Return(frame));
        // The failed draw recorded nothing and held nothing.
        Assert.Equal(0, context.Count);
        Assert.Equal(1, pool.FreeCount);
    }

    [Fact]
    public void A_frame_never_returned_stays_valid_after_the_pool_is_disposed()
    {
        var pool = new BitmapPool(2, 2);
        var last = Frame(pool, 9);
        var earlier = Frame(pool, 8);
        pool.Return(earlier);
        pool.Dispose();
        Assert.Equal(0, pool.FreeCount);
        Assert.All(last.Pixels.ToArray(), b => Assert.Equal(9, b));
        _ = Draw(new DrawingContext(), last);
        Assert.Throws<ObjectDisposedException>(() => Frame(pool, 1));
        // Returned now, it goes to the garbage collector rather than the pool.
        pool.Return(last);
        Assert.Equal(0, pool.FreeCount);
    }

    [Fact]
    public void The_pool_keeps_at_most_its_capacity_of_free_buffers()
    {
        using var pool = new BitmapPool(1, 1, capacity: 2);
        var frames = Enumerable.Range(0, 5).Select(i => Frame(pool, (byte)i)).ToList();
        foreach (var frame in frames) pool.Return(frame);
        Assert.Equal(5, pool.Created);
        Assert.Equal(2, pool.FreeCount);
    }

    [Fact]
    public void A_list_left_to_the_garbage_collector_keeps_its_frame_and_the_pool_makes_another()
    {
        using var pool = new BitmapPool(1, 1);
        var context = new DrawingContext();
        var frame = Frame(pool, 1);
        _ = Draw(context, frame);
        pool.Return(frame);
        var next = Frame(pool, 2);
        Assert.Equal(2, pool.Created);
        Assert.NotEqual(frame.TextureKey, next.TextureKey);
    }

    [Fact]
    public void A_steady_stream_drawn_frame_after_frame_reuses_its_buffers_allocating_only_each_frames_bitmap()
    {
        using var pool = new BitmapPool(64, 64);
        var recycler = new Recycler();
        var context = new DrawingContext(recycler);
        var scenes = new[] { new Scene(), new Scene() };
        DisplayList? shown = null;
        Bitmap? current = null;
        var frame = 0;
        void Step()
        {
            // A frame comes, replacing the one shown; then a window frame draws it, as an image element would.
            var next = Frame(pool, (byte)frame);
            if (current is not null) pool.Return(current);
            current = next;
            recycler.NextFrame();
            if (shown is not null) context.Release(shown);
            shown = Draw(context, current);
            context.DrawDisplayList(shown);
            context.FinishScene(scenes[frame++ % 2], Colors.White);
        }
        for (var i = 0; i < 10; i++) Step();
        var created = pool.Created;
        const int Frames = 200;
        var bytes = Allocations.Measure(() =>
        {
            for (var i = 0; i < Frames; i++) Step();
        });
        Assert.Equal(created, pool.Created);
        Assert.InRange(created, 1, 4);
        // A Bitmap object per frame, small: its pixels are the pool's.
        Assert.InRange(bytes, 0, Frames * 96);
    }
}
