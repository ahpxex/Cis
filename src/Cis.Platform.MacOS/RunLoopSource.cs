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
    private GCHandle _self;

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

    /// <summary>Marks the source ready and wakes the run loop. Thread-safe.</summary>
    public void Signal()
    {
        CoreFoundation.CFRunLoopSourceSignal(_source);
        CoreFoundation.CFRunLoopWakeUp(_runLoop);
    }

    [UnmanagedCallersOnly]
    private static void Perform(nint info)
    {
        if (GCHandle.FromIntPtr(info).Target is not RunLoopSource self) return;
        try
        {
            using var pool = AutoreleasePool.Push();
            self._perform();
        }
        catch (Exception ex)
        {
            self._onFailed(ex);
        }
    }

    public void Dispose()
    {
        if (!_self.IsAllocated) return;
        CoreFoundation.CFRunLoopRemoveSource(_runLoop, _source, CoreFoundation.CommonModes);
        CoreFoundation.CFRunLoopSourceInvalidate(_source);
        CoreFoundation.CFRelease(_source);
        CoreFoundation.CFRelease(_runLoop);
        _self.Free();
    }
}
