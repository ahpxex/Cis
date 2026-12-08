using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Registers and caches Objective-C selectors.</summary>
internal static class Sel
{
    private static readonly ConcurrentDictionary<string, nint> s_cache = new(StringComparer.Ordinal);

    public static nint Get(string name) => s_cache.GetOrAdd(name, static n => ObjCRuntime.sel_registerName(n));

    /// <summary>The name of <paramref name="selector"/> (<c>moveLeft:</c>).</summary>
    public static string GetName(nint selector) =>
        Marshal.PtrToStringUTF8(ObjCRuntime.sel_getName(selector)) ?? string.Empty;
}
