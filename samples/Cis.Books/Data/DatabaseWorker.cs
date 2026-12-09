namespace Cis.Books.Data;

/// <summary>
/// Owns a <see cref="SqliteConnection"/> and runs work on it one piece at a time, off the UI thread, in the order it
/// was given.
/// </summary>
/// <remarks>
/// Work runs on pool threads, never two at once, which is what the system's SQLite allows a connection
/// (<c>SQLITE_THREADSAFE=2</c>: it may move between threads, but only one may use it at a time). The tasks
/// returned complete on a pool thread too; awaited from the UI thread, the code after the <c>await</c> runs back on
/// it. Work that throws faults its task and the next piece runs as usual.
/// </remarks>
public sealed class DatabaseWorker : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TaskScheduler _scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private Task _last = Task.CompletedTask;
    private bool _disposed;

    /// <param name="connection">The connection, which the worker owns from now on and disposes with itself.</param>
    public DatabaseWorker(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <summary>Runs <paramref name="work"/> on the connection, after the work given before it.</summary>
    public Task<T> Run<T>(Func<SqliteConnection, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var task = Task.Factory.StartNew(() => work(_connection), CancellationToken.None,
            TaskCreationOptions.DenyChildAttach, _scheduler);
        _last = task;
        return task;
    }

    public Task Run(Action<SqliteConnection> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Run(connection =>
        {
            work(connection);
            return true;
        });
    }

    /// <summary>Waits for the work given so far, then closes the connection; work given after this throws.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await _last.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The work's own caller hears of its failure; closing goes ahead regardless.
        }
        await Task.Factory.StartNew(_connection.Dispose, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler)
            .ConfigureAwait(false);
    }
}
