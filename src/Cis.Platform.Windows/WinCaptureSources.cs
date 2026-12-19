using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// What can be captured on Windows: the monitors, and the windows on screen as the user sees them, front to back.
/// </summary>
/// <remarks>
/// <para>
/// A window is listed where the user sees it as a window of its own: top-level, visible, not minimized, not cloaked
/// (a window on another virtual desktop, a suspended app's), not a tool window (palettes, the shell's own floating
/// bits) unless it asks for a taskbar button, of some size, and not the desktop's or the taskbar's.
/// </para>
/// <para>
/// A window's bounds are its frame without the shadow the system draws around it (<c>DWMWA_EXTENDED_FRAME_BOUNDS</c>),
/// what the capture shows, in logical units by the monitor it is on, as its scale is.
/// </para>
/// <para>
/// A window's app is named by its executable's description (its name without the extension where it has none), and
/// identified by its app user model id where one is known: a packaged app's, a window's own, and this app's for its own
/// windows; empty otherwise. A packaged app's window is in a frame of the system's frame host: the app (and the process)
/// is the one whose window the frame holds.
/// </para>
/// </remarks>
internal static unsafe class WinCaptureSources
{
    /// <summary>The window classes of the desktop and the taskbars, which aren't listed.</summary>
    private static readonly string[] s_shellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// <summary>The monitors (the main one first) and the windows on screen, front to back.</summary>
    public static CaptureSources List(bool includeOwnWindows)
    {
        var displays = new List<CaptureDisplay>();
        foreach (var monitor in WinScreens.Monitors())
        {
            var info = WinScreens.InfoOf(monitor);
            var scale = WinScreens.ScaleOf(WinScreens.DpiOf(monitor));
            displays.Add(new CaptureDisplay(IdOf(monitor), WinScreens.ToLogical(info.rcMonitor, scale), scale, new string(info.szDevice),
                (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
        }

        var handles = new List<nint>();
        var gathering = GCHandle.Alloc(handles);
        try
        {
            _ = EnumWindows(&Gather, GCHandle.ToIntPtr(gathering));
        }
        finally
        {
            gathering.Free();
        }
        var own = (uint)Environment.ProcessId;
        var apps = new Dictionary<uint, (string Name, string Identifier)>();
        var windows = new List<CaptureWindow>();
        var desktop = GetShellWindow();
        foreach (var window in handles)
        {
            if (window == desktop || !IsShown(window, out var frameHost)) continue;
            var processId = frameHost ? HostedProcess(window) : ProcessOf(window);
            if (processId == own && !includeOwnWindows) continue;
            if (FrameOf(window) is not { } frame) continue;
            var scale = WinScreens.ScaleOf(WinScreens.DpiOf(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST)));
            if (!apps.TryGetValue(processId, out var app)) apps[processId] = app = AppOf(processId, processId == own);
            var identifier = WindowAppId(window) ?? app.Identifier;
            windows.Add(new CaptureWindow(IdOf(window), WinScreens.ToLogical(frame, scale), scale, TitleOf(window), app.Name, identifier,
                (int)processId, processId == own));
        }
        return new CaptureSources(displays, windows);
    }

    /// <summary>The handle a source is known by; null for an id that isn't one.</summary>
    public static nint? HandleOf(CaptureSource source) =>
        long.TryParse(source.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var handle) && handle != 0 ? (nint)handle : null;

    /// <summary>Whether the source is still there: the monitor connected, the window open.</summary>
    public static bool Exists(CaptureSource source)
    {
        if (HandleOf(source) is not { } handle) return false;
        return source.Kind == CaptureSourceKind.Display ? WinScreens.Monitors().Contains(handle) : IsWindow(handle) != 0;
    }

    /// <summary>
    /// The size of an image of a source <paramref name="width"/> × <paramref name="height"/> pixels: its own, shrunk to
    /// fit the options' largest size, its proportions kept.
    /// </summary>
    public static (int Width, int Height) FitWithin(int width, int height, CaptureOptions options) =>
        BitmapScaler.Fit(width, height, options.MaxWidth ?? width, options.MaxHeight ?? height);

    private static string IdOf(nint handle) => ((long)handle).ToString(CultureInfo.InvariantCulture);

    [UnmanagedCallersOnly]
    private static int Gather(nint window, nint data)
    {
        ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(window);
        return 1;
    }

    /// <summary>
    /// Whether the window is one the user sees as a window of its own, as the remarks say; and whether it is the frame
    /// Windows hosts a packaged app's window in (<c>ApplicationFrameWindow</c>, of <c>ApplicationFrameHost.exe</c>).
    /// </summary>
    private static bool IsShown(nint window, out bool frameHost)
    {
        frameHost = false;
        if (IsWindowVisible(window) == 0 || IsIconic(window) != 0) return false;
        int cloaked;
        if (Dwm.DwmGetWindowAttribute(window, Dwm.DWMWA_CLOAKED, &cloaked, sizeof(int)) >= 0 && cloaked != 0) return false;
        var extended = (uint)(long)GetWindowLongPtrW(window, GWL_EXSTYLE);
        if ((extended & WS_EX_TOOLWINDOW) != 0 && (extended & WS_EX_APPWINDOW) == 0) return false;
        var name = stackalloc char[64];
        var className = new ReadOnlySpan<char>(name, Math.Max(0, GetClassNameW(window, name, 64)));
        frameHost = className.SequenceEqual("ApplicationFrameWindow");
        foreach (var shell in s_shellClasses)
        {
            if (className.SequenceEqual(shell)) return false;
        }
        return true;
    }

    private static uint ProcessOf(nint window)
    {
        uint processId;
        _ = GetWindowThreadProcessId(window, &processId);
        return processId;
    }

    /// <summary>
    /// The process of the packaged app a frame hosts: its window's (<c>Windows.UI.Core.CoreWindow</c>), the frame's child
    /// of another process; the frame host's where it has none (the app suspended, or starting).
    /// </summary>
    private static uint HostedProcess(nint frame)
    {
        var host = ProcessOf(frame);
        for (var child = GetWindow(frame, GW_CHILD); child != 0; child = GetWindow(child, GW_HWNDNEXT))
        {
            var process = ProcessOf(child);
            if (process != host) return process;
        }
        return host;
    }

    /// <summary>The window's frame on the screen without its shadow, in physical pixels; null for one of no size.</summary>
    private static RECT? FrameOf(nint window)
    {
        RECT frame;
        if (Dwm.DwmGetWindowAttribute(window, Dwm.DWMWA_EXTENDED_FRAME_BOUNDS, &frame, (uint)sizeof(RECT)) < 0 && GetWindowRect(window, &frame) == 0) return null;
        return frame.Width >= 1 && frame.Height >= 1 ? frame : null;
    }

    private static string TitleOf(nint window)
    {
        var length = GetWindowTextLengthW(window);
        if (length <= 0) return "";
        var text = new char[length + 1];
        fixed (char* buffer = text)
        {
            var written = GetWindowTextW(window, buffer, text.Length);
            return new string(buffer, 0, Math.Max(0, written));
        }
    }

    /// <summary>The name and identifier of process <paramref name="processId"/>'s app: empty where it can't be read (a protected process's).</summary>
    private static (string Name, string Identifier) AppOf(uint processId, bool own)
    {
        var process = Taskbar.OpenProcess(Taskbar.PROCESS_QUERY_LIMITED_INFORMATION, 0, processId);
        if (process == 0) return ("", "");
        try
        {
            var name = "";
            var path = stackalloc char[1024];
            var length = 1024u;
            if (Taskbar.QueryFullProcessImageNameW(process, 0, path, &length) != 0)
            {
                var executable = new string(path, 0, (int)length);
                name = Describe(executable);
            }
            return (name, own ? OwnAppId() : PackagedAppId(process));
        }
        finally
        {
            _ = Kernel32.CloseHandle(process);
        }
    }

    /// <summary>What the executable calls itself (its version resource's description), or its name.</summary>
    private static string Describe(string executable)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(executable).FileDescription is { Length: > 0 } description) return description.Trim();
        }
        catch (FileNotFoundException)
        {
            // Gone since it started: its name is all there is.
        }
        return System.IO.Path.GetFileNameWithoutExtension(executable);
    }

    private static string PackagedAppId(nint process)
    {
        var length = 0u;
        if (Taskbar.GetApplicationUserModelId(process, &length, null) == Taskbar.APPMODEL_ERROR_NO_APPLICATION || length == 0) return "";
        var id = stackalloc char[(int)length];
        return Taskbar.GetApplicationUserModelId(process, &length, id) == 0 ? new string(id, 0, (int)Math.Max(0, length - 1)) : "";
    }

    private static string OwnAppId()
    {
        char* id = null;
        if (Taskbar.GetCurrentProcessExplicitAppUserModelID(&id) < 0 || id is null) return "";
        try
        {
            return new string(id);
        }
        finally
        {
            Ole32.CoTaskMemFree(id);
        }
    }

    /// <summary>The window's own app user model id, where it was given one; null otherwise.</summary>
    private static string? WindowAppId(nint window)
    {
        var iid = IPropertyStore.IID;
        IPropertyStore* store = null;
        if (Taskbar.SHGetPropertyStoreForWindow(window, &iid, (void**)&store) < 0 || store is null) return null;
        try
        {
            var key = Taskbar.PKEY_AppUserModel_ID;
            var value = default(Taskbar.PROPVARIANT);
            if (store->GetValue(&key, &value) < 0) return null;
            try
            {
                return value.vt == Taskbar.VT_LPWSTR && value.pwszVal is not null && *value.pwszVal != 0 ? new string(value.pwszVal) : null;
            }
            finally
            {
                _ = Ole32.PropVariantClear(&value);
            }
        }
        finally
        {
            Com.Release(ref store);
        }
    }
}
