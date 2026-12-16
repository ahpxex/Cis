using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Cis.Testing;

/// <summary>
/// Windows's own reading of an icon: the system picks the image for a size out of an <c>.ico</c> file or an executable's
/// icon resource, and decodes it, as the shell does to show it. The judge of the icons the generator writes and of the
/// icon a Windows build puts in its executable.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsIcons
{
    private const uint ImageIcon = 1;
    private const uint LoadFromFileFlag = 0x10;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public nint Mask;
        public nint Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public nint Bits;
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int DestroyIcon(nint icon);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int GetIconInfo(nint icon, IconInfo* info);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetObjectW(nint gdiObject, int size, void* buffer);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, void* bits, BitmapInfoHeader* info, uint usage);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint gdiObject);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconExW(string file, int index, nint* large, nint* small, uint icons);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIconsW(string file, int index, int width, int height, nint* icons, uint* ids, uint count, uint flags);

    /// <summary>
    /// The image the system loads from the <c>.ico</c> file at <paramref name="path"/> when asked for
    /// <paramref name="pixels"/> pixels square: its size and straight-alpha RGBA, top row first.
    /// </summary>
    public static (int Width, int Height, byte[] Rgba) LoadFromFile(string path, int pixels)
    {
        var icon = LoadImageW(0, path, ImageIcon, pixels, pixels, LoadFromFileFlag);
        if (icon == 0) throw new InvalidOperationException($"LoadImageW read no {pixels}-pixel icon from {path}: error {Marshal.GetLastPInvokeError()}.");
        try
        {
            return Pixels(icon);
        }
        finally
        {
            _ = DestroyIcon(icon);
        }
    }

    /// <summary>How many icons the executable at <paramref name="path"/> has as resources, as the shell counts them.</summary>
    public static int CountInExecutable(string path) => (int)ExtractIconExW(path, -1, null, null, 0);

    /// <summary>The first icon of the executable at <paramref name="path"/> at <paramref name="pixels"/> pixels, as the shell extracts it.</summary>
    public static (int Width, int Height, byte[] Rgba) ExtractFromExecutable(string path, int pixels)
    {
        nint icon;
        uint id;
        var count = PrivateExtractIconsW(path, 0, pixels, pixels, &icon, &id, 1, 0);
        if (count != 1 || icon == 0) throw new InvalidOperationException($"PrivateExtractIconsW found no {pixels}-pixel icon in {path} (it returned {count}).");
        try
        {
            return Pixels(icon);
        }
        finally
        {
            _ = DestroyIcon(icon);
        }
    }

    /// <summary>
    /// An icon's color image read back as 32-bit pixels. An icon with an alpha channel keeps it in its color bitmap; one
    /// without (all zero) has only the mask, which then gives the opacity.
    /// </summary>
    private static (int Width, int Height, byte[] Rgba) Pixels(nint icon)
    {
        IconInfo info;
        if (GetIconInfo(icon, &info) == 0) throw new InvalidOperationException($"GetIconInfo failed: error {Marshal.GetLastPInvokeError()}.");
        var dc = GetDC(0);
        try
        {
            if (info.Color == 0) throw new InvalidOperationException("The icon is monochrome: it has no color bitmap.");
            Bitmap bitmap;
            if (GetObjectW(info.Color, sizeof(Bitmap), &bitmap) == 0) throw new InvalidOperationException("GetObjectW read nothing of the icon's bitmap.");
            int width = bitmap.Width, height = bitmap.Height;
            var bgra = Read(dc, info.Color, width, height);
            var rgba = new byte[width * height * 4];
            var anyAlpha = false;
            for (var i = 0; i < rgba.Length; i += 4) anyAlpha |= bgra[i + 3] != 0;
            var mask = anyAlpha ? null : Read(dc, info.Mask, width, height);
            for (var i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = bgra[i + 2];
                rgba[i + 1] = bgra[i + 1];
                rgba[i + 2] = bgra[i];
                // The mask is white where the icon is see-through.
                rgba[i + 3] = mask is null ? bgra[i + 3] : (byte)(mask[i] == 0 ? 255 : 0);
            }
            return (width, height, rgba);
        }
        finally
        {
            _ = ReleaseDC(0, dc);
            if (info.Color != 0) _ = DeleteObject(info.Color);
            if (info.Mask != 0) _ = DeleteObject(info.Mask);
        }
    }

    /// <summary>A bitmap's pixels as 32-bit BGRA, top row first.</summary>
    private static byte[] Read(nint dc, nint bitmap, int width, int height)
    {
        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
        };
        var bgra = new byte[width * height * 4];
        // Room for the header and the three color masks GetDIBits may write after it.
        var info = stackalloc byte[sizeof(BitmapInfoHeader) + 16];
        *(BitmapInfoHeader*)info = header;
        fixed (byte* bits = bgra)
        {
            if (GetDIBits(dc, bitmap, 0, (uint)height, bits, (BitmapInfoHeader*)info, DibRgbColors) != height)
                throw new InvalidOperationException($"GetDIBits read fewer than the bitmap's {height} rows.");
        }
        return bgra;
    }
}
