using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

// Pointer input (Windows 8 and later): touch and pens come to a window as WM_POINTER messages, whose details are read
// with GetPointerInfo and its kinds; synthetic pointer devices (Windows 10 1809 and later) inject them as a digitizer
// would, for tests.
internal static unsafe partial class User32
{
    public const uint WM_POINTERUPDATE = 0x0245;
    public const uint WM_POINTERDOWN = 0x0246;
    public const uint WM_POINTERUP = 0x0247;
    public const uint WM_POINTERENTER = 0x0249;
    public const uint WM_POINTERLEAVE = 0x024A;
    public const uint WM_POINTERACTIVATE = 0x024B;
    public const uint WM_POINTERCAPTURECHANGED = 0x024C;

    public const uint PT_POINTER = 1;
    public const uint PT_TOUCH = 2;
    public const uint PT_PEN = 3;
    public const uint PT_MOUSE = 4;
    public const uint PT_TOUCHPAD = 5;

    public const uint POINTER_FLAG_NONE = 0;
    public const uint POINTER_FLAG_NEW = 0x1;
    public const uint POINTER_FLAG_INRANGE = 0x2;
    public const uint POINTER_FLAG_INCONTACT = 0x4;
    public const uint POINTER_FLAG_FIRSTBUTTON = 0x10;
    public const uint POINTER_FLAG_SECONDBUTTON = 0x20;
    public const uint POINTER_FLAG_THIRDBUTTON = 0x40;
    public const uint POINTER_FLAG_PRIMARY = 0x2000;
    public const uint POINTER_FLAG_CONFIDENCE = 0x4000;
    public const uint POINTER_FLAG_CANCELED = 0x8000;
    public const uint POINTER_FLAG_DOWN = 0x10000;
    public const uint POINTER_FLAG_UPDATE = 0x20000;
    public const uint POINTER_FLAG_UP = 0x40000;
    public const uint POINTER_FLAG_CAPTURECHANGED = 0x200000;

    public const uint PEN_FLAG_BARREL = 0x1;
    public const uint PEN_FLAG_INVERTED = 0x2;
    public const uint PEN_FLAG_ERASER = 0x4;

    public const uint PEN_MASK_PRESSURE = 0x1;
    public const uint PEN_MASK_ROTATION = 0x2;
    public const uint PEN_MASK_TILT_X = 0x4;
    public const uint PEN_MASK_TILT_Y = 0x8;

    public const uint TOUCH_MASK_CONTACTAREA = 0x1;
    public const uint TOUCH_MASK_ORIENTATION = 0x2;
    public const uint TOUCH_MASK_PRESSURE = 0x4;

    /// <summary>The range of a pen's or touch's pressure: 0 to 1024.</summary>
    public const uint MaxPointerPressure = 1024;

    public const uint POINTER_FEEDBACK_DEFAULT = 1;
    public const uint POINTER_FEEDBACK_INDIRECT = 2;
    public const uint POINTER_FEEDBACK_NONE = 3;

    /// <summary>A WM_POINTER message's pointer: the low word of its wParam.</summary>
    public static uint PointerIdOf(nuint wParam) => (uint)(wParam & 0xFFFF);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_INFO
    {
        public uint pointerType;
        public uint pointerId;
        public uint frameId;
        public uint pointerFlags;
        public nint sourceDevice;
        public nint hwndTarget;
        public POINT ptPixelLocation;
        public POINT ptHimetricLocation;
        public POINT ptPixelLocationRaw;
        public POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint penFlags;
        public uint penMask;
        public uint pressure;
        public uint rotation;
        public int tiltX;
        public int tiltY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags;
        public uint touchMask;
        public RECT rcContact;
        public RECT rcContactRaw;
        public uint orientation;
        public uint pressure;
    }

    /// <summary>One pointer's input to inject: its type, then a touch's or a pen's details (a union in C).</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct POINTER_TYPE_INFO
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public POINTER_TOUCH_INFO touchInfo;
        [FieldOffset(8)] public POINTER_PEN_INFO penInfo;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetPointerType(uint pointerId, uint* pointerType);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetPointerInfo(uint pointerId, POINTER_INFO* pointerInfo);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetPointerPenInfo(uint pointerId, POINTER_PEN_INFO* penInfo);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetPointerTouchInfo(uint pointerId, POINTER_TOUCH_INFO* touchInfo);

    /// <summary>
    /// A digitizer's own area (<paramref name="pointerDeviceRect"/>, in HIMETRIC, hundredths of a millimetre) and the
    /// part of the screen it maps onto (<paramref name="displayRect"/>, in pixels): what turns a pointer's HIMETRIC
    /// location into a position finer than a pixel.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetPointerDeviceRects(nint device, RECT* pointerDeviceRect, RECT* displayRect);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint mode);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int InjectSyntheticPointerInput(nint device, POINTER_TYPE_INFO* pointerInfo, uint count);

    [LibraryImport("user32.dll")]
    public static partial void DestroySyntheticPointerDevice(nint device);
}
