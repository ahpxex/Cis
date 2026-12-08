using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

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
/// A lost GPU device is handled here: the surface is recreated (Metal if possible, else the CPU fallback) and the
/// frame drawn again in full. Other failures are bugs: the loop stops and reports the exception to the UI thread,
/// which rethrows it.
/// </para>
/// <para>
/// Steady-state frames allocate nothing: the frame waiting for the render thread is kept in fields, and the threads
/// hand it over with a monitor.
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

    // Render thread only, except the surface that last rendered synchronously, which the UI thread shows while idle.
    private IRenderSurface? _surface;
    private IRenderSurface? _scheduled;

    private long _presented;
    private long _skipped;
    private int _deviceLosses;
    private long _gpuMemory;
    private volatile string _renderer = "None";

    /// <param name="createSurface">Creates the renderer, on the render thread; null when none can be created.</param>
    /// <param name="onSkipped">Called on the render thread when a frame could not be shown.</param>
    /// <param name="onFailed">Called on the render thread when the loop stops because of an exception.</param>
    public RenderLoop(Func<IRenderSurface?> createSurface, Action onSkipped, Action<Exception> onFailed, string name)
    {
        _createSurface = createSurface;
        _onSkipped = onSkipped;
        _onFailed = onFailed;
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public long Presented => Interlocked.Read(ref _presented);
    public long Skipped => Interlocked.Read(ref _skipped);
    public int DeviceLosses => Volatile.Read(ref _deviceLosses);

    /// <summary>The GPU memory the surface's device had allocated after the latest frame; see <see cref="ViewStatistics.GpuMemory"/>.</summary>
    public long GpuMemory => Interlocked.Read(ref _gpuMemory);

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
        lock (_lock)
        {
            while ((_pending is not null || _rendering is not null) && !_stopped) Monitor.Wait(_lock);
        }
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
                Scene scene;
                Size size;
                float scale;
                Rect? damage;
                bool synchronous;
                lock (_lock)
                {
                    while (_pending is null && !_stopping) Monitor.Wait(_lock);
                    if (_stopping) break;
                    scene = _rendering = _pending!;
                    _pending = null;
                    (size, scale, damage, synchronous) = (_pendingSize, _pendingScale, _pendingDamage, _pendingSynchronous);
                }

                using (AutoreleasePool.Push()) Render(scene, size, scale, damage, synchronous);

                lock (_lock)
                {
                    _rendering = null;
                    Monitor.PulseAll(_lock);
                }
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
            lock (_lock)
            {
                _stopped = true;
                _rendering = _pending = null;
                Monitor.PulseAll(_lock);
            }
        }
    }

    private void Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (_surface is null)
            {
                _surface = _createSurface() ?? throw new InvalidOperationException("No renderer could be created for the view.");
                _renderer = _surface.Name;
            }
            var result = _surface.Render(scene, size, scale, damage, synchronous);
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
            Interlocked.Exchange(ref _gpuMemory, _surface.GpuMemory);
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
        lock (_lock)
        {
            _stopping = true;
            Monitor.PulseAll(_lock);
        }
        _thread.Join();
    }
}
