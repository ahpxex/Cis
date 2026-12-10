using System.Collections.Concurrent;

namespace Cis.Books;

/// <summary>
/// Owns something only one thread may use at a time (a database connection, an open book) and runs work on it one
/// piece at a time, off the UI thread, in the order it was given.
/// </summary>
/// <remarks>
/// <para>
/// Work runs on the worker's own thread, a background thread that lives from the worker's making to its disposing: one
/// thread uses the resource, as the system's SQLite allows a connection (<c>SQLITE_THREADSAFE=2</c>: it may move
/// between threads, but only one may use it at a time) and as a <see cref="Epub.EpubBook"/> needs. Its own thread, not
/// pool threads taking turns, because what work keeps per thread stays with the thread that ran it: text layout keeps
/// its scratch buffers per thread (some 170 KB once grown), so a book laid out on whichever pool thread was free left a
/// set on each, freed only as the pool let those threads go, and how much memory reading took went up and down with
/// the machine's load.
/// </para>
/// <para>
/// The tasks returned complete on that thread, and what waits on them runs elsewhere (awaited from the UI thread, the
/// code after the <c>await</c> runs back on it), never on the worker's thread, which runs only the work given to it.
/// Work that throws faults its task and the next piece runs as usual.
/// </para>
/// </remarks>
public sealed class ExclusiveWorker<T> : IAsyncDisposable
    where T : IDisposable
{
    private readonly T _resource;
    private readonly BlockingCollection<Action> _work = new();
    // Completes once the resource is disposed and the thread is about to end; faulted if disposing failed.
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _lock = new();
    private bool _disposed;

    /// <param name="resource">What the work uses, which the worker owns from now on and disposes with itself.</param>
    public ExclusiveWorker(T resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        _resource = resource;
        new Thread(Work) { IsBackground = true, Name = $"{typeof(T).Name} worker" }.Start();
    }

    /// <summary>Runs <paramref name="work"/> on the resource, after the work given before it.</summary>
    public Task<TResult> Run<TResult>(Func<T, TResult> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var completion = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _work.Add(() =>
            {
                TResult result;
                try
                {
                    result = work(_resource);
                }
                catch (Exception ex)
                {
                    // Whatever the work throws is its task's to tell, as a task run on a scheduler tells it.
                    completion.SetException(ex);
                    return;
                }
                completion.SetResult(result);
            });
        }
        return completion.Task;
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

    /// <summary>
    /// Waits for the work given so far, then disposes the resource on the worker's thread, which then ends; work given
    /// after this throws. A failure to dispose the resource is thrown here.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _work.CompleteAdding();
        }
        await _finished.Task.ConfigureAwait(false);
    }

    private void Work()
    {
        // Each piece of work tells its own failure to its task, so none escapes here.
        foreach (var work in _work.GetConsumingEnumerable()) work();
        _work.Dispose();
        try
        {
            _resource.Dispose();
        }
        catch (Exception ex)
        {
            _finished.SetException(ex);
            return;
        }
        _finished.SetResult();
    }
}
