using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

// Raw input: what the mouse itself counted, for a view that has the pointer locked, and keeping the pointer within a
// rectangle (ClipCursor).
internal static unsafe partial class User32
{
    /// <summary>Raw input of a device the thread registered for: <c>lParam</c> is its handle, for <see cref="GetRawInputData"/>.</summary>
    public const uint WM_INPUT = 0x00FF;

    /// <summary>The HID usage page of the generic desktop's controls, and the mouse's usage in it.</summary>
    public const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    public const ushort HID_USAGE_GENERIC_MOUSE = 0x02;

    /// <summary>Stops the process's raw input of the usage given: the registration's window is then 0.</summary>
    public const uint RIDEV_REMOVE = 0x00000001;

    /// <summary>Asks <see cref="GetRawInputData"/> for the input, its header first.</summary>
    public const uint RID_INPUT = 0x10000003;

    /// <summary>The input is the mouse's.</summary>
    public const uint RIM_TYPEMOUSE = 0;

    /// <summary>The motion is a place, from 0 to 65535 over the main screen: a tablet, a touch screen, a remote session or a virtual machine.</summary>
    public const ushort MOUSE_MOVE_ABSOLUTE = 0x01;

    /// <summary>The place is over all the screens together rather than the main one.</summary>
    public const ushort MOUSE_VIRTUAL_DESKTOP = 0x02;

    /// <summary><see cref="NotifyIcon.GetSystemMetrics"/>: the bounds of all the screens together, in pixels.</summary>
    public const int SM_CXSCREEN = 0, SM_CYSCREEN = 1, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nuint wParam;
    }

    /// <summary>The mouse's input. Its buttons (<c>usButtonFlags</c> and <c>usButtonData</c>) share <see cref="ulButtons"/>, which aligns to 4.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWMOUSE
    {
        public ushort usFlags;
        public uint ulButtons;
        public uint ulRawButtons;
        public int lLastX;
        public int lLastY;
        public uint ulExtraInformation;
    }

    /// <summary>A mouse's <c>RAWINPUT</c>: of the union after the header, only the mouse's part, the largest, is declared.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTMOUSE
    {
        public RAWINPUTHEADER header;
        public RAWMOUSE mouse;
    }

    [LibraryImport("user32.dll")]
    public static partial int RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);

    /// <summary>Copies the input's data; how many bytes, or <c>uint.MaxValue</c> when it fails.</summary>
    [LibraryImport("user32.dll")]
    public static partial uint GetRawInputData(nint input, uint command, void* data, uint* size, uint headerSize);

    /// <summary>Keeps the pointer within the rectangle, in screen pixels; null lets it go. Windows lets it go too as another app comes to the front.</summary>
    [LibraryImport("user32.dll")]
    public static partial int ClipCursor(RECT* rect);

    [LibraryImport("user32.dll")]
    public static partial int GetClipCursor(RECT* rect);
}
