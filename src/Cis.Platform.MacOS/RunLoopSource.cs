using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A CFRunLoop source that runs a callback on a run loop's thread when signaled from any thread: how posts to the UI
/// <see cref="Threading.Dispatcher"/> wake the main run loop. It is scheduled in the common modes, so posted work also
/// runs while AppKit tracks a live resize, a menu or a modal dialog.
/// </summary>
internal sealed unsafe class RunLoopSource : IDisposable
{
    private readonly nint _runLoop;
    private readonly nint _source;
    private readonly Action _perform;
    private readonly Action<Exception> _onFailed;
    private readonly Lock _lock = new();
    private GCHandle _self;
    private bool _disposed;

    /// <param name="perform">Runs on the run loop's thread after one or more <see cref="Signal"/> calls.</param>
    /// <param name="onFailed">Receives an exception thrown by <paramref name="perform"/>; it must not cross into native code.</param>
    public RunLoopSource(nint runLoop, Action perform, Action<Exception> onFailed)
    {
        _runLoop = CoreFoundation.CFRetain(runLoop);
        _perform = perform;
        _onFailed = onFailed;
        _self = GCHandle.Alloc(this);
        var context = new CoreFoundation.CFRunLoopSourceContext { Info = GCHandle.ToIntPtr(_self), Perform = &Perform };
        _source = CoreFoundation.CFRunLoopSourceCreate(0, 0, &context);
        CoreFoundation.CFRunLoopAddSource(_runLoop, _source, CoreFoundation.CommonModes);
    }

    /// <summary>
    /// Marks the source ready and wakes the run loop. Thread-safe, and harmless once disposed: work posted to a
    /// dispatcher after its event loop ended (a timer, an <c>await</c> continuation) must not touch the released source.
    /// </summary>
    public void Signal()
    {
        lock (_lock)
        {
            if (_disposed) return;
            CoreFoundation.CFRunLoopSourceSignal(_source);
            CoreFoundation.CFRunLoopWakeUp(_runLoop);
        }
    }

    [UnmanagedCallersOnly]
    private static void Perform(nint info)
    {
        RunLoopSource? self = null;
        try
        {
            self = (RunLoopSource?)GCHandle.FromIntPtr(info).Target;
            if (self is null) return;
            using var pool = AutoreleasePool.Push();
            self._perform();
        }
        catch (Exception ex)
        {
            // Without the source (its handle is no handle, which only a bug here can cause) there is no one to tell.
            if (self is null) Environment.FailFast("A run loop source was called with an invalid context.", ex);
            self._onFailed(ex);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        CoreFoundation.CFRunLoopRemoveSource(_runLoop, _source, CoreFoundation.CommonModes);
        CoreFoundation.CFRunLoopSourceInvalidate(_source);
        CoreFoundation.CFRelease(_source);
        CoreFoundation.CFRelease(_runLoop);
        _self.Free();
    }
}
