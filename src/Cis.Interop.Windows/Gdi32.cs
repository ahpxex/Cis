using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The GDI functions the CPU renderer's window surface draws its frames with, and the bitmaps a drag's image is.</summary>
internal static unsafe partial class Gdi32
{
    public const uint BI_RGB = 0;
    public const uint DIB_RGB_COLORS = 0;

    /// <summary>A device-independent bitmap's header; a negative height stores the rows top first.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    /// <summary>
    /// Copies rows of a 32-bit bitmap (BGRA, its alpha ignored) to a device context, pixel for pixel. The window's
    /// redirection surface is opaque, so premultiplied pixels of an opaque frame show as they are.
    /// </summary>
    [LibraryImport("gdi32.dll")]
    public static partial int SetDIBitsToDevice(nint hdc, int x, int y, uint width, uint height, int sourceX, int sourceY,
        uint startScan, uint lines, void* bits, BITMAPINFOHEADER* info, uint colorUse);

    /// <summary>A rectangle of a window's own pixels, for <c>SetWindowRgn</c>, which takes it over.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    /// <summary>A bitmap whose pixels are memory the caller writes (<paramref name="bits"/>); freed with <see cref="DeleteObject"/>.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial nint CreateDIBSection(nint hdc, BITMAPINFOHEADER* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteObject(nint obj);

    /// <summary>What <see cref="GetObjectW"/> says of a bitmap.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public void* bmBits;
    }

    /// <summary>Describes a GDI object in <paramref name="size"/> bytes; 0 where it can't.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial int GetObjectW(nint obj, int size, void* about);

    /// <summary>Copies <paramref name="lines"/> rows of <paramref name="bitmap"/> as <paramref name="info"/> describes them; how many were copied.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial int GetDIBits(nint hdc, nint bitmap, uint start, uint lines, void* bits, BITMAPINFOHEADER* info, uint usage);

    // Text drawn into a bitmap: the taskbar's badge, whose digits GDI draws as it draws the system's own.

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    public static partial nint SelectObject(nint hdc, nint obj);

    /// <summary>A monochrome bitmap of <paramref name="width"/> by <paramref name="height"/> (an icon's mask), from <paramref name="bits"/> or empty.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, void* bits);

    /// <summary>A font of the face named, <paramref name="height"/> pixels high (negative: its em), of <paramref name="weight"/>, drawn at <paramref name="quality"/>.</summary>
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);

    public const int FW_BOLD = 700;

    /// <summary>Anti-aliased in gray, not ClearType's colored fringes (<c>ANTIALIASED_QUALITY</c>): the coverage read from one channel.</summary>
    public const uint ANTIALIASED_QUALITY = 4;

    [LibraryImport("gdi32.dll")]
    public static partial uint SetTextColor(nint hdc, uint color);

    [LibraryImport("gdi32.dll")]
    public static partial int SetBkMode(nint hdc, int mode);

    public const int TRANSPARENT = 1;

    /// <summary>The size of <paramref name="text"/> in the font selected.</summary>
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetTextExtentPoint32W(nint hdc, string text, int length, Size* size);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int TextOutW(nint hdc, int x, int y, string text, int length);

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public int cx;
        public int cy;
    }
}
