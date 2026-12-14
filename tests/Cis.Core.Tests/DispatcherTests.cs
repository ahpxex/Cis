using Cis.Testing;
using Cis.Threading;

namespace Cis.Core.Tests;

public class DispatcherTests
{
    [Fact]
    public void Post_from_background_thread_wakes_and_runs_on_owner_thread()
    {
        var wakes = 0;
        var d = new Dispatcher(() => Interlocked.Increment(ref wakes));
        int? ranOn = null;
        var poster = new Thread(() => d.Post(() => ranOn = Environment.CurrentManagedThreadId));
        poster.Start();
        poster.Join();
        Assert.Equal(1, wakes);
        Assert.Null(ranOn);
        Assert.Equal(1, d.RunPending());
        Assert.Equal(Environment.CurrentManagedThreadId, ranOn);
    }

    [Fact]
    public void A_callback_running_a_nested_loop_finds_the_work_queued_behind_it_runnable()
    {
        // The loop is the test: a wake is what makes it call RunPending; a nested loop (a modal alert's) runs inside the
        // first callback, and must be woken for the second, posted before the drain began.
        var wakes = 0;
        var d = new Dispatcher(() => wakes++);
        var ran = new List<string>();
        d.Post(() =>
        {
            ran.Add("modal");
            Assert.Equal(2, wakes);
            Assert.Equal(1, d.RunPending());
            ran.Add("modal ended");
        });
        d.Post(() => ran.Add("pressed"));
        Assert.Equal(1, wakes);
        Assert.Equal(1, d.RunPending());
        Assert.Equal(["modal", "pressed", "modal ended"], ran);

        // A callback with nothing behind it wakes nothing.
        d.Post(() => ran.Add("alone"));
        Assert.Equal(3, wakes);
        d.RunPending();
        Assert.Equal(3, wakes);
    }

    [Fact]
    public void Reposting_callbacks_do_not_starve_the_loop()
    {
        var d = new Dispatcher(() => { });
        void Again() => d.Post(Again);
        d.Post(Again);
        Assert.Equal(1, d.RunPending());
        Assert.True(d.HasPending);
    }

    [Fact]
    public void Unhandled_exception_can_be_handled()
    {
        var d = new Dispatcher(() => { });
        d.UnhandledException += (_, e) => e.Handled = true;
        d.Post(() => throw new InvalidOperationException("boom"));
        var ranAfter = false;
        d.Post(() => ranAfter = true);
        d.RunPending();
        Assert.True(ranAfter);
    }

    [Fact]
    public void Shutting_down_stops_a_drain_after_the_callback_running_now()
    {
        var d = new Dispatcher(() => { });
        var ran = new List<string>();
        d.Post(() =>
        {
            ran.Add("first");
            // As a render thread does when the app fails, while the UI thread is busy with posted work.
            var other = new Thread(d.Shutdown);
            other.Start();
            other.Join();
        });
        d.Post(() => ran.Add("second"));

        Assert.Equal(1, d.RunPending());
        Assert.True(d.HasShutDown);
        Assert.Equal(["first"], ran);
    }

    [Fact]
    public void Work_posted_after_shutting_down_wakes_the_loop_but_never_runs()
    {
        var wakes = 0;
        var d = new Dispatcher(() => Interlocked.Increment(ref wakes));
        d.Shutdown();
        var ran = false;
        d.Post(() => ran = true);

        Assert.Equal(1, wakes);
        Assert.Equal(0, d.RunPending());
        Assert.False(ran);
        // Nothing to come back for: the drain doesn't wake the loop again for what stays queued.
        Assert.Equal(1, wakes);
    }

    [Fact]
    public void A_timer_started_again_runs_once_for_the_delay_last_given()
    {
        var clock = new ManualClock();
        var d = new Dispatcher(() => { }, clock);
        var runs = new List<TimeSpan>();
        using var timer = d.CreateTimer(() => runs.Add(clock.Now));
        Assert.False(timer.IsScheduled);

        timer.Start(TimeSpan.FromMilliseconds(100));
        clock.Advance(TimeSpan.FromMilliseconds(60));
        timer.Start(TimeSpan.FromMilliseconds(100));
        Assert.True(timer.IsScheduled);
        clock.Advance(TimeSpan.FromMilliseconds(60));
        d.RunPending();
        Assert.Empty(runs);
        clock.Advance(TimeSpan.FromMilliseconds(40));
        d.RunPending();
        Assert.Equal([TimeSpan.FromMilliseconds(160)], runs);
        Assert.False(timer.IsScheduled);

        // Done, it waits to be started again.
        clock.Advance(TimeSpan.FromSeconds(1));
        d.RunPending();
        Assert.Single(runs);
    }

    [Fact]
    public void A_firing_already_posted_does_not_run_the_action_once_the_timer_is_started_again_or_stopped()
    {
        var clock = new ManualClock();
        var d = new Dispatcher(() => { }, clock);
        var runs = 0;
        using var timer = d.CreateTimer(() => runs++);

        // Fallen due and posted, then started again before the dispatcher runs it: it waits for the new delay.
        timer.Start(TimeSpan.FromMilliseconds(100));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(d.HasPending);
        timer.Start(TimeSpan.FromMilliseconds(100));
        d.RunPending();
        Assert.Equal(0, runs);
        clock.Advance(TimeSpan.FromMilliseconds(99));
        d.RunPending();
        Assert.Equal(0, runs);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        d.RunPending();
        Assert.Equal(1, runs);

        // Fallen due and posted, then stopped: it never runs.
        timer.Start(TimeSpan.FromMilliseconds(100));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(d.HasPending);
        timer.Stop();
        d.RunPending();
        clock.Advance(TimeSpan.FromSeconds(1));
        d.RunPending();
        Assert.Equal(1, runs);
        Assert.False(timer.IsScheduled);

        // Disposed with a firing posted: it never runs, and can't be started.
        timer.Start(TimeSpan.Zero);
        clock.Advance(TimeSpan.Zero);
        Assert.True(d.HasPending);
        timer.Dispose();
        d.RunPending();
        Assert.Equal(1, runs);
        _ = Assert.Throws<ObjectDisposedException>(() => timer.Start(TimeSpan.Zero));
    }

    [Fact]
    public void A_timer_whose_clock_fires_early_runs_its_action_when_the_delay_has_passed()
    {
        var clock = new ManualClock();
        var d = new Dispatcher(() => { }, clock);
        var runs = new List<TimeSpan>();
        using var timer = d.CreateTimer(() => runs.Add(clock.Now));
        timer.Start(TimeSpan.FromMilliseconds(100));
        clock.Advance(TimeSpan.FromMilliseconds(40));
        clock.FireEarly();
        d.RunPending();
        Assert.Empty(runs);
        Assert.True(timer.IsScheduled);
        clock.Advance(TimeSpan.FromMilliseconds(60));
        d.RunPending();
        Assert.Equal([TimeSpan.FromMilliseconds(100)], runs);
    }

    [Fact]
    public void Starting_a_timer_again_and_again_allocates_nothing()
    {
        var clock = new ManualClock();
        var d = new Dispatcher(() => { }, clock);
        var runs = 0;
        using var timer = d.CreateTimer(() => runs++);
        void Settle()
        {
            for (var i = 0; i < 10; i++)
            {
                timer.Start(TimeSpan.FromMilliseconds(100));
                clock.Advance(TimeSpan.FromMilliseconds(30));
                d.RunPending();
            }
            clock.Advance(TimeSpan.FromMilliseconds(100));
            d.RunPending();
        }
        Settle();
        Assert.Equal(1, runs);
        Assert.Equal(0, Allocations.Measure(Settle));
    }
}
