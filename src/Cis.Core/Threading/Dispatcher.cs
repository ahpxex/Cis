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
    private readonly TimeProvider _time;
    private int _wakePending;
    private volatile bool _shutDown;

    /// <param name="wakeUp">Wakes the event loop that drains the queue; called from any thread.</param>
    /// <param name="time">
    /// The clock the dispatcher's timers run on: the system's by default, one a test moves by hand on a test platform.
    /// </param>
    public Dispatcher(Action wakeUp, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(wakeUp);
        _wakeUp = wakeUp;
        _time = time ?? TimeProvider.System;
        Thread = Thread.CurrentThread;
    }

    /// <summary>
    /// The dispatcher of the process's UI thread, set by a platform that runs an event loop on it (a real one, while
    /// it runs). Code that has a window or an application uses theirs instead (<c>Window.Dispatcher</c>,
    /// <c>IPlatform.Dispatcher</c>), which a test platform gives each instance of its own.
    /// </summary>
    public static Dispatcher UIThread => s_ui ?? throw new InvalidOperationException("The UI dispatcher has not been initialized.");

    public static bool IsInitialized => s_ui is not null;

    public Thread Thread { get; }

    /// <summary>
    /// The clock the dispatcher's timers run on, and the one to read the time from where code on this thread needs it
    /// in step with them (what day it is, how long since something): the system's, or a test platform's.
    /// </summary>
    public TimeProvider Time => _time;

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
    /// <c>IApplication.OnUnhandledException</c>), and as the application exits (<c>IApplication.OnExiting</c>).
    /// Callable from any thread.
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
    public IDisposable PostDelayed(TimeSpan delay, Action action)
    {
        var timer = CreateTimer(action);
        timer.Start(delay);
        return timer;
    }

    /// <summary>
    /// A timer that runs <paramref name="action"/> on the dispatcher thread each time it is started and falls due; it
    /// starts stopped. Started again, it keeps its objects, so code that sets a delay again and again (a save that waits
    /// for typing or reading to settle) allocates nothing doing so.
    /// </summary>
    public DispatcherTimer CreateTimer(Action action) => new(this, action);

    /// <summary>
    /// Once <paramref name="work"/> (already started, off this thread) is done, runs <paramref name="apply"/> with its
    /// result here, in a posted callback. The task returned completes inside that callback (with what
    /// <paramref name="apply"/> gives, or with the failure of either), so it is always this thread that sees it
    /// complete: code awaiting it here carries on at once, and a test pumping the dispatcher sees it done as soon as the
    /// callback has run. A service whose work runs elsewhere (a database connection's thread, the network) returns tasks
    /// like this, so whatever the app does with the result, state included, happens on the UI thread. Once the
    /// dispatcher has shut down (the app ended), the task never completes, though the work itself does.
    /// </summary>
    public Task<T> Complete<TResult, T>(Task<TResult> work, Func<TResult, T> apply)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(apply);
        var done = new TaskCompletionSource<T>();
        _ = work.ContinueWith(finished => Post(() =>
        {
            try
            {
                done.SetResult(apply(finished.GetAwaiter().GetResult()));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return done.Task;
    }

    /// <summary>As the other overload, with the work's result as it is.</summary>
    public Task<TResult> Complete<TResult>(Task<TResult> work) => Complete(work, static result => result);

    /// <summary>As the other overloads, for work without a result.</summary>
    public Task Complete(Task work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Complete(Done(work));

        static async Task<bool> Done(Task work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>
    /// Lets a task nobody waits on fail loudly: a failure it doesn't handle itself is a bug, so it is thrown here, where
    /// the app's failures go (through <see cref="UnhandledException"/>), not dropped with the task. A task cancelled
    /// counts as handled: it was stopped on purpose. Returns the task.
    /// </summary>
    public T Observe<T>(T task)
        where T : Task
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsCompletedSuccessfully) return task;
        _ = task.ContinueWith(static (failed, state) => ((Dispatcher)state!).Post(() => failed.GetAwaiter().GetResult()), this, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }


    /// <summary>Runs <paramref name="action"/> every <paramref name="interval"/> on the dispatcher thread until disposed.</summary>
    public IDisposable StartTimer(TimeSpan interval, Action action) => new RepeatingTimer(this, interval, action);

    /// <summary>
    /// Drains the queue, up to what was queued when it started; nothing once <see cref="Shutdown"/> was called. Called
    /// by the platform event loop on the dispatcher thread.
    /// </summary>
    /// <returns>The number of callbacks executed.</returns>
    public int RunPending()
    {
        VerifyAccess();
        // A full fence, not a plain (release) write: the flag has to be cleared before the queue is read. Otherwise the
        // write could be seen after this reads an empty queue, while a post in between still sees the flag set and
        // doesn't wake the loop, leaving its work queued until something else does.
        Interlocked.Exchange(ref _wakePending, 0);
        var count = 0;
        // Bound the drain to what is queued now so callbacks that re-post cannot starve the event loop.
        var budget = _queue.Count;
        while (count < budget && !_shutDown && _queue.TryDequeue(out var action))
        {
            count++;
            // A callback may run a nested event loop (a modal alert's) and return only once it ends: the work queued
            // behind it has to run in that loop, which only does once woken. One wake for the drain is enough; the
            // loop calls this again after, finding at most what came meanwhile.
            if (!_queue.IsEmpty && Interlocked.Exchange(ref _wakePending, 1) == 0) _wakeUp();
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

    /// <summary>
    /// A timer on the dispatcher's clock that runs its action every interval on the dispatcher thread, posted when due.
    /// </summary>
    private sealed class RepeatingTimer : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action _action;
        private readonly Action _fire;
        private ITimer? _timer;
        private volatile bool _disposed;

        public RepeatingTimer(Dispatcher dispatcher, TimeSpan interval, Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            _dispatcher = dispatcher;
            _action = action;
            _fire = Fire;
            _timer = dispatcher._time.CreateTimer(static state => ((RepeatingTimer)state!).Elapsed(), this, interval, interval);
        }

        private void Elapsed()
        {
            if (!_disposed) _dispatcher.Post(_fire);
        }

        private void Fire()
        {
            if (!_disposed) _action();
        }

        public void Dispose()
        {
            _disposed = true;
            Interlocked.Exchange(ref _timer, null)?.Dispose();
        }
    }
}

/// <summary>
/// A one-shot timer on a dispatcher's clock (<see cref="Dispatcher.CreateTimer"/>): once started, its action runs on the
/// dispatcher thread when it falls due, posted then; started again before that, the new delay replaces the old one.
/// Its methods may be called from any thread.
/// </summary>
/// <remarks>
/// It keeps one timer of the clock and changes it, so starting it again allocates nothing. A firing the clock already
/// posted when the timer is started again or stopped doesn't run the action: the action runs only for the delay last
/// given, once it has passed by the dispatcher's clock, so a firing that arrives early sets the clock's timer for the
/// rest of it.
/// </remarks>
public sealed class DispatcherTimer : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _action;
    private readonly Action _fire;
    private readonly Lock _lock = new();
    private ITimer? _timer;
    private long _startedAt;
    private TimeSpan _delay;
    private bool _scheduled;
    private bool _disposed;

    internal DispatcherTimer(Dispatcher dispatcher, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _dispatcher = dispatcher;
        _action = action;
        _fire = Fire;
    }

    /// <summary>Whether it was started and hasn't run its action since, nor been stopped.</summary>
    public bool IsScheduled
    {
        get
        {
            lock (_lock) return _scheduled;
        }
    }

    /// <summary>Runs the action once <paramref name="delay"/> has passed from now, instead of when it was due before.</summary>
    public void Start(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _scheduled = true;
            _startedAt = _dispatcher.Time.GetTimestamp();
            _delay = delay;
            if (_timer is null)
                _timer = _dispatcher.Time.CreateTimer(static state => ((DispatcherTimer)state!).Elapsed(), this, delay, Timeout.InfiniteTimeSpan);
            else _ = _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops it from running the action until it is started again.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _scheduled = false;
            _ = _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void Elapsed()
    {
        bool scheduled;
        lock (_lock) scheduled = _scheduled;
        if (scheduled) _dispatcher.Post(_fire);
    }

    private void Fire()
    {
        lock (_lock)
        {
            if (!_scheduled) return;
            var left = _delay - _dispatcher.Time.GetElapsedTime(_startedAt);
            if (left > TimeSpan.Zero)
            {
                // Posted for an earlier start, or early by the clock: the action waits for the delay last given.
                _ = _timer!.Change(left, Timeout.InfiniteTimeSpan);
                return;
            }
            _scheduled = false;
        }
        _action();
    }

    /// <summary>Stops it for good: it never runs the action again, and starting it throws.</summary>
    public void Dispose()
    {
        ITimer? timer;
        lock (_lock)
        {
            _disposed = true;
            _scheduled = false;
            timer = _timer;
            _timer = null;
        }
        timer?.Dispose();
    }
}

public sealed class DispatcherExceptionEventArgs(Exception exception) : EventArgs
{
    public Exception Exception { get; } = exception;
    public bool Handled { get; set; }
}
