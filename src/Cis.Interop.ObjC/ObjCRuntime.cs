using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Raw bindings to the Objective-C runtime (<c>libobjc</c>).</summary>
internal static unsafe partial class ObjCRuntime
{
    public const string LibObjC = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_getClass(string name);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_getProtocol(string name);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint sel_registerName(string name);

    /// <summary>The name of a selector: a C string the runtime owns.</summary>
    [LibraryImport(LibObjC)]
    public static partial nint sel_getName(nint sel);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(LibObjC)]
    public static partial void objc_registerClassPair(nint cls);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte class_addMethod(nint cls, nint sel, nint imp, string types);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte class_addIvar(nint cls, string name, nuint size, byte alignment, string types);

    [LibraryImport(LibObjC)]
    public static partial byte class_addProtocol(nint cls, nint protocol);

    [LibraryImport(LibObjC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint class_getInstanceVariable(nint cls, string name);

    [LibraryImport(LibObjC)]
    public static partial nint class_getSuperclass(nint cls);

    [LibraryImport(LibObjC)]
    public static partial nint object_getClass(nint obj);

    /// <summary>The methods a class itself defines (not its superclasses'): a malloc'd array the caller frees.</summary>
    [LibraryImport(LibObjC)]
    public static partial nint* class_copyMethodList(nint cls, out uint count);

    [LibraryImport(LibObjC)]
    public static partial nint method_getName(nint method);

    [LibraryImport(LibObjC)]
    public static partial nint ivar_getOffset(nint ivar);

    [LibraryImport(LibObjC)]
    public static partial nint objc_retain(nint obj);

    [LibraryImport(LibObjC)]
    public static partial void objc_release(nint obj);

    [LibraryImport(LibObjC)]
    public static partial nint objc_autorelease(nint obj);

    [LibraryImport(LibObjC)]
    public static partial nint objc_autoreleasePoolPush();

    [LibraryImport(LibObjC)]
    public static partial void objc_autoreleasePoolPop(nint pool);

    /// <summary>The selector names of the methods <paramref name="cls"/> itself defines.</summary>
    public static List<string> GetMethodNames(nint cls)
    {
        var methods = class_copyMethodList(cls, out var count);
        try
        {
            var names = new List<string>((int)count);
            for (var i = 0; i < count; i++) names.Add(Sel.GetName(method_getName(methods[i])));
            return names;
        }
        finally
        {
            NativeMemory.Free(methods);
        }
    }

    /// <summary>Returns the class named <paramref name="name"/>, throwing if it is not loaded.</summary>
    public static nint GetClass(string name)
    {
        var cls = objc_getClass(name);
        if (cls == 0) throw new InvalidOperationException($"Objective-C class '{name}' is not available.");
        return cls;
    }
}
