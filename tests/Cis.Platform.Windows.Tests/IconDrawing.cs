using System.Runtime.InteropServices;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>Icons as the system has them: their size, and how they come out drawn.</summary>
internal static unsafe partial class IconDrawing
{
    /// <summary>The icon's width in pixels, from its color bitmap.</summary>
    public static int SizeOf(nint icon)
    {
        Assert.NotEqual(0, icon);
        ICONINFO info;
        Assert.NotEqual(0, GetIconInfo(icon, &info));
        try
        {
            BITMAP bitmap;
            Assert.NotEqual(0, GetObjectW(info.hbmColor != 0 ? info.hbmColor : info.hbmMask, sizeof(BITMAP), &bitmap));
            return bitmap.bmWidth;
        }
        finally
        {
            if (info.hbmColor != 0) _ = Gdi32.DeleteObject(info.hbmColor);
            if (info.hbmMask != 0) _ = Gdi32.DeleteObject(info.hbmMask);
        }
    }

    /// <summary>The icon drawn over black, as the system draws icons, into a 32-bit DIB: its first pixel, BGRA.</summary>
    public static uint DrawOverBlack(nint icon, int size)
    {
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        void* bits;
        var target = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        var dc = Gdi32.CreateCompatibleDC(0);
        try
        {
            var old = Gdi32.SelectObject(dc, target);
            Assert.NotEqual(0, DrawIconEx(dc, 0, 0, icon, size, size, 0, 0, DI_NORMAL));
            _ = GdiFlush();
            _ = Gdi32.SelectObject(dc, old);
            return ((uint*)bits)[0];
        }
        finally
        {
            _ = Gdi32.DeleteDC(dc);
            _ = Gdi32.DeleteObject(target);
        }
    }

    private const uint DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetIconInfo(nint icon, ICONINFO* info);

    [LibraryImport("gdi32.dll")]
    private static partial int GetObjectW(nint obj, int size, void* buffer);

    [LibraryImport("user32.dll")]
    private static partial int DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial int GdiFlush();
}
