using System.Collections.Concurrent;
using Cis.Graphics;

namespace Cis.Platform.MacOS.Tests;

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

        public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
        {
            gate?.Wait(s_patience);
            Frames.Enqueue((scene, damage, synchronous, Environment.CurrentManagedThreadId));
            return result?.Invoke() ?? RenderResult.Presented;
        }

        public void ShowScheduled() => Interlocked.Increment(ref Shown);

        public int ScheduledWaits;

        public void WaitUntilScheduled() => Interlocked.Increment(ref ScheduledWaits);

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
    public void The_GPU_memory_reported_is_the_surfaces_after_the_latest_frame()
    {
        var surface = new FakeSurface();
        using var harness = new Harness(surface);
        Assert.Equal(0, harness.Loop.GpuMemory);
        Volatile.Write(ref surface.Memory, 1000);
        harness.Submit(1);
        harness.Loop.WaitIdle();
        Assert.Equal(1000, harness.Loop.GpuMemory);
        // Read only as frames render: a change shows once the next frame is drawn.
        Volatile.Write(ref surface.Memory, 600);
        Assert.Equal(1000, harness.Loop.GpuMemory);
        harness.Submit(2);
        harness.Loop.WaitIdle();
        Assert.Equal(600, harness.Loop.GpuMemory);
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
}
