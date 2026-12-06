namespace Cis.Interop.ObjC;

/// <summary>A scope that drains autoreleased Objective-C objects when disposed.</summary>
internal readonly struct AutoreleasePool : IDisposable
{
    private readonly nint _pool;

    private AutoreleasePool(nint pool) => _pool = pool;

    public static AutoreleasePool Push() => new(ObjCRuntime.objc_autoreleasePoolPush());

    public void Dispose()
    {
        if (_pool != 0) ObjCRuntime.objc_autoreleasePoolPop(_pool);
    }
}
