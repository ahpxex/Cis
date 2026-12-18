using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The shell's scaling functions.</summary>
internal static unsafe partial class Shcore
{
    public const int MDT_EFFECTIVE_DPI = 0;

    /// <summary>A monitor's DPI as the user's scale setting makes it (the same horizontally and vertically).</summary>
    [LibraryImport("shcore.dll")]
    public static partial int GetDpiForMonitor(nint monitor, int type, uint* dpiX, uint* dpiY);
}
