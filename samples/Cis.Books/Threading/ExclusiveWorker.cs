namespace Cis.Books;

/// <summary>
/// Owns something only one thread may use at a time (a database connection, an open book) and runs work on it one
/// piece at a time, off the UI thread, in the order it was given.
/// </summary>
/// <remarks>
/// Work runs on pool threads, never two at once: what the system's SQLite allows a connection
/// (<c>SQLITE_THREADSAFE=2</c>: it may move between threads, but only one may use it at a time), and what a
/// <see cref="Epub.EpubBook"/> needs. The tasks returned complete on a pool thread too; awaited from the UI thread, the
/// code after the <c>await</c> runs back on it. Work that throws faults its task and the next piece runs as usual.
/// </remarks>
public sealed class ExclusiveWorker<T> : IAsyncDisposable
    where T : IDisposable
{
    private readonly T _resource;
    private readonly TaskScheduler _scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private readonly Lock _lock = new();
    private Task _last = Task.CompletedTask;
    private bool _disposed;

    /// <param name="resource">What the work uses, which the worker owns from now on and disposes with itself.</param>
    public ExclusiveWorker(T resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        _resource = resource;
    }

    /// <summary>Runs <paramref name="work"/> on the resource, after the work given before it.</summary>
    public Task<TResult> Run<TResult>(Func<T, TResult> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var task = Task.Factory.StartNew(() => work(_resource), CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler);
            _last = task;
            return task;
        }
    }

    public Task Run(Action<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Run(resource =>
        {
            work(resource);
            return true;
        });
    }

    /// <summary>Waits for the work given so far, then disposes the resource; work given after this throws.</summary>
    public async ValueTask DisposeAsync()
    {
        Task last;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            last = _last;
        }
        try
        {
            await last.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The work's own caller hears of its failure; disposing goes ahead regardless.
        }
        await Task.Factory.StartNew(_resource.Dispose, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler)
            .ConfigureAwait(false);
    }
}
