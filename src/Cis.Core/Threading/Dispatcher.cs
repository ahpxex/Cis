using System.Collections.Concurrent;

namespace Cis.Threading;

/// <summary>
/// The work queue of a UI thread. Any thread may post work; it runs on the owning thread when the
/// platform event loop drains the queue. The platform supplies a wake-up callback so a post from
/// a background thread interrupts a sleeping event loop.
/// </summary>
public sealed class Dispatcher
{
    private static Dispatcher? s_ui;

    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly Action _wakeUp;
    private int _wakePending;
    private volatile bool _shutDown;

    public Dispatcher(Action wakeUp)
    {
        ArgumentNullException.ThrowIfNull(wakeUp);
        _wakeUp = wakeUp;
        Thread = Thread.CurrentThread;
    }

    /// <summary>The dispatcher of the application's UI thread, set by the platform when the app starts.</summary>
    public static Dispatcher UIThread => s_ui ?? throw new InvalidOperationException("The UI dispatcher has not been initialized.");

    public static bool IsInitialized => s_ui is not null;

    public Thread Thread { get; }

    /// <summary>Raised when a posted callback throws. Unhandled exceptions are rethrown if no handler marks them handled.</summary>
    public event EventHandler<DispatcherExceptionEventArgs>? UnhandledException;

    /// <summary>Installs <paramref name="dispatcher"/> as <see cref="UIThread"/> and as the thread's synchronization context.</summary>
    public static void InitializeUIThread(Dispatcher dispatcher)
    {
        if (dispatcher.Thread != Thread.CurrentThread)
            throw new InvalidOperationException("The UI dispatcher must be initialized on its own thread.");
        s_ui = dispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
    }

    /// <summary>Clears <see cref="UIThread"/>; used when an application shuts down (and between tests).</summary>
    public static void ResetUIThread()
    {
        s_ui = null;
        SynchronizationContext.SetSynchronizationContext(null);
    }

    public bool CheckAccess() => Thread.CurrentThread == Thread;

    public void VerifyAccess()
    {
        if (!CheckAccess())
            throw new InvalidOperationException("This operation must run on the UI thread. Use Dispatcher.Post to marshal it.");
    }

    /// <summary>
    /// Whether <see cref="Shutdown"/> was called: posted work no longer runs.
    /// </summary>
    public bool HasShutDown => _shutDown;

    /// <summary>
    /// Stops running posted work, for good: a <see cref="RunPending"/> in progress stops after the callback running
    /// now, and later ones run nothing, so what is queued, or posted from now on, never runs (a post still wakes the
    /// event loop). The platform calls it when the application failed, from the moment it did (see
    /// <c>IApplication.OnUnhandledException</c>). Callable from any thread.
    /// </summary>
    public void Shutdown() => _shutDown = true;

    /// <summary>Queues <paramref name="action"/> to run on the dispatcher thread.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _queue.Enqueue(action);
        if (Interlocked.Exchange(ref _wakePending, 1) == 0) _wakeUp();
    }

    /// <summary>Runs <paramref name="func"/> on the dispatcher thread and completes with its result.</summary>
    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task InvokeAsync(Action action) => InvokeAsync<bool>(() =>
    {
        action();
        return true;
    });

    /// <summary>Runs <paramref name="action"/> once after <paramref name="delay"/> on the dispatcher thread.</summary>
    public IDisposable PostDelayed(TimeSpan delay, Action action) => new DispatcherTimer(this, delay, null, action);

    /// <summary>Runs <paramref name="action"/> every <paramref name="interval"/> on the dispatcher thread until disposed.</summary>
    public IDisposable StartTimer(TimeSpan interval, Action action) => new DispatcherTimer(this, interval, interval, action);

    /// <summary>
    /// Drains the queue, up to what was queued when it started; nothing once <see cref="Shutdown"/> was called. Called
    /// by the platform event loop on the dispatcher thread.
    /// </summary>
    /// <returns>The number of callbacks executed.</returns>
    public int RunPending()
    {
        VerifyAccess();
        Volatile.Write(ref _wakePending, 0);
        var count = 0;
        // Bound the drain to what is queued now so callbacks that re-post cannot starve the event loop.
        var budget = _queue.Count;
        while (count < budget && !_shutDown && _queue.TryDequeue(out var action))
        {
            count++;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                var args = new DispatcherExceptionEventArgs(ex);
                UnhandledException?.Invoke(this, args);
                if (!args.Handled) throw;
            }
        }
        if (!_shutDown && !_queue.IsEmpty && Interlocked.Exchange(ref _wakePending, 1) == 0) _wakeUp();
        return count;
    }

    public bool HasPending => !_queue.IsEmpty;

    private sealed class DispatcherTimer : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action _action;
        private readonly bool _repeat;
        private Timer? _timer;
        private volatile bool _disposed;

        public DispatcherTimer(Dispatcher dispatcher, TimeSpan due, TimeSpan? period, Action action)
        {
            _dispatcher = dispatcher;
            _action = action;
            _repeat = period.HasValue;
            _timer = new Timer(_ => _dispatcher.Post(Fire), null, due, period ?? Timeout.InfiniteTimeSpan);
        }

        private void Fire()
        {
            if (_disposed) return;
            if (!_repeat) Dispose();
            _action();
        }

        public void Dispose()
        {
            _disposed = true;
            Interlocked.Exchange(ref _timer, null)?.Dispose();
        }
    }
}

public sealed class DispatcherExceptionEventArgs(Exception exception) : EventArgs
{
    public Exception Exception { get; } = exception;
    public bool Handled { get; set; }
}
