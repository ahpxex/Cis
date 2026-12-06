using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Bindings to the parts of CoreFoundation the backends use (run loop sources, object lifetime).</summary>
internal static unsafe partial class CoreFoundation
{
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRelease(nint obj);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFRetain(nint obj);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFRunLoopGetMain();

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFRunLoopGetCurrent();

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRunLoopWakeUp(nint runLoop);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFRunLoopSourceCreate(nint allocator, nint order, CFRunLoopSourceContext* context);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRunLoopAddSource(nint runLoop, nint source, nint mode);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRunLoopRemoveSource(nint runLoop, nint source, nint mode);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRunLoopSourceSignal(nint source);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRunLoopSourceInvalidate(nint source);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);

    /// <summary><c>kCFRunLoopCommonModes</c>: sources added here also fire during modal loops and live resize.</summary>
    public static nint CommonModes => Frameworks.ReadPointerConstant(Frameworks.CoreFoundationHandle, "kCFRunLoopCommonModes");

    public static nint DefaultMode => Frameworks.ReadPointerConstant(Frameworks.CoreFoundationHandle, "kCFRunLoopDefaultMode");

    /// <summary>Version 0 <c>CFRunLoopSourceContext</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CFRunLoopSourceContext
    {
        public nint Version;
        public nint Info;
        public nint Retain;
        public nint Release;
        public nint CopyDescription;
        public nint Equal;
        public nint Hash;
        public nint Schedule;
        public nint Cancel;
        public delegate* unmanaged<nint, void> Perform;
    }
}
