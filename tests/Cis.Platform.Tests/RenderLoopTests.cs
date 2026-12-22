using System.Collections.Concurrent;
using Cis.Graphics;

namespace Cis.Platform.Tests;

/// <summary>The hand-over of scenes between the UI thread and a view's render thread.</summary>
public class RenderLoopTests
{
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    /// <summary>A surface that records what it renders, and can be told what to return or to wait.</summary>
    private sealed class FakeSurface(Func<RenderResult>? result = null, ManualResetEventSlim? gate = null) : IRenderSurface
    {
        public ConcurrentQueue<(Scene Scene, Rect? Damage, bool Synchronous, int Thread)> Frames { get; } = new();
        public int Shown;
        public int DisposedOnThread = -1;

        public string Name => "Fake";

        public long Memory;

        public long GpuMemory => Volatile.Read(ref Memory);

        // Set before the frame that reports it is submitted: the hand-over of the frame orders the write before the read.
        public RendererCaches Cached;

        public RendererCaches Caches => Cached;

        public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
        {
            gate?.Wait(s_patience);
            Frames.Enqueue((scene, damage, synchronous, Environment.CurrentManagedThreadId));
            return result?.Invoke() ?? RenderResult.Presented;
        }

        public void ShowScheduled() => Interlocked.Increment(ref Shown);

        public int ScheduledWaits;

        public void WaitUntilScheduled() => Interlocked.Increment(ref ScheduledWaits);

        public int CapturedOnThread = -1;

        /// <summary>A pixel whose blue is the tag of the frame drawn last; null before any.</summary>
        public CapturedFrame? Capture(float scale)
        {
            CapturedOnThread = Environment.CurrentManagedThreadId;
            if (Frames.IsEmpty) return null;
            var tag = (byte)Frames.Last().Damage!.Value.X;
            return new CapturedFrame(1, 1, scale, [tag, 0, 0, 255]);
        }

        public void Dispose() => DisposedOnThread = Environment.CurrentManagedThreadId;
    }

    private sealed class Harness : IDisposable
    {
        public Harness(params IRenderSurface?[] surfaces)
        {
            var queue = new Queue<IRenderSurface?>(surfaces);
            Loop = new RenderLoop(() =>
            {
                Interlocked.Increment(ref Created);
                return queue.Count > 0 ? queue.Dequeue() : null;
            }, () => Interlocked.Increment(ref SkippedCalls), ex => Failures.Enqueue(ex), "test render");
        }

        public RenderLoop Loop { get; }
        public int Created;
        public int SkippedCalls;
        public ConcurrentQueue<Exception> Failures { get; } = new();

        /// <summary>Submits a frame whose damage carries <paramref name="tag"/>, waiting for a free scene.</summary>
        public Scene Submit(float tag, bool synchronous = false)
        {
            var deadline = DateTime.UtcNow + s_patience;
            Scene? scene;
            while (!Loop.TryGetFreeScene(out scene))
            {
                Assert.True(DateTime.UtcNow < deadline, "No scene became free.");
                Thread.Yield();
            }
            Loop.Submit(scene, new Size(10, 10), 1, new Rect(tag, 0, 1, 1), synchronous);
            return scene;
        }

        public void Dispose() => Loop.Dispose();
    }

    [Fact]
    public async Task A_capture_waits_for_the_frames_submitted_before_it_and_is_taken_on_the_render_thread()
    {
        using var gate = new ManualResetEventSlim(false);
        var surface = new FakeSurface(gate: gate);
        using var harness = new Harness(surface);
        harness.Submit(7);
        var capture = harness.Loop.CaptureAsync();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(capture.IsCompleted);
        gate.Set();
        var frame = await capture.WaitAsync(s_patience, TestContext.Current.CancellationToken);
        Assert.Equal(7, frame.Pixels[0]);
        Assert.Equal(surface.Frames.Single().Thread, surface.CapturedOnThread);

        // Without a new frame, the same one again.
        frame = await harness.Loop.CaptureAsync().WaitAsync(s_patience, TestContext.Current.CancellationToken);
        Assert.Equal(7, frame.Pixels[0]);
    }

    [Fact]
    public async Task A_capture_fails_without_a_frame_and_once_the_loop_stopped()
    {
        var harness = new Harness(new FakeSurface());
        // The surface is made with the first frame: before it there is nothing to capture.
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Loop.CaptureAsync().WaitAsync(s_patience, TestContext.Current.CancellationToken));
        harness.Submit(1);
        harness.Loop.WaitIdle();
        harness.Dispose();
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Loop.CaptureAsync().WaitAsync(s_patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Every_submitted_frame_is_rendered_in_order_on_one_render_thread()
    {
        var surface = new FakeSurface();
        using (var harness = new Harness(surface))
        {
            for (var i = 0; i < 200; i++) harness.Submit(i);
            harness.Loop.WaitIdle();
            Assert.Equal(200, harness.Loop.Presented);
            Assert.Equal("Fake", harness.Loop.Renderer);
            Assert.Equal(1, harness.Created);
        }
        var frames = surface.Frames.ToArray();
        Assert.Equal(Enumerable.Range(0, 200).Select(i => (float)i), frames.Select(f => f.Damage!.Value.X));
        var renderThread = frames[0].Thread;
        Assert.NotEqual(Environment.CurrentManagedThreadId, renderThread);
        Assert.All(frames, f => Assert.Equal(renderThread, f.Thread));
        // The surface is disposed where it was used.
        Assert.Equal(renderThread, surface.DisposedOnThread);
    }

    [Fact]
    public void The_UI_thread_is_at_most_one_frame_ahead()
    {
        using var gate = new ManualResetEventSlim();
        var surface = new FakeSurface(gate: gate);
        using var harness = new Harness(surface);
        var first = harness.Submit(1);
        // Once the render thread took the first scene (it now waits in Render), the other one is free.
        Assert.True(SpinWait.SpinUntil(() => harness.Loop.TryGetFreeScene(out _), s_patience));
        var second = harness.Submit(2);
        Assert.NotSame(first, second);
        // Both scenes are taken: one rendering, one waiting.
        Assert.False(harness.Loop.TryGetFreeScene(out _));
        gate.Set();
        harness.Loop.WaitIdle();
        Assert.Equal(2, harness.Loop.Presented);
        Assert.True(harness.Loop.TryGetFreeScene(out _));
    }

    [Fact]
    public void A_scene_must_come_from_the_loop_and_be_submitted_once()
    {
        using var harness = new Harness(new FakeSurface());
        Assert.True(harness.Loop.TryGetFreeScene(out var scene));
        Assert.Throws<InvalidOperationException>(() => harness.Loop.Submit(new Scene(), new Size(1, 1), 1, null, false));
        harness.Loop.Submit(scene, new Size(1, 1), 1, null, false);
        Assert.Throws<InvalidOperationException>(() => harness.Loop.Submit(scene, new Size(1, 1), 1, null, false));
    }

    [Fact]
    public void A_synchronous_frame_is_shown_by_the_UI_thread_after_rendering()
    {
        var surface = new FakeSurface();
        using var harness = new Harness(surface);
        harness.Submit(1, synchronous: true);
        harness.Loop.WaitIdle();
        Assert.Equal(0, surface.Shown);
        harness.Loop.ShowScheduled();
        Assert.Equal(1, surface.Shown);
        harness.Loop.WaitUntilScheduled();
        Assert.Equal(1, surface.ScheduledWaits);
        Assert.True(surface.Frames.Single().Synchronous);
    }

    [Fact]
    public void A_lost_device_recreates_the_surface_and_redraws_the_frame_in_full()
    {
        var lost = new FakeSurface(() => RenderResult.DeviceLost);
        var replacement = new FakeSurface();
        using var harness = new Harness(lost, replacement);
        var scene = harness.Submit(7);
        harness.Loop.WaitIdle();

        Assert.Equal(1, harness.Loop.DeviceLosses);
        Assert.Equal(1, harness.Loop.Presented);
        Assert.Equal(2, harness.Created);
        Assert.NotEqual(-1, lost.DisposedOnThread);
        var redrawn = Assert.Single(replacement.Frames);
        Assert.Same(scene, redrawn.Scene);
        Assert.Null(redrawn.Damage);
        Assert.Empty(harness.Failures);
    }

    [Fact]
    public void The_GPU_memory_and_caches_reported_are_the_surfaces_after_the_latest_frame()
    {
        static RendererCaches Holding(long managed, long gpu) =>
            new(new CacheMemory(managed, 4 << 20, gpu, 4 << 20), default, default, default, default, default);

        var surface = new FakeSurface();
        using var harness = new Harness(surface);
        Assert.Equal((0, default(RendererCaches)), harness.Loop.Memory);
        Volatile.Write(ref surface.Memory, 1000);
        surface.Cached = Holding(1 << 20, 1 << 20);
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.Equal((1000, Holding(1 << 20, 1 << 20)), harness.Loop.Memory);
        Assert.Equal(1000, harness.Loop.GpuMemory);
        // Read only as frames render: a change shows once the next frame is drawn.
        Volatile.Write(ref surface.Memory, 600);
        surface.Cached = Holding(2 << 20, 2 << 20);
        Assert.Equal((1000, Holding(1 << 20, 1 << 20)), harness.Loop.Memory);
        // Reported once the frame counts as presented, without waiting for the render thread to go idle.
        harness.Submit(2);
        var deadline = DateTime.UtcNow + s_patience;
        while (harness.Loop.Presented < 2) Assert.True(DateTime.UtcNow < deadline, "The frame was not presented.");
        Assert.Equal((600, Holding(2 << 20, 2 << 20)), harness.Loop.Memory);
    }

    [Fact]
    public void A_skipped_frame_is_counted_and_reported()
    {
        using var harness = new Harness(new FakeSurface(() => RenderResult.Skipped));
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.Equal((0, 1, 1), (harness.Loop.Presented, harness.Loop.Skipped, harness.SkippedCalls));
    }

    [Fact]
    public void An_exception_stops_the_loop_and_reaches_the_UI_thread()
    {
        var surface = new FakeSurface(() => throw new InvalidTimeZoneException("bug"));
        using var harness = new Harness(surface);
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.IsType<InvalidTimeZoneException>(Assert.Single(harness.Failures));
        Assert.False(harness.Loop.TryGetFreeScene(out _));
        Assert.NotEqual(-1, surface.DisposedOnThread);
        // Submitting after the loop stopped does nothing.
        harness.Loop.WaitIdle();
    }

    [Fact]
    public void A_view_without_any_renderer_reports_it()
    {
        using var harness = new Harness();
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.IsType<InvalidOperationException>(Assert.Single(harness.Failures));
    }

    [Fact]
    public void Repeated_losses_within_one_frame_give_up()
    {
        var surfaces = Enumerable.Range(0, 5).Select(_ => (IRenderSurface?)new FakeSurface(() => RenderResult.DeviceLost)).ToArray();
        using var harness = new Harness(surfaces);
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.Single(harness.Failures);
        Assert.Equal(4, harness.Loop.DeviceLosses);
    }

    [Fact]
    public void A_backends_wait_is_used_and_a_close_inside_it_keeps_its_events_until_it_returns()
    {
        using var gate = new ManualResetEventSlim();
        var surface = new FakeSurface(gate: gate);
        RenderLoop? loop = null;
        var waits = 0;
        // What the backend handles while it waits for the frame closes the view: a wait for the thread's end inside it.
        loop = new RenderLoop(() => surface, () => { }, _ => { }, "test render", handle =>
        {
            if (++waits == 1)
            {
                gate.Set();
                // Closed once the frame is drawn: a close before the render thread took the frame up would skip it.
                Assert.True(SpinWait.SpinUntil(() => !surface.Frames.IsEmpty, s_patience));
                loop!.Dispose();
            }
            // Throws if the loop released the handle it is still being waited on with.
            Assert.True(handle.WaitOne(s_patience));
        });
        loop.WaitIdle();
        Assert.Equal(0, waits);
        Assert.True(loop.TryGetFreeScene(out var scene));
        loop.Submit(scene, new Size(10, 10), 1, null, synchronous: true);
        loop.WaitIdle();
        Assert.Equal(2, waits);
        Assert.Single(surface.Frames);
        Assert.NotEqual(-1, surface.DisposedOnThread);
        Assert.False(loop.TryGetFreeScene(out _));
        // Waiting and closing again return at once.
        loop.WaitIdle();
        loop.Dispose();
        Assert.Equal(2, waits);
    }
}
