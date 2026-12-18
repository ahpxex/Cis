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

    /// <summary>A bitmap whose pixels are memory the caller writes (<paramref name="bits"/>); freed with <see cref="DeleteObject"/>.</summary>
    [LibraryImport("gdi32.dll")]
    public static partial nint CreateDIBSection(nint hdc, BITMAPINFOHEADER* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteObject(nint obj);
}
