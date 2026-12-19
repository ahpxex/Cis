using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>What a window of the backend's class hands its messages to: a view, or the platform's message window.</summary>
internal abstract class WindowTarget
{
    /// <summary>The window, once created (from its first message on).</summary>
    public nint Handle { get; private set; }

    /// <summary>Handles a message; whatever it doesn't handle goes to <see cref="DefWindowProcW"/>.</summary>
    protected internal abstract nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    /// <summary>The window was destroyed (<c>WM_NCDESTROY</c>, its last message): nothing reaches the target after.</summary>
    protected internal virtual void OnDestroyed()
    {
    }

    internal void Attach(nint hwnd) => Handle = hwnd;
}

/// <summary>
/// The backend's window class: one window procedure for every window of the process, which finds the
/// <see cref="WindowTarget"/> the window was created for and hands it the message.
/// </summary>
/// <remarks>
/// <para>
/// The target travels in <c>CreateWindowExW</c>'s parameter, is attached at <c>WM_NCCREATE</c> (the first message
/// that carries it; a few come before and go to <see cref="DefWindowProcW"/>) and kept in the window's user data as a
/// GC handle, freed at <c>WM_NCDESTROY</c>, its last message.
/// </para>
/// <para>
/// The procedure is called by the system, so no exception may leave it: one thrown by a target is the application's
/// failure, reported to the platform (<see cref="WinPlatform.ReportFailure"/>), and the message then goes to
/// <see cref="DefWindowProcW"/> as if unhandled.
/// </para>
/// <para>
/// The class has no background brush and no redraw styles: frames cover the whole client area, so the system needn't
/// erase it or invalidate it all on every resize.
/// </para>
/// </remarks>
internal static unsafe class WindowClass
{
    public const string Name = "CisWindow";

    private static int s_registered;

    /// <summary>Registers the class once per process; later calls do nothing.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref s_registered, 1) == 1) return;
        fixed (char* name = Name)
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = Kernel32.GetModuleHandleW(null),
                hCursor = LoadCursorW(0, IDC_ARROW),
                lpszClassName = name,
            };
            if (RegisterClassExW(&windowClass) == 0)
            {
                s_registered = 0;
                throw new WindowsException($"RegisterClassExW failed: {Marshal.GetLastPInvokeError()}.", Marshal.GetLastPInvokeError());
            }
        }
    }

    /// <summary>Creates a window of the class for <paramref name="target"/>, which gets its messages from the first that can carry it.</summary>
    public static nint Create(WindowTarget target, string title, uint style, uint exStyle, int x, int y, int width, int height, nint parent)
    {
        var handle = GCHandle.Alloc(target);
        nint hwnd;
        fixed (char* name = Name)
        fixed (char* text = title)
        {
            hwnd = CreateWindowExW(exStyle, name, text, style, x, y, width, height, parent, 0, Kernel32.GetModuleHandleW(null), GCHandle.ToIntPtr(handle));
        }
        if (hwnd == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            // WM_NCDESTROY frees the handle once the window was attached; a window that never came to be never was.
            if (target.Handle == 0) handle.Free();
            throw new WindowsException($"CreateWindowExW failed: {error}.", error);
        }
        return hwnd;
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == WM_NCCREATE)
            {
                var create = (CREATESTRUCTW*)lParam;
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, create->lpCreateParams);
                ((WindowTarget)GCHandle.FromIntPtr(create->lpCreateParams).Target!).Attach(hwnd);
            }
            var data = GetWindowLongPtrW(hwnd, GWLP_USERDATA);
            if (data == 0) return DefWindowProcW(hwnd, message, wParam, lParam);
            var handle = GCHandle.FromIntPtr(data);
            var target = (WindowTarget)handle.Target!;
            if (message == WM_NCDESTROY)
            {
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
                handle.Free();
                target.OnDestroyed();
                return DefWindowProcW(hwnd, message, wParam, lParam);
            }
            return target.OnMessage(hwnd, message, wParam, lParam);
        }
        catch (Exception ex)
        {
            WinPlatform.ReportFailure(ex);
            return DefWindowProcW(hwnd, message, wParam, lParam);
        }
    }
}
