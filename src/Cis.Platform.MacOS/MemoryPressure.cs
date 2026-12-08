using System.Runtime.InteropServices;

namespace Cis.Platform.MacOS;

/// <summary>
/// Watches the system's memory pressure with a libdispatch source on the main queue and calls back on the UI thread
/// when it reaches the warning or critical level.
/// </summary>
internal sealed unsafe partial class MemoryPressure : IDisposable
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const nuint Warning = 0x2;
    private const nuint Critical = 0x4;

    private readonly nint _source;
    private readonly Action _onPressure;
    private readonly Action<Exception> _onFailed;
    private bool _cancelled;

    public MemoryPressure(Action onPressure, Action<Exception> onFailed)
    {
        _onPressure = onPressure;
        _onFailed = onFailed;
        var system = NativeLibrary.Load(LibSystem);
        var type = NativeLibrary.GetExport(system, "_dispatch_source_type_memorypressure");
        var mainQueue = NativeLibrary.GetExport(system, "_dispatch_main_q");
        _source = dispatch_source_create(type, 0, Warning | Critical, mainQueue);
        if (_source == 0) throw new InvalidOperationException("Could not create the memory pressure source.");
        dispatch_set_context(_source, GCHandle.ToIntPtr(GCHandle.Alloc(this)));
        dispatch_source_set_event_handler_f(_source, &OnEvent);
        // The context is released only once cancellation completed: no event handler can run after it.
        dispatch_source_set_cancel_handler_f(_source, &OnCancelled);
        dispatch_activate(_source);
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint context)
    {
        MemoryPressure? self = null;
        try
        {
            self = (MemoryPressure?)GCHandle.FromIntPtr(context).Target;
            if (self is null || self._cancelled) return;
            self._onPressure();
        }
        catch (Exception ex)
        {
            // Without the source (its context is no handle, which only a bug here can cause) there is no one to tell.
            if (self is null) Environment.FailFast("The memory pressure source was called with an invalid context.", ex);
            self._onFailed(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnCancelled(nint context)
    {
        try
        {
            GCHandle.FromIntPtr(context).Free();
        }
        catch (Exception ex)
        {
            Environment.FailFast("The memory pressure source was cancelled with an invalid context.", ex);
        }
    }

    public void Dispose()
    {
        if (_cancelled) return;
        _cancelled = true;
        dispatch_source_cancel(_source);
        dispatch_release(_source);
    }

    [LibraryImport(LibSystem)]
    private static partial nint dispatch_source_create(nint type, nuint handle, nuint mask, nint queue);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_set_context(nint obj, nint context);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_source_set_event_handler_f(nint source, delegate* unmanaged<nint, void> handler);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_source_set_cancel_handler_f(nint source, delegate* unmanaged<nint, void> handler);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_activate(nint obj);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_source_cancel(nint source);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_release(nint obj);
}
