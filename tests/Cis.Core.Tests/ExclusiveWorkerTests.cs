using Cis.Threading;

namespace Cis.Core.Tests;

public sealed class ExclusiveWorkerTests
{
    private sealed class Resource : IDisposable
    {
        public Thread? DisposedOn { get; private set; }

        public bool ThrowOnDispose { get; init; }

        public void Dispose()
        {
            DisposedOn = Thread.CurrentThread;
            if (ThrowOnDispose) throw new InvalidOperationException("Could not let go.");
        }
    }

    [Fact]
    public async Task Work_runs_on_the_workers_own_thread_which_disposes_the_resource_and_ends()
    {
        var resource = new Resource();
        var worker = new ExclusiveWorker<Resource>(resource);
        var threads = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => worker.Run(_ =>
        {
            Thread.SpinWait(500);
            return Thread.CurrentThread;
        })));

        // One thread, the same every time, which is not a pool thread, so what work keeps per thread is kept once.
        var thread = Assert.Single(threads.Distinct());
        Assert.False(thread.IsThreadPoolThread);
        Assert.True(thread.IsBackground);
        Assert.NotSame(Thread.CurrentThread, thread);

        await worker.DisposeAsync();
        Assert.Same(thread, resource.DisposedOn);
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "The worker's thread did not end once it was disposed.");
        Assert.Throws<ObjectDisposedException>(() => { _ = worker.Run(_ => 0); });
        // Disposing again does nothing.
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task What_waits_on_the_work_runs_off_the_workers_thread()
    {
        var worker = new ExclusiveWorker<Resource>(new Resource());
        var workThread = await worker.Run(_ => Thread.CurrentThread);
        var blocking = new ManualResetEventSlim();
        Thread? continuedOn = null;
        // Without a context to go back to, the code after the await would run where the task completed, if it could.
        var waiting = Task.Run(async () =>
        {
            await worker.Run(_ => 0).ConfigureAwait(false);
            continuedOn = Thread.CurrentThread;
            blocking.Wait(TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        // The worker goes on with what comes next while the code that waited on it is still running.
        Assert.Equal(1, await worker.Run(_ => 1).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        blocking.Set();
        await waiting;
        Assert.NotSame(workThread, continuedOn);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task A_failure_to_dispose_the_resource_is_thrown_from_disposing()
    {
        var worker = new ExclusiveWorker<Resource>(new Resource { ThrowOnDispose = true });
        Assert.Equal(2, await worker.Run(_ => 2));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await worker.DisposeAsync());
        Assert.Equal("Could not let go.", failure.Message);
    }
}
