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
}
