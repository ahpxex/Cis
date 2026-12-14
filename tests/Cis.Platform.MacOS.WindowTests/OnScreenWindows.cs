using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// The windows on screen, front to back, as the window server lists them (<c>CGWindowListCopyWindowInfo</c>): what the
/// watchdog prints when the script's window stays hidden, so that what covered it is known rather than guessed. Window
/// titles need the screen-recording permission, so only owners, layers and bounds are read.
/// </summary>
internal static unsafe partial class OnScreenWindows
{
    // CGWindow.h: kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements.
    private const uint OnScreenOnly = 1 << 0, ExcludeDesktopElements = 1 << 4;

    /// <summary>
    /// The windows in front of the first of this process's, and this process's own, one per line: owner, process,
    /// layer and bounds (top-left origin, points).
    /// </summary>
    public static string DescribeDownToOurs()
    {
        var list = CGWindowListCopyWindowInfo(OnScreenOnly | ExcludeDesktopElements, 0);
        if (list == 0) return "  (the window server listed nothing)";
        try
        {
            var text = new StringBuilder();
            var ours = Environment.ProcessId;
            var reachedOurs = false;
            var count = CoreFoundation.CFArrayGetCount(list);
            for (nint i = 0; i < count; i++)
            {
                var info = CoreFoundation.CFArrayGetValueAtIndex(list, i);
                var pid = Number(info, "kCGWindowOwnerPID");
                var isOurs = pid == ours;
                if (reachedOurs && !isOurs) continue;
                reachedOurs |= isOurs;
                var bounds = Value(info, "kCGWindowBounds");
                text.Append(CultureInfo.InvariantCulture, $"  {(isOurs ? "ours " : "")}{CoreFoundation.ToManagedString(Value(info, "kCGWindowOwnerName")) ?? "?"} (pid {pid}) layer {Number(info, "kCGWindowLayer")}")
                    .Append(CultureInfo.InvariantCulture, $" at {Number(bounds, "X")},{Number(bounds, "Y")} {Number(bounds, "Width")}x{Number(bounds, "Height")}")
                    .AppendLine();
            }
            if (!reachedOurs) text.AppendLine("  (none of this process's windows is on screen)");
            return text.ToString().TrimEnd();
        }
        finally
        {
            CoreFoundation.CFRelease(list);
        }
    }

    private static long Number(nint dictionary, string key) => CoreFoundation.TryGetInt64(Value(dictionary, key), out var value) ? value : -1;

    private static nint Value(nint dictionary, string key)
    {
        if (dictionary == 0) return 0;
        var count = (int)CoreFoundation.CFDictionaryGetCount(dictionary);
        var keys = new nint[count];
        var values = new nint[count];
        fixed (nint* k = keys, v = values) CoreFoundation.CFDictionaryGetKeysAndValues(dictionary, k, v);
        for (var i = 0; i < count; i++)
        {
            if (CoreFoundation.ToManagedString(keys[i]) == key) return values[i];
        }
        return 0;
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);
}
