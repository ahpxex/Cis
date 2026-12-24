using System.IO.Compression;
using Cis.Graphics;

namespace Cis.PackageTool;

/// <summary>
/// The icon files of every platform from one square picture: an <c>.icns</c> for a macOS bundle, an <c>.ico</c> for a
/// Windows executable, and a PNG for Linux and for the app to show while it runs. A picture smaller than a size isn't
/// blown up into it: the sizes above the picture's own are left out, except that there is always one.
/// </summary>
internal static class IconSet
{
    /// <summary>The PNG's size: what the app loads as it runs, and what Linux's sizes are scaled from.</summary>
    public const int PngSize = 512;

    /// <summary>The smallest picture taken: the icon a Windows desktop and a Linux launcher show is 256 pixels.</summary>
    public const int LeastSize = 256;

    /// <summary>
    /// The images of an <c>.icns</c>, as <c>iconutil</c> writes them: 16 and 32 points at one and two pixels to the
    /// point, then 128, 256 and 512. macOS reads the two smallest only as uncompressed ARGB (<c>ic04</c>, <c>ic05</c>),
    /// so they are; the rest are PNG.
    /// </summary>
    private static readonly (string Type, int Pixels, bool Png)[] s_icnsEntries =
    [
        ("ic04", 16, false), ("ic11", 32, true), ("ic05", 32, false), ("ic12", 64, true), ("ic07", 128, true),
        ("ic13", 256, true), ("ic08", 256, true), ("ic14", 512, true), ("ic09", 512, true), ("ic10", 1024, true),
    ];

    /// <summary>
    /// The images of an <c>.ico</c>: the sizes the Windows shell shows an executable's icon at across display scales,
    /// small (16 to 32), large (32 to 64) and extra large (256). The 256-pixel image is PNG, the rest uncompressed
    /// 32-bit bitmaps, as Microsoft's icon guidelines give them.
    /// </summary>
    private static readonly int[] s_icoSizes = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>The sizes icon themes have folders for (hicolor's), which a Linux package installs the icon in.</summary>
    private static readonly int[] s_themeSizes = [16, 24, 32, 48, 64, 128, 256, 512];

    /// <summary>Reads the picture, which must be square and at least <see cref="LeastSize"/> pixels across.</summary>
    public static Bitmap Read(string path)
    {
        Bitmap bitmap;
        try
        {
            bitmap = PngDecoder.Decode(File.ReadAllBytes(path));
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException($"{path} isn't a PNG picture that can be read: {ex.Message}", ex);
        }
        if (bitmap.Width != bitmap.Height) throw new PackageException($"{path} is {bitmap.Width} by {bitmap.Height} pixels: an icon is square.");
        if (bitmap.Width < LeastSize) throw new PackageException($"{path} is {bitmap.Width} pixels across: an icon needs {LeastSize}, better 1024, to be sharp where it is shown large.");
        return bitmap;
    }

    /// <summary>An <c>.icns</c>, from <paramref name="render"/>'s straight-alpha RGBA at a size in pixels.</summary>
    public static byte[] Icns(Func<int, byte[]> render, int largest = int.MaxValue)
    {
        var images = new Dictionary<int, byte[]>();
        byte[] Image(int pixels) => images.TryGetValue(pixels, out var rgba) ? rgba : images[pixels] = render(pixels);
        return PackageTool.Icns.Write(s_icnsEntries.Where(e => e.Pixels <= largest).Select(e =>
            (e.Type, e.Png ? PngEncoder.Encode(e.Pixels, e.Pixels, Image(e.Pixels), CompressionLevel.SmallestSize) : PackageTool.Icns.Argb(Image(e.Pixels)))));
    }

    /// <summary>An <c>.ico</c>, from <paramref name="render"/>'s straight-alpha RGBA at a size in pixels.</summary>
    public static byte[] Ico(Func<int, byte[]> render) => PackageTool.Ico.Write(s_icoSizes.Select(pixels =>
    {
        var rgba = render(pixels);
        return (pixels, pixels == 256 ? PngEncoder.Encode(pixels, pixels, rgba, CompressionLevel.SmallestSize) : PackageTool.Ico.Bitmap(pixels, rgba));
    }));

    public static byte[] Icns(Bitmap picture) => Icns(pixels => Straight(Scaled(picture, pixels)), picture.Width);

    public static byte[] Ico(Bitmap picture) => Ico(pixels => Straight(Scaled(picture, pixels)));

    /// <summary>The picture as a PNG of at most <paramref name="pixels"/>.</summary>
    public static byte[] Png(Bitmap picture, int pixels = PngSize) => PngEncoder.Encode(Scaled(picture, Math.Min(pixels, picture.Width)), CompressionLevel.SmallestSize);

    /// <summary>The picture in each size of an icon theme it is large enough for, with its size.</summary>
    public static IEnumerable<(int Pixels, byte[] Png)> Theme(Bitmap picture) => s_themeSizes.Where(s => s <= picture.Width).Select(s => (s, Png(picture, s)));

    private static Bitmap Scaled(Bitmap picture, int pixels) => pixels == picture.Width ? picture : BitmapScaler.Downscale(picture, pixels, pixels);

    /// <summary>The picture's pixels with their alpha taken back out of their colors, as an icon file holds them.</summary>
    private static byte[] Straight(Bitmap bitmap)
    {
        var rgba = bitmap.Pixels.ToArray();
        for (var i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            if (a is 0 or 255) continue;
            for (var c = 0; c < 3; c++) rgba[i + c] = (byte)Math.Min(255, ((rgba[i + c] * 255) + (a / 2)) / a);
        }
        return rgba;
    }
}
