using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// The pictures Explorer shows files by (<see cref="IFileImages"/>), from the shell's image factory
/// (<c>IShellItemImageFactory</c>): an item's icon, and the thumbnail its type's handler makes, kept in Explorer's cache.
/// </summary>
/// <remarks>Windows has no preview panel an app can show files in: Explorer's preview pane is Explorer's.</remarks>
internal sealed unsafe class WinFileImages(Dispatcher dispatcher, Func<WinShellWorker> shell) : IFileImages
{
    public bool CanShowPreview => false;

    public bool ShowPreview(IReadOnlyList<string> paths)
    {
        _ = IFileImages.CheckPreview(paths);
        dispatcher.VerifyAccess();
        return false;
    }

    public void ClosePreview() => dispatcher.VerifyAccess();

    public Task<Bitmap?> GetIconAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        return GetItemIconAsync(path, pixels);
    }

    public Task<Bitmap?> GetThumbnailAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        dispatcher.VerifyAccess();
        return dispatcher.Complete(shell().Run(() => File.Exists(path) ? ImageOf(path, pixels, Shell32.SIIGBF_THUMBNAILONLY) : null));
    }

    /// <summary>The icon of the shell's item named <paramref name="name"/>: a full path, or a place of the shell (<c>shell:AppsFolder\…</c>).</summary>
    internal Task<Bitmap?> GetItemIconAsync(string name, int pixels)
    {
        dispatcher.VerifyAccess();
        return dispatcher.Complete(shell().Run(() => ImageOf(name, pixels, Shell32.SIIGBF_ICONONLY)));
    }

    /// <summary>The picture of the item named <paramref name="name"/> within a square of <paramref name="pixels"/>; null for no item, or none. On a thread with COM.</summary>
    internal static Bitmap? ImageOf(string name, int pixels, uint flags)
    {
        var iid = IShellItemImageFactory.IID;
        IShellItemImageFactory* factory = null;
        if (FileDialogs.SHCreateItemFromParsingName(name, 0, &iid, (void**)&factory) < 0 || factory is null) return null;
        nint bitmap = 0;
        try
        {
            return factory->GetImage(new Shell32.SIZE { cx = pixels, cy = pixels }, flags, &bitmap) < 0 || bitmap == 0 ? null : BitmapOf(bitmap);
        }
        finally
        {
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            Com.Release(ref factory);
        }
    }

    /// <summary>The pixels of <paramref name="handle"/>, a GDI bitmap; null where they can't be read.</summary>
    private static Bitmap? BitmapOf(nint handle)
    {
        Gdi32.BITMAP about;
        if (Gdi32.GetObjectW(handle, sizeof(Gdi32.BITMAP), &about) == 0 || about.bmWidth < 1 || about.bmHeight == 0) return null;
        var (width, height) = (about.bmWidth, Math.Abs(about.bmHeight));
        // Rows from the top, whichever way the bitmap has them.
        var header = new Gdi32.BITMAPINFOHEADER { biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32, biCompression = Gdi32.BI_RGB };
        var pixels = new byte[checked(width * height * 4)];
        var dc = Gdi32.CreateCompatibleDC(0);
        if (dc == 0) return null;
        try
        {
            fixed (byte* bits = pixels)
            {
                if (Gdi32.GetDIBits(dc, handle, 0, (uint)height, bits, &header, Gdi32.DIB_RGB_COLORS) != height) return null;
            }
        }
        finally
        {
            _ = Gdi32.DeleteDC(dc);
        }
        ToPremultipliedRgba(pixels, hasAlpha: about.bmBitsPixel == 32);
        return new Bitmap(width, height, pixels);
    }

    /// <summary>
    /// The shell's BGRA pixels as Cis's, in place: its icons are premultiplied; a thumbnail without transparency has no
    /// alpha at all (every one 0, or a bitmap of fewer bits), so it is opaque; and a handler that gives straight alpha,
    /// against the shell's word, is told by a color above its alpha, which no premultiplied pixel has.
    /// </summary>
    internal static void ToPremultipliedRgba(Span<byte> bgra, bool hasAlpha)
    {
        var (any, straight) = (false, false);
        for (var i = 0; i < bgra.Length && hasAlpha; i += 4)
        {
            any |= bgra[i + 3] != 0;
            straight |= Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2])) > bgra[i + 3];
        }
        var opaque = !any;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var (blue, green, red, alpha) = (bgra[i], bgra[i + 1], bgra[i + 2], opaque ? (byte)255 : bgra[i + 3]);
            if (straight && !opaque) (red, green, blue) = (Times(red, alpha), Times(green, alpha), Times(blue, alpha));
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (red, green, blue, alpha);
        }
    }

    private static byte Times(byte color, byte alpha) => (byte)(((color * alpha) + 127) / 255);
}
