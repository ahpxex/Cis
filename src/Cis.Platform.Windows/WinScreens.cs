using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The monitors, and the desktop's coordinates in logical units.
/// </summary>
/// <remarks>
/// <para>
/// Windows places windows in physical pixels of one virtual screen, in which each monitor has its own scale (the user's
/// setting for it). The platform's desktop coordinates are logical units from the main screen's top-left corner, as on
/// macOS. Here a monitor's logical rectangle is its physical one divided by its scale: exact where the monitors share
/// one scale, and where they don't, each monitor is still a rectangle the same shape as itself, placed where its
/// physical one is, scaled. A point is converted by the monitor it is on.
/// </para>
/// <para>
/// Where monitors of different scales meet, their logical rectangles may leave a gap or overlap. A point in a gap
/// converts by the nearest monitor; one in an overlap by the first monitor whose rectangle holds it, the main one
/// first. Either way a window placed there lands on a monitor, as the platform promises.
/// </para>
/// </remarks>
internal static unsafe class WinScreens
{
    /// <summary>The scale of a DPI: 96 is 1.</summary>
    public static float ScaleOf(uint dpi) => dpi == 0 ? 1 : dpi / (float)USER_DEFAULT_SCREEN_DPI;

    /// <summary>A monitor's DPI, from the user's scale setting for it.</summary>
    public static uint DpiOf(nint monitor)
    {
        uint x, y;
        return Shcore.GetDpiForMonitor(monitor, Shcore.MDT_EFFECTIVE_DPI, &x, &y) >= 0 && x > 0 ? x : GetDpiForSystem();
    }

    /// <summary>A monitor's information: its rectangle, its work area, whether it is the main one, its device name.</summary>
    public static MONITORINFOEXW InfoOf(nint monitor)
    {
        var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
        if (GetMonitorInfoW(monitor, &info) == 0) throw new WindowsException($"GetMonitorInfoW failed: {Marshal.GetLastPInvokeError()}.", Marshal.GetLastPInvokeError());
        return info;
    }

    /// <summary>The main monitor (the one the taskbar's clock is on by default; at the virtual screen's origin).</summary>
    public static nint Primary => MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);

    /// <summary>The monitors, the main one first.</summary>
    public static List<nint> Monitors()
    {
        var list = new List<nint>();
        var handle = GCHandle.Alloc(list);
        try
        {
            _ = EnumDisplayMonitors(0, null, &Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        var primary = Primary;
        var index = list.IndexOf(primary);
        if (index > 0)
        {
            list.RemoveAt(index);
            list.Insert(0, primary);
        }
        return list;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint monitor, nint _1, RECT* _2, nint data)
    {
        ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(monitor);
        return 1;
    }

    /// <summary>The screens, as <see cref="IPlatform.Screens"/> gives them.</summary>
    public static IReadOnlyList<Screen> Screens()
    {
        var screens = new List<Screen>();
        foreach (var monitor in Monitors())
        {
            var info = InfoOf(monitor);
            var scale = ScaleOf(DpiOf(monitor));
            var device = new string(info.szDevice);
            screens.Add(new Screen(device, NameOf(device), ToLogical(info.rcMonitor, scale), ToLogical(info.rcWork, scale), scale,
                RefreshRateOf(device), (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
        }
        return screens;
    }

    /// <summary>The monitor's name as the system lists the display device (its driver's description), or its device name.</summary>
    private static string NameOf(string device)
    {
        var display = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        fixed (char* name = device)
        {
            if (EnumDisplayDevicesW(name, 0, &display, 0) == 0) return device;
        }
        var text = new string(display.DeviceString);
        return text.Length > 0 ? text : device;
    }

    /// <summary>The refresh rate of a display device's current mode, in hertz; 0 when it doesn't say.</summary>
    private static double RefreshRateOf(string device)
    {
        var mode = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
        fixed (char* name = device)
        {
            if (EnumDisplaySettingsW(name, ENUM_CURRENT_SETTINGS, &mode) == 0) return 0;
        }
        // 0 and 1 mean the hardware's default rate, which it doesn't name.
        return mode.dmDisplayFrequency > 1 ? mode.dmDisplayFrequency : 0;
    }

    /// <summary>A physical rectangle on a monitor of <paramref name="scale"/>, in logical desktop units.</summary>
    public static Rect ToLogical(RECT rect, float scale) =>
        new(rect.Left / scale, rect.Top / scale, rect.Width / scale, rect.Height / scale);

    /// <summary>A physical point of the virtual screen, in logical desktop units, by the monitor it is on (or nearest).</summary>
    public static Point ToLogical(POINT point)
    {
        var scale = ScaleOf(DpiOf(MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST)));
        return new Point(point.X / scale, point.Y / scale);
    }

    /// <summary>
    /// The monitor a logical desktop point is on, by the rule of the remarks: the first (main first) whose logical
    /// rectangle holds it, or else the one whose rectangle is nearest.
    /// </summary>
    public static (nint Monitor, float Scale) MonitorAt(Point point)
    {
        nint nearest = 0;
        var nearestScale = 1f;
        var best = float.PositiveInfinity;
        foreach (var monitor in Monitors())
        {
            var scale = ScaleOf(DpiOf(monitor));
            var bounds = ToLogical(InfoOf(monitor).rcMonitor, scale);
            if (bounds.Contains(point)) return (monitor, scale);
            var dx = Math.Max(Math.Max(bounds.X - point.X, 0), point.X - bounds.Right);
            var dy = Math.Max(Math.Max(bounds.Y - point.Y, 0), point.Y - bounds.Bottom);
            var distance = (dx * dx) + (dy * dy);
            if (distance < best)
            {
                (best, nearest, nearestScale) = (distance, monitor, scale);
            }
        }
        return (nearest, nearestScale);
    }

    /// <summary>A logical desktop point as a physical point of the virtual screen, by the monitor it is on.</summary>
    public static POINT ToPhysical(Point point)
    {
        var (_, scale) = MonitorAt(point);
        return new POINT { X = (int)MathF.Round(point.X * scale), Y = (int)MathF.Round(point.Y * scale) };
    }
}
