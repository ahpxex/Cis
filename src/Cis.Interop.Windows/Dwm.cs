using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The Desktop Window Manager: its composition clock, and the window attributes it draws.</summary>
internal static unsafe partial class Dwm
{
    /// <summary>A ratio of two numbers, as the DWM gives rates.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct UNSIGNED_RATIO
    {
        public uint uiNumerator;
        public uint uiDenominator;
    }

    /// <summary>
    /// The composition's timing (<c>DWM_TIMING_INFO</c>). dwmapi.h declares it packed to one byte, so the 32-bit
    /// counts leave the 64-bit ones unaligned; <see cref="cbSize"/> must be its size, 292 bytes, or the call fails.
    /// Times are <c>QueryPerformanceCounter</c> values.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DWM_TIMING_INFO
    {
        public uint cbSize;
        public UNSIGNED_RATIO rateRefresh;
        public ulong qpcRefreshPeriod;
        public UNSIGNED_RATIO rateCompose;
        public ulong qpcVBlank;
        public ulong cRefresh;
        public uint cDXRefresh;
        public ulong qpcCompose;
        public ulong cFrame;
        public uint cDXPresent;
        public ulong cRefreshFrame;
        public ulong cFrameSubmitted;
        public uint cDXPresentSubmitted;
        public ulong cFrameConfirmed;
        public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed;
        public uint cDXRefreshConfirmed;
        public ulong cFramesLate;
        public uint cFramesOutstanding;
        public ulong cFrameDisplayed;
        public ulong qpcFrameDisplayed;
        public ulong cRefreshFrameDisplayed;
        public ulong cFrameComplete;
        public ulong qpcFrameComplete;
        public ulong cFramePending;
        public ulong qpcFramePending;
        public ulong cFramesDisplayed;
        public ulong cFramesComplete;
        public ulong cFramesPending;
        public ulong cFramesAvailable;
        public ulong cFramesDropped;
        public ulong cFramesMissed;
        public ulong cRefreshNextDisplayed;
        public ulong cRefreshNextPresented;
        public ulong cRefreshesDisplayed;
        public ulong cRefreshesPresented;
        public ulong cRefreshStarted;
        public ulong cPixelsReceived;
        public ulong cPixelsDrawn;
        public ulong cBuffersEmpty;
    }

    /// <summary>Blocks until the DWM's next composition, the clock the desktop's frames keep to.</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmFlush();

    /// <summary>The composition's timing for the whole desktop (<paramref name="hwnd"/> 0).</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetCompositionTimingInfo(nint hwnd, DWM_TIMING_INFO* info);

    public const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    /// <summary>Set: cloaks the window (an app may cloak its own), keeping it shown but drawing none of it.</summary>
    public const uint DWMWA_CLOAK = 13;
    public const uint DWMWA_CLOAKED = 14;

    /// <summary>The window's frame on the screen, in physical pixels, without the shadow its rectangle takes in (<c>DWMWA_EXTENDED_FRAME_BOUNDS</c>).</summary>
    public const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    /// <summary>
    /// The material the DWM draws under the window (<c>DWMWA_SYSTEMBACKDROP_TYPE</c>, Windows 11 22H2 and later): one
    /// of the <c>DWMSBT_</c> values, seen where the window's frame reaches into its client area
    /// (<see cref="DwmExtendFrameIntoClientArea"/>) and what the window draws there is transparent.
    /// </summary>
    public const uint DWMWA_SYSTEMBACKDROP_TYPE = 38;
    /// <summary>No material: the DWM's default for the window.</summary>
    public const uint DWMSBT_AUTO = 0;
    public const uint DWMSBT_NONE = 1;
    /// <summary>Mica: the desktop's wallpaper, blurred and tinted, the material of a long-lived window's background.</summary>
    public const uint DWMSBT_MAINWINDOW = 2;
    /// <summary>Acrylic: what is behind the window, blurred, the material of transient surfaces (menus, flyouts).</summary>
    public const uint DWMSBT_TRANSIENTWINDOW = 3;
    /// <summary>Mica Alt: Mica tinted more by the wallpaper, behind tabs and sidebars.</summary>
    public const uint DWMSBT_TABBEDWINDOW = 4;

    /// <summary>The margins of a window's frame reaching into its client area (<c>MARGINS</c>); -1 on every side for all of it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    /// <summary>Has the window's frame, and so its <see cref="DWMWA_SYSTEMBACKDROP_TYPE"/> material, reach into its client area.</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmExtendFrameIntoClientArea(nint hwnd, MARGINS* margins);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, void* value, uint size);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, void* value, uint size);
}
