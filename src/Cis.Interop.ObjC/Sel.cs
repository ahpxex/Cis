using System.Collections.Concurrent;

namespace Cis.Interop.ObjC;

/// <summary>Registers and caches Objective-C selectors.</summary>
internal static class Sel
{
    private static readonly ConcurrentDictionary<string, nint> s_cache = new(StringComparer.Ordinal);

    public static nint Get(string name) => s_cache.GetOrAdd(name, static n => ObjCRuntime.sel_registerName(n));
}
