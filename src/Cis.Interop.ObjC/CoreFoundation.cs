using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Bindings to the parts of CoreFoundation the backends use: run loop sources, object lifetime, and the strings,
/// numbers, arrays, dictionaries and URLs that CoreText answers with.
/// </summary>
/// <remarks>
/// Functions named <c>Create</c> or <c>Copy</c> return an object the caller owns and must <see cref="CFRelease"/>;
/// <c>Get</c> functions return one the caller does not own.
/// </remarks>
internal static unsafe partial class CoreFoundation
{
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFRelease(nint obj);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFRetain(nint obj);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nuint CFGetTypeID(nint obj);

    /// <summary>Whether two CoreFoundation objects are equal (CFEqual; a Boolean, one byte).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial byte CFEqual(nint a, nint b);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFArrayGetCount(nint array);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallBacks, nint valueCallBacks);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDictionaryGetCount(nint dictionary);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFDictionaryGetKeysAndValues(nint dictionary, nint* keys, nint* values);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFSetCreate(nint allocator, nint* values, nint count, nint callBacks);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nuint CFNumberGetTypeID();

    /// <summary>Converts the number to <paramref name="type"/>; false if that loses precision (the value is still converted).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial byte CFNumberGetValue(nint number, nint type, void* value);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nuint CFStringGetTypeID();

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFStringCreateWithCharacters(nint allocator, char* chars, nint count);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFStringGetLength(nint str);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial void CFStringGetCharacters(nint str, CFRange range, char* buffer);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDataCreate(nint allocator, byte* bytes, nint length);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nuint CFDataGetTypeID();

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFDataGetLength(nint data);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial byte* CFDataGetBytePtr(nint data);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFArrayCreate(nint allocator, nint* values, nint count, nint callBacks);

    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nuint CFURLGetTypeID();

    /// <summary>A file <c>CFURL</c> (owned by the caller) for a path in the file system's bytes (UTF-8).</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte* buffer, nint length, byte isDirectory);

    /// <summary>Writes the URL's path as the file system takes it (UTF-8, NUL-terminated); false if it is not a file URL or does not fit.</summary>
    [LibraryImport(Frameworks.CoreFoundation)]
    public static partial byte CFURLGetFileSystemRepresentation(nint url, byte resolveAgainstBase, byte* buffer, nint length);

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

    /// <summary><c>kCFNumberSInt64Type</c>.</summary>
    public const nint NumberSInt64Type = 4;

    /// <summary><c>kCFNumberDoubleType</c>.</summary>
    public const nint NumberDoubleType = 13;

    /// <summary><c>kCFTypeDictionaryKeyCallBacks</c>: keys are retained and compared as CoreFoundation objects.</summary>
    public static nint TypeDictionaryKeyCallBacks => NativeLibrary.GetExport(Frameworks.CoreFoundationHandle, "kCFTypeDictionaryKeyCallBacks");

    /// <summary><c>kCFTypeDictionaryValueCallBacks</c>: values are retained.</summary>
    public static nint TypeDictionaryValueCallBacks => NativeLibrary.GetExport(Frameworks.CoreFoundationHandle, "kCFTypeDictionaryValueCallBacks");

    /// <summary><c>kCFTypeArrayCallBacks</c>: elements are retained and compared as CoreFoundation objects.</summary>
    public static nint TypeArrayCallBacks => NativeLibrary.GetExport(Frameworks.CoreFoundationHandle, "kCFTypeArrayCallBacks");

    /// <summary><c>kCFTypeSetCallBacks</c>: members are retained and compared as CoreFoundation objects.</summary>
    public static nint TypeSetCallBacks => NativeLibrary.GetExport(Frameworks.CoreFoundationHandle, "kCFTypeSetCallBacks");

    /// <summary>Creates a <c>CFString</c> (owned by the caller) holding a copy of <paramref name="value"/>.</summary>
    public static nint CreateString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        fixed (char* chars = value)
        {
            return CFStringCreateWithCharacters(0, chars, value.Length);
        }
    }

    /// <summary>Reads a <c>CFString</c>; null when <paramref name="str"/> is null or not a string.</summary>
    public static string? ToManagedString(nint str)
    {
        if (str == 0 || CFGetTypeID(str) != CFStringGetTypeID()) return null;
        var length = CFStringGetLength(str);
        if (length == 0) return string.Empty;
        return string.Create((int)length, str, static (span, s) =>
        {
            fixed (char* chars = span)
            {
                CFStringGetCharacters(s, new CFRange(0, span.Length), chars);
            }
        });
    }

    /// <summary>Reads a <c>CFNumber</c> as a double; false when <paramref name="number"/> is null or not a number.</summary>
    public static bool TryGetDouble(nint number, out double value)
    {
        value = 0;
        if (number == 0 || CFGetTypeID(number) != CFNumberGetTypeID()) return false;
        double result;
        _ = CFNumberGetValue(number, NumberDoubleType, &result);
        value = result;
        return true;
    }

    /// <summary>Reads a <c>CFNumber</c> as a 64-bit integer; false when <paramref name="number"/> is null, not a number or not an integer.</summary>
    public static bool TryGetInt64(nint number, out long value)
    {
        value = 0;
        if (number == 0 || CFGetTypeID(number) != CFNumberGetTypeID()) return false;
        long result;
        if (CFNumberGetValue(number, NumberSInt64Type, &result) == 0) return false;
        value = result;
        return true;
    }

    /// <summary>Creates a <c>CFData</c> (owned by the caller) holding a copy of <paramref name="bytes"/>.</summary>
    public static nint CreateData(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* start = bytes)
        {
            return CFDataCreate(0, start, bytes.Length);
        }
    }

    /// <summary>The bytes of a <c>CFData</c>, copied; null when <paramref name="data"/> is null or not data.</summary>
    public static byte[]? ToArray(nint data)
    {
        if (data == 0 || CFGetTypeID(data) != CFDataGetTypeID()) return null;
        return new ReadOnlySpan<byte>(CFDataGetBytePtr(data), checked((int)CFDataGetLength(data))).ToArray();
    }

    /// <summary>
    /// Creates a <c>CFDictionary</c> (owned by the caller) of CoreFoundation objects, which it retains: the keys and
    /// values in pairs.
    /// </summary>
    public static nint CreateDictionary(ReadOnlySpan<(nint Key, nint Value)> pairs)
    {
        var keys = stackalloc nint[pairs.Length];
        var values = stackalloc nint[pairs.Length];
        for (var i = 0; i < pairs.Length; i++) (keys[i], values[i]) = pairs[i];
        return CFDictionaryCreate(0, keys, values, pairs.Length, TypeDictionaryKeyCallBacks, TypeDictionaryValueCallBacks);
    }

    /// <summary>Creates a file <c>CFURL</c> (owned by the caller) for <paramref name="path"/>; null if it can't be made.</summary>
    public static nint CreateFileUrl(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bytes = System.Text.Encoding.UTF8.GetBytes(path);
        fixed (byte* buffer = bytes)
        {
            return CFURLCreateFromFileSystemRepresentation(0, buffer, bytes.Length, 0);
        }
    }

    /// <summary>The path of a file <c>CFURL</c>, decoded from the file system's bytes; null when it is not a file URL.</summary>
    public static string? FilePath(nint url)
    {
        if (url == 0 || CFGetTypeID(url) != CFURLGetTypeID()) return null;
        // PATH_MAX, including the terminator.
        const int MaxPath = 1024;
        var buffer = stackalloc byte[MaxPath];
        if (CFURLGetFileSystemRepresentation(url, 1, buffer, MaxPath) == 0) return null;
        return Marshal.PtrToStringUTF8((nint)buffer);
    }

    /// <summary><c>CFRange</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct CFRange(nint location, nint length)
    {
        public readonly nint Location = location;
        public readonly nint Length = length;
    }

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
