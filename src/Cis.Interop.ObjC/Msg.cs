using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Typed entry points to <c>objc_msgSend</c>.
/// </summary>
/// <remarks>
/// On arm64 <c>objc_msgSend</c> must be called through a function pointer cast to the exact prototype of
/// the target method; it is not variadic. Each overload below is one such prototype. Integer and pointer
/// arguments share the pointer-sized <see cref="nint"/> (NSInteger/NSUInteger/id/SEL have identical ABI);
/// Objective-C <c>BOOL</c> crosses the boundary as a byte.
/// Other assemblies define additional prototypes with <see cref="Handle"/> (e.g. Metal's struct arguments).
/// </remarks>
internal static unsafe class Msg
{
    private static readonly nint s_lib = NativeLibrary.Load(ObjCRuntime.LibObjC);

    /// <summary>Address of <c>objc_msgSend</c>.</summary>
    public static readonly nint Handle = NativeLibrary.GetExport(s_lib, "objc_msgSend");

    /// <summary>Address of <c>objc_msgSendSuper</c>.</summary>
    public static readonly nint SuperHandle = NativeLibrary.GetExport(s_lib, "objc_msgSendSuper");

    /// <summary>Address of <c>objc_msgSend_stret</c>, needed for large struct returns on x86-64 only.</summary>
    private static readonly nint s_stret =
        RuntimeInformation.ProcessArchitecture == Architecture.X64 ? NativeLibrary.GetExport(s_lib, "objc_msgSend_stret") : 0;

    private static bool UseStret => s_stret != 0;

    // ---- id / pointer-sized integer results ------------------------------------------------------------

    public static nint Send(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, nint>)Handle)(obj, sel);
    public static nint Send(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, nint>)Handle)(obj, sel, a);
    public static nint Send(nint obj, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)Handle)(obj, sel, a, b, c);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint c, nint d) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)Handle)(obj, sel, a, b, c, d);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint c, nint d, nint e) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, nint>)Handle)(obj, sel, a, b, c, d, e);
    public static nint Send(nint obj, nint sel, double a) => ((delegate* unmanaged<nint, nint, double, nint>)Handle)(obj, sel, a);
    public static nint Send(nint obj, nint sel, nint a, double b) => ((delegate* unmanaged<nint, nint, nint, double, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, double a, double b, double c, double d) =>
        ((delegate* unmanaged<nint, nint, double, double, double, double, nint>)Handle)(obj, sel, a, b, c, d);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint c, double d) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, double, nint>)Handle)(obj, sel, a, b, c, d);
    public static nint Send(nint obj, nint sel, double a, nint b, nint c, nint d, bool e) =>
        ((delegate* unmanaged<nint, nint, double, nint, nint, nint, byte, nint>)Handle)(obj, sel, a, b, c, d, e ? (byte)1 : (byte)0);
    public static nint Send(nint obj, nint sel, bool a) => ((delegate* unmanaged<nint, nint, byte, nint>)Handle)(obj, sel, a ? (byte)1 : (byte)0);
    public static nint Send(nint obj, nint sel, CGRect a) => ((delegate* unmanaged<nint, nint, CGRect, nint>)Handle)(obj, sel, a);
    public static nint Send(nint obj, nint sel, CGPoint a) => ((delegate* unmanaged<nint, nint, CGPoint, nint>)Handle)(obj, sel, a);
    public static nint Send(nint obj, nint sel, nint a, CGSize b) => ((delegate* unmanaged<nint, nint, nint, CGSize, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, nint a, CGPoint b) => ((delegate* unmanaged<nint, nint, nint, CGPoint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, CGPoint a, nint b) => ((delegate* unmanaged<nint, nint, CGPoint, nint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, CGRect a, nint b) => ((delegate* unmanaged<nint, nint, CGRect, nint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, nint a, nint b, bool c) =>
        ((delegate* unmanaged<nint, nint, nint, nint, byte, nint>)Handle)(obj, sel, a, b, c ? (byte)1 : (byte)0);
    public static nint Send(nint obj, nint sel, CGRect a, nint b, nint c, bool d) =>
        ((delegate* unmanaged<nint, nint, CGRect, nint, nint, byte, nint>)Handle)(obj, sel, a, b, c, d ? (byte)1 : (byte)0);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint c, bool d) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, byte, nint>)Handle)(obj, sel, a, b, c, d ? (byte)1 : (byte)0);
    public static nint Send(nint obj, nint sel, nint a, nint b, nint* c) => ((delegate* unmanaged<nint, nint, nint, nint, nint*, nint>)Handle)(obj, sel, a, b, c);
    public static nint Send(nint obj, nint sel, nint a, nint* b) => ((delegate* unmanaged<nint, nint, nint, nint*, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, void* a, nint b) => ((delegate* unmanaged<nint, nint, void*, nint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, void* a, nint b, nint c) => ((delegate* unmanaged<nint, nint, void*, nint, nint, nint>)Handle)(obj, sel, a, b, c);
    public static nint Send(nint obj, nint sel, NSRange a, nint* b) => ((delegate* unmanaged<nint, nint, NSRange, nint*, nint>)Handle)(obj, sel, a, b);

    public static nint Send(nint obj, nint sel, nint a, float b) => ((delegate* unmanaged<nint, nint, nint, float, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, CGSize a, nint b) => ((delegate* unmanaged<nint, nint, CGSize, nint, nint>)Handle)(obj, sel, a, b);
    public static nint Send(nint obj, nint sel, nint a, nint b, double c, double d) =>
        ((delegate* unmanaged<nint, nint, nint, nint, double, double, nint>)Handle)(obj, sel, a, b, c, d);

    // ---- void results ------------------------------------------------------------------------------------

    public static void SendVoid(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, void>)Handle)(obj, sel);
    public static void SendVoid(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, void>)Handle)(obj, sel, a, b);
    public static void SendVoid(nint obj, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, void>)Handle)(obj, sel, a, b, c);
    public static void SendVoid(nint obj, nint sel, nint a, nint b, nint c, nint d) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)Handle)(obj, sel, a, b, c, d);
    public static void SendVoid(nint obj, nint sel, nint a, nint b, nint c, nint d, nint e) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)Handle)(obj, sel, a, b, c, d, e);
    public static void SendVoid(nint obj, nint sel, bool a) => ((delegate* unmanaged<nint, nint, byte, void>)Handle)(obj, sel, a ? (byte)1 : (byte)0);
    public static void SendVoid(nint obj, nint sel, nint a, bool b) => ((delegate* unmanaged<nint, nint, nint, byte, void>)Handle)(obj, sel, a, b ? (byte)1 : (byte)0);
    public static void SendVoid(nint obj, nint sel, double a) => ((delegate* unmanaged<nint, nint, double, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, float a, float b) => ((delegate* unmanaged<nint, nint, float, float, void>)Handle)(obj, sel, a, b);
    public static void SendVoid(nint obj, nint sel, float a) => ((delegate* unmanaged<nint, nint, float, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, CGRect a) => ((delegate* unmanaged<nint, nint, CGRect, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, CGRect a, nint b) => ((delegate* unmanaged<nint, nint, CGRect, nint, void>)Handle)(obj, sel, a, b);
    public static void SendVoid(nint obj, nint sel, CGRect a, bool b) => ((delegate* unmanaged<nint, nint, CGRect, byte, void>)Handle)(obj, sel, a, b ? (byte)1 : (byte)0);
    public static void SendVoid(nint obj, nint sel, CGRect a, nint b, nint c) => ((delegate* unmanaged<nint, nint, CGRect, nint, nint, void>)Handle)(obj, sel, a, b, c);
    public static void SendVoid(nint obj, nint sel, CGSize a) => ((delegate* unmanaged<nint, nint, CGSize, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, CGPoint a) => ((delegate* unmanaged<nint, nint, CGPoint, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, nint a, NSRange b) => ((delegate* unmanaged<nint, nint, nint, NSRange, void>)Handle)(obj, sel, a, b);
    public static void SendVoid(nint obj, nint sel, nint a, CGPoint b) => ((delegate* unmanaged<nint, nint, nint, CGPoint, void>)Handle)(obj, sel, a, b);

    // ---- scalar results ----------------------------------------------------------------------------------

    public static bool SendBool(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, byte>)Handle)(obj, sel) != 0;
    public static bool SendBool(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, byte>)Handle)(obj, sel, a) != 0;
    public static bool SendBool(nint obj, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, byte>)Handle)(obj, sel, a, b) != 0;
    public static bool SendBool(nint obj, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, byte>)Handle)(obj, sel, a, b, c) != 0;
    public static bool SendBool(nint obj, nint sel, nint a, nint* b, nint* c) => ((delegate* unmanaged<nint, nint, nint, nint*, nint*, byte>)Handle)(obj, sel, a, b, c) != 0;
    public static double SendDouble(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, double>)Handle)(obj, sel);
    public static float SendFloat(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, float>)Handle)(obj, sel);
    public static float SendFloat(nint obj, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, float>)Handle)(obj, sel, a);

    // ---- struct results ----------------------------------------------------------------------------------

    public static CGRect SendRect(nint obj, nint sel)
    {
        if (UseStret)
        {
            CGRect r;
            ((delegate* unmanaged<CGRect*, nint, nint, void>)s_stret)(&r, obj, sel);
            return r;
        }
        return ((delegate* unmanaged<nint, nint, CGRect>)Handle)(obj, sel);
    }

    public static CGRect SendRect(nint obj, nint sel, CGRect a)
    {
        if (UseStret)
        {
            CGRect r;
            ((delegate* unmanaged<CGRect*, nint, nint, CGRect, void>)s_stret)(&r, obj, sel, a);
            return r;
        }
        return ((delegate* unmanaged<nint, nint, CGRect, CGRect>)Handle)(obj, sel, a);
    }

    public static CGRect SendRect(nint obj, nint sel, CGRect a, nint b)
    {
        if (UseStret)
        {
            CGRect r;
            ((delegate* unmanaged<CGRect*, nint, nint, CGRect, nint, void>)s_stret)(&r, obj, sel, a, b);
            return r;
        }
        return ((delegate* unmanaged<nint, nint, CGRect, nint, CGRect>)Handle)(obj, sel, a, b);
    }

    /// <summary>A method returning a <see cref="CMTime"/> (24 bytes: through memory the caller gives, as CGRect).</summary>
    public static CMTime SendTime(nint obj, nint sel)
    {
        if (UseStret)
        {
            CMTime r;
            ((delegate* unmanaged<CMTime*, nint, nint, void>)s_stret)(&r, obj, sel);
            return r;
        }
        return ((delegate* unmanaged<nint, nint, CMTime>)Handle)(obj, sel);
    }

    /// <summary>A method taking a <c>CFTimeInterval</c> and returning a <see cref="CMTime"/> (<c>itemTimeForHostTime:</c>).</summary>
    public static CMTime SendTime(nint obj, nint sel, double a)
    {
        if (UseStret)
        {
            CMTime r;
            ((delegate* unmanaged<CMTime*, nint, nint, double, void>)s_stret)(&r, obj, sel, a);
            return r;
        }
        return ((delegate* unmanaged<nint, nint, double, CMTime>)Handle)(obj, sel, a);
    }

    public static bool SendBool(nint obj, nint sel, nint* a) => ((delegate* unmanaged<nint, nint, nint*, byte>)Handle)(obj, sel, a) != 0;
    public static bool SendBool(nint obj, nint sel, double a, nint* b) => ((delegate* unmanaged<nint, nint, double, nint*, byte>)Handle)(obj, sel, a, b) != 0;
    public static bool SendBool(nint obj, nint sel, nint a, CMTime b) => ((delegate* unmanaged<nint, nint, nint, CMTime, byte>)Handle)(obj, sel, a, b) != 0;
    public static bool SendBool(nint obj, nint sel, CMTime a) => ((delegate* unmanaged<nint, nint, CMTime, byte>)Handle)(obj, sel, a) != 0;
    public static nint Send(nint obj, nint sel, CMTime a, CMTime* b) => ((delegate* unmanaged<nint, nint, CMTime, CMTime*, nint>)Handle)(obj, sel, a, b);
    public static void SendVoid(nint obj, nint sel, CMTime a) => ((delegate* unmanaged<nint, nint, CMTime, void>)Handle)(obj, sel, a);
    public static void SendVoid(nint obj, nint sel, CMTime a, CMTime b, CMTime c, nint d) =>
        ((delegate* unmanaged<nint, nint, CMTime, CMTime, CMTime, nint, void>)Handle)(obj, sel, a, b, c, d);

    /// <summary>16-byte structs (CGSize/CGPoint/NSRange) are returned in registers on both architectures.</summary>
    public static CGSize SendSize(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, CGSize>)Handle)(obj, sel);

    public static CGPoint SendPoint(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, CGPoint>)Handle)(obj, sel);

    public static CGPoint SendPoint(nint obj, nint sel, CGPoint a) => ((delegate* unmanaged<nint, nint, CGPoint, CGPoint>)Handle)(obj, sel, a);

    public static CGPoint SendPoint(nint obj, nint sel, CGPoint a, nint b) => ((delegate* unmanaged<nint, nint, CGPoint, nint, CGPoint>)Handle)(obj, sel, a, b);

    public static NSRange SendRange(nint obj, nint sel) => ((delegate* unmanaged<nint, nint, NSRange>)Handle)(obj, sel);

    // ---- super sends -------------------------------------------------------------------------------------

    /// <summary>The <c>struct objc_super</c> passed to <c>objc_msgSendSuper</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ObjCSuper(nint receiver, nint superClass)
    {
        public nint Receiver = receiver;
        public nint SuperClass = superClass;
    }

    public static nint SendSuper(nint obj, nint superClass, nint sel)
    {
        var sup = new ObjCSuper(obj, superClass);
        return ((delegate* unmanaged<ObjCSuper*, nint, nint>)SuperHandle)(&sup, sel);
    }

    public static nint SendSuper(nint obj, nint superClass, nint sel, nint a)
    {
        var sup = new ObjCSuper(obj, superClass);
        return ((delegate* unmanaged<ObjCSuper*, nint, nint, nint>)SuperHandle)(&sup, sel, a);
    }

    public static nint SendSuper(nint obj, nint superClass, nint sel, nint a, nint b)
    {
        var sup = new ObjCSuper(obj, superClass);
        return ((delegate* unmanaged<ObjCSuper*, nint, nint, nint, nint>)SuperHandle)(&sup, sel, a, b);
    }

    public static void SendSuperVoid(nint obj, nint superClass, nint sel)
    {
        var sup = new ObjCSuper(obj, superClass);
        ((delegate* unmanaged<ObjCSuper*, nint, void>)SuperHandle)(&sup, sel);
    }

    public static void SendSuperVoid(nint obj, nint superClass, nint sel, nint a)
    {
        var sup = new ObjCSuper(obj, superClass);
        ((delegate* unmanaged<ObjCSuper*, nint, nint, void>)SuperHandle)(&sup, sel, a);
    }

    public static nint SendSuper(nint obj, nint superClass, nint sel, CGPoint a)
    {
        var sup = new ObjCSuper(obj, superClass);
        return ((delegate* unmanaged<ObjCSuper*, nint, CGPoint, nint>)SuperHandle)(&sup, sel, a);
    }

    public static bool SendSuperBool(nint obj, nint superClass, nint sel, nint a)
    {
        var sup = new ObjCSuper(obj, superClass);
        return ((delegate* unmanaged<ObjCSuper*, nint, nint, byte>)SuperHandle)(&sup, sel, a) != 0;
    }

    public static void SendSuperVoid(nint obj, nint superClass, nint sel, CGSize a)
    {
        var sup = new ObjCSuper(obj, superClass);
        ((delegate* unmanaged<ObjCSuper*, nint, CGSize, void>)SuperHandle)(&sup, sel, a);
    }
}
