using System.Diagnostics;
using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// A view's render thread: the UI thread fills a scene and submits it, the render thread draws it while the UI thread
/// goes on with the next one.
/// </summary>
/// <remarks>
/// <para>
/// Two scenes alternate and at most one frame waits for the render thread, so the UI thread can only be one frame
/// ahead: when both scenes are taken, <see cref="TryGetFreeScene"/> fails and the frame request waits for the next
/// display refresh. Every submitted scene is rendered, none is dropped, so the damage each one reports (relative to the
/// one before) always adds up.
/// </para>
/// <para>
/// A lost GPU device is handled here: the surface is recreated (on the GPU if possible, else the CPU fallback, as the
/// backend's factory decides) and the frame drawn again in full. Other failures are bugs: the loop stops and reports
/// the exception to the UI thread, which rethrows it.
/// </para>
/// <para>
/// Steady-state frames allocate nothing: the frame waiting for the render thread is kept in fields, and the threads
/// hand it over with a monitor.
/// </para>
/// <para>
/// The UI thread waits for the render thread in <see cref="WaitIdle"/> and <see cref="Dispose"/>. By default those are
/// the runtime's own waits, which handle no messages on a thread without a message loop of its own to keep. A backend
/// whose UI thread has to keep answering something while it waits, and must not run anything else meanwhile, gives
/// the wait itself (<c>waitOnUiThread</c>): Windows, whose runtime waits on an STA thread run COM's modal loop, handling
/// paints, other messages and calls into the window procedure in the middle of a frame, and whose UI thread must still
/// answer messages other threads send it (see <c>SentMessageWait</c> there). The loop then waits on events of its own
/// rather than the monitor and the thread's end, which it sets only while such a wait is under way.
/// </para>
/// </remarks>
internal sealed class RenderLoop : IDisposable
{
    /// <summary>How many times in a row the surface may be lost and recreated for one frame before giving up.</summary>
    private const int MaxRecreations = 3;

    private readonly Func<IRenderSurface?> _createSurface;
    private readonly Action _onSkipped;
    private readonly Action<Exception> _onFailed;
    private readonly Thread _thread;
    // A monitor rather than System.Threading.Lock: the threads wait on it for each other.
    private readonly object _lock = new();
    private readonly Scene[] _scenes = [new(), new()];

    // With a wait of the backend's: set when the loop is idle or stopped, while a wait for that is under way (guarded
    // by _lock), and as the render thread exits; released once it exited and no wait uses them (UI thread only).
    private readonly Action<WaitHandle>? _waitOnUiThread;
    private readonly ManualResetEvent? _idle;
    private readonly ManualResetEvent? _exited;
    private int _idleWaiters;
    private int _uiWaits;
    private bool _disposed;
    private bool _released;

    // Guarded by _lock.
    private Scene? _pending;
    private Size _pendingSize;
    private float _pendingScale;
    private Rect? _pendingDamage;
    private bool _pendingSynchronous;
    private Scene? _rendering;
    private bool _stopping;
    private bool _stopped;
    private int _next;
    private readonly List<TaskCompletionSource<CapturedFrame>> _captures = new();

    // Render thread only, except the surface that last rendered synchronously, which the UI thread shows while idle.
    private IRenderSurface? _surface;
    private IRenderSurface? _scheduled;

    // Render thread only: the scale of the last frame drawn.
    private float _scale = 1;

    private long _presented;
    private long _skipped;
    private long _lastRenderTicks;
    private int _deviceLosses;

    // What the surface reported of its memory after the latest frame, together: written by the render thread, read by
    // the UI thread, guarded by _lock.
    private long _gpuMemory;
    private RendererCaches _caches;
    private volatile string _renderer = "None";

    /// <param name="createSurface">Creates the renderer, on the render thread; null when none can be created.</param>
    /// <param name="onSkipped">Called on the render thread when a frame could not be shown.</param>
    /// <param name="onFailed">Called on the render thread when the loop stops because of an exception.</param>
    /// <param name="waitOnUiThread">
    /// Waits on the UI thread until the handle is signaled, doing meanwhile only what the backend's UI thread must (see
    /// the remarks); null for the runtime's own waits.
    /// </param>
    public RenderLoop(Func<IRenderSurface?> createSurface, Action onSkipped, Action<Exception> onFailed, string name, Action<WaitHandle>? waitOnUiThread = null)
    {
        _createSurface = createSurface;
        _onSkipped = onSkipped;
        _onFailed = onFailed;
        if (waitOnUiThread is not null)
        {
            _waitOnUiThread = waitOnUiThread;
            _idle = new ManualResetEvent(false);
            _exited = new ManualResetEvent(false);
        }
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public long Presented => Interlocked.Read(ref _presented);

    /// <summary>How long the surface took to draw and show the latest frame, on the render thread (the window tests report it).</summary>
    public TimeSpan LastRenderTime => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _lastRenderTicks));
    public long Skipped => Interlocked.Read(ref _skipped);
    public int DeviceLosses => Volatile.Read(ref _deviceLosses);

    /// <summary>The GPU memory the surface's device had allocated after the latest frame; see <see cref="ViewStatistics.GpuMemory"/>.</summary>
    public long GpuMemory => Memory.GpuMemory;

    /// <summary>
    /// The GPU memory the surface's device had allocated and what its renderer's caches held, after the latest frame
    /// (see <see cref="ViewStatistics.GpuMemory"/> and <see cref="ViewStatistics.Caches"/>): taken together on the render
    /// thread, so the caches' GPU bytes are part of that GPU memory. Published before the frame counts as presented or
    /// skipped, so once it does, this reports it.
    /// </summary>
    public (long GpuMemory, RendererCaches Caches) Memory
    {
        get
        {
            lock (_lock) return (_gpuMemory, _caches);
        }
    }

    /// <summary>The name of the surface drawing now ("None" before the first frame).</summary>
    public string Renderer => _renderer;

    /// <summary>A scene the UI thread may fill, or false while the render thread holds both.</summary>
    public bool TryGetFreeScene(out Scene scene)
    {
        lock (_lock)
        {
            if (_pending is not null || _stopped)
            {
                scene = null!;
                return false;
            }
            scene = _scenes[_next];
            if (ReferenceEquals(scene, _rendering)) scene = _scenes[_next ^= 1];
            return true;
        }
    }

    /// <summary>Hands a filled scene from <see cref="TryGetFreeScene"/> to the render thread.</summary>
    public void Submit(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        lock (_lock)
        {
            if (_stopped) return;
            if (_pending is not null || ReferenceEquals(scene, _rendering) || !ReferenceEquals(scene, _scenes[_next]))
                throw new InvalidOperationException("Submit the scene returned by TryGetFreeScene, once.");
            _pending = scene;
            _pendingSize = size;
            _pendingScale = scale;
            _pendingDamage = damage;
            _pendingSynchronous = synchronous;
            _next ^= 1;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Waits until every submitted frame is rendered (or the loop stopped).</summary>
    public void WaitIdle()
    {
        if (_idle is null)
        {
            lock (_lock)
            {
                while (!IsIdle) Monitor.Wait(_lock);
            }
            return;
        }
        lock (_lock)
        {
            if (IsIdle) return;
            _idleWaiters++;
        }
        try
        {
            while (true)
            {
                // Reset only while not idle, and set by the render thread as it becomes idle, both under the lock: no
                // wake is lost. A wait nested in this one (from what the backend handles meanwhile) does the same.
                lock (_lock)
                {
                    if (IsIdle) return;
                    _idle.Reset();
                }
                WaitOnUiThread(_idle);
            }
        }
        finally
        {
            lock (_lock) _idleWaiters--;
        }
    }

    /// <summary>Every submitted frame is rendered, or the loop stopped. Under <see cref="_lock"/>.</summary>
    private bool IsIdle => (_pending is null && _rendering is null) || _stopped;

    /// <summary>
    /// Captures the frame drawn last, once every frame submitted before is drawn. Completes on the captured
    /// synchronization context of the awaiting code (the UI thread's), never on the render thread.
    /// </summary>
    public Task<CapturedFrame> CaptureAsync()
    {
        var request = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_stopped)
            {
                request.SetException(new InvalidOperationException("The window closed before its frame was captured."));
                return request.Task;
            }
            _captures.Add(request);
            Monitor.PulseAll(_lock);
        }
        return request.Task;
    }

    /// <summary>Shows the last synchronous frame. Call on the UI thread after <see cref="WaitIdle"/>.</summary>
    public void ShowScheduled() => _scheduled?.ShowScheduled();

    /// <summary>
    /// Waits until the last frame's presentation is scheduled with the display. Call on the UI thread after
    /// <see cref="WaitIdle"/>.
    /// </summary>
    public void WaitUntilScheduled()
    {
        IRenderSurface? surface;
        lock (_lock) surface = _stopped ? null : _surface;
        surface?.WaitUntilScheduled();
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                Scene? scene = null;
                Size size;
                float scale;
                Rect? damage;
                bool synchronous;
                lock (_lock)
                {
                    while (_pending is null && _captures.Count == 0 && !_stopping) Monitor.Wait(_lock);
                    if (_stopping) break;
                    if (_pending is not null)
                    {
                        scene = _rendering = _pending;
                        _pending = null;
                    }
                    (size, scale, damage, synchronous) = (_pendingSize, _pendingScale, _pendingDamage, _pendingSynchronous);
                }

                if (scene is not null)
                {
                    Render(scene, size, scale, damage, synchronous);
                    lock (_lock)
                    {
                        _rendering = null;
                        Monitor.PulseAll(_lock);
                        if (_idleWaiters > 0 && IsIdle) _idle!.Set();
                    }
                }
                ServeCaptures();
            }
        }
        catch (Exception ex)
        {
            _onFailed(ex);
        }
        finally
        {
            try
            {
                _surface?.Dispose();
            }
            catch (Exception ex)
            {
                _onFailed(ex);
            }
            _surface = _scheduled = null;
            TaskCompletionSource<CapturedFrame>[] captures;
            lock (_lock)
            {
                _stopped = true;
                _rendering = _pending = null;
                captures = [.. _captures];
                _captures.Clear();
                Monitor.PulseAll(_lock);
                _idle?.Set();
            }
            foreach (var capture in captures) capture.TrySetException(new InvalidOperationException("The window closed before its frame was captured."));
            // The thread's last word: the UI thread may release the events once it heard it.
            _exited?.Set();
        }
    }

    /// <summary>
    /// Answers the captures asked for, with the frame drawn last; those asked for after a frame that is still to be
    /// drawn wait for it.
    /// </summary>
    private void ServeCaptures()
    {
        TaskCompletionSource<CapturedFrame>[] requests;
        lock (_lock)
        {
            if (_captures.Count == 0 || _pending is not null) return;
            requests = [.. _captures];
            _captures.Clear();
        }
        CapturedFrame? frame = null;
        Exception? failure = null;
        try
        {
            frame = _surface?.Capture(_scale);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        foreach (var request in requests)
        {
            if (frame is not null) request.TrySetResult(frame);
            else request.TrySetException(failure ?? new InvalidOperationException("The renderer has no frame to capture: none was drawn, or its GPU device was lost."));
        }
    }

    private void Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        _scale = scale;
        for (var attempt = 0; ; attempt++)
        {
            if (_surface is null)
            {
                _surface = _createSurface() ?? throw new InvalidOperationException("No renderer could be created for the view.");
                _renderer = _surface.Name;
            }
            var started = Stopwatch.GetTimestamp();
            var result = _surface.Render(scene, size, scale, damage, synchronous);
            Interlocked.Exchange(ref _lastRenderTicks, Stopwatch.GetTimestamp() - started);
            if (result == RenderResult.DeviceLost)
            {
                // A new surface starts empty: draw the whole frame on it.
                Interlocked.Increment(ref _deviceLosses);
                _surface.Dispose();
                _surface = _scheduled = null;
                damage = null;
                if (attempt == MaxRecreations) throw new InvalidOperationException("The GPU device was lost repeatedly while rendering one frame.");
                continue;
            }
            if (synchronous) _scheduled = _surface;
            var (gpuMemory, caches) = (_surface.GpuMemory, _surface.Caches);
            lock (_lock)
            {
                _gpuMemory = gpuMemory;
                _caches = caches;
            }
            if (result == RenderResult.Presented)
            {
                Interlocked.Increment(ref _presented);
                return;
            }
            Interlocked.Increment(ref _skipped);
            _onSkipped();
            return;
        }
    }

    /// <summary>Stops the render thread after the frame it is drawing, and waits for it; the surface is disposed on it.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        lock (_lock)
        {
            _stopping = true;
            Monitor.PulseAll(_lock);
        }
        if (_exited is null)
        {
            _thread.Join();
            return;
        }
        // Past its last word the thread only returns: waiting for that (with the runtime's join) would be a wait of
        // the runtime's again.
        WaitOnUiThread(_exited);
        _disposed = true;
        ReleaseUnusedEvents();
    }

    /// <summary>
    /// Waits with the backend's wait. What it handles meanwhile may wait here again, or stop the loop: the events stay
    /// until the outermost wait returned.
    /// </summary>
    private void WaitOnUiThread(WaitHandle signaled)
    {
        _uiWaits++;
        try
        {
            _waitOnUiThread!(signaled);
        }
        finally
        {
            _uiWaits--;
            ReleaseUnusedEvents();
        }
    }

    private void ReleaseUnusedEvents()
    {
        if (!_disposed || _uiWaits > 0 || _released) return;
        _released = true;
        _idle!.Dispose();
        _exited!.Dispose();
    }
}
