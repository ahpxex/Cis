using Cis.Threading;

namespace Cis.Core.Tests;

public class DispatcherTests
{
    [Fact]
    public void Post_from_background_thread_wakes_and_runs_on_owner_thread()
    {
        int wakes = 0;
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
        bool ranAfter = false;
        d.Post(() => ranAfter = true);
        d.RunPending();
        Assert.True(ranAfter);
    }
}
