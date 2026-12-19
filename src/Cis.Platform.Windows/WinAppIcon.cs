using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The app's icon on its windows, which the title bar, the taskbar button and Alt+Tab show: the picture the app set
/// while it runs (<see cref="IPlatform.SetApplicationIcon"/>), else the icon its executable was built with (the first
/// icon group of its resources, which <c>Cis.targets</c> puts there from <c>CisWindowsIcon</c>), else none (the
/// system's). Made at each size a window asks for, as the windows' DPI differ, and kept while windows show it.
/// </summary>
/// <remarks>
/// Run by the <c>dotnet</c> host, the executable's icon is the host's, not the app's: none is installed then, as on
/// macOS for an app run outside its bundle.
/// </remarks>
internal sealed unsafe class WinAppIcon
{
    // The icons made, by size in pixels: kept while a window shows them.
    private readonly Dictionary<int, nint> _icons = [];
    private readonly nint _module;
    private readonly byte[]? _installed;
    private Bitmap? _picture;

    /// <param name="executable">The process's executable (null if unknown: nothing is installed).</param>
    /// <param name="module">The executable's module, whose resources hold its icon.</param>
    public WinAppIcon(string? executable, nint module)
    {
        _module = module;
        if (executable is not null && !WinPlatform.IsDotnetHost(executable)) _installed = WinIconResources.FirstGroup(module);
    }

    /// <summary>The process's: its executable, and the icon in its resources.</summary>
    public static WinAppIcon OfProcess() => new(Environment.ProcessPath, Kernel32.GetModuleHandleW(null));

    /// <summary>Whether the executable was built with an icon of its own.</summary>
    public bool IsInstalled => _installed is not null;

    /// <summary>The picture set while the app runs; null for the installed icon.</summary>
    public Bitmap? Picture => _picture;

    /// <summary>
    /// The icon <paramref name="size"/> pixels square: the picture fitted and centered, or the installed icon's image
    /// nearest the size scaled to it; 0 when there is neither (the window shows the system's).
    /// </summary>
    public nint IconOf(int size)
    {
        if (size <= 0) return 0;
        if (_icons.TryGetValue(size, out var made)) return made;
        var icon = _picture is { } picture ? FromPicture(picture, size) : _installed is { } group ? FromResources(group, size) : 0;
        if (icon != 0) _icons[size] = icon;
        return icon;
    }

    /// <summary>
    /// Shows <paramref name="picture"/> from now on (null: the installed icon). Returns the icons made before, which the
    /// caller destroys (<see cref="Destroy"/>) once no window shows them any more.
    /// </summary>
    public nint[] Set(Bitmap? picture)
    {
        _picture = picture;
        var stale = _icons.Values.ToArray();
        _icons.Clear();
        return stale;
    }

    /// <summary>Destroys icons given back by <see cref="Set"/>.</summary>
    public static void Destroy(ReadOnlySpan<nint> icons)
    {
        foreach (var icon in icons) _ = DestroyIcon(icon);
    }

    /// <summary>
    /// The installed icon from now on, with every icon made destroyed: for the end of a run, once its windows are gone,
    /// so the next starts as the app was installed.
    /// </summary>
    public void Reset() => Destroy(Set(null));

    private nint FromResources(byte[] group, int size)
    {
        int id;
        fixed (byte* directory = group)
            id = LookupIconIdFromDirectoryEx(directory, 1, size, size, 0);
        if (id <= 0 || id > ushort.MaxValue || WinIconResources.Resource(_module, (ushort)id, Toasts.RT_ICON) is not { } image) return 0;
        fixed (byte* bits = image)
            return CreateIconFromResourceEx(bits, (uint)image.Length, 1, 0x00030000, size, size, 0);
    }

    /// <summary><paramref name="picture"/> fitted into a <paramref name="size"/>-pixel square and centered, as an icon.</summary>
    internal static nint FromPicture(Bitmap picture, int size)
    {
        var pixels = Fit(picture, size);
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
        var color = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        // The mask is all zeros: the color bitmap's alpha says what shows.
        var maskBits = new byte[(size + 15) / 16 * 2 * size];
        nint mask;
        fixed (byte* zero = maskBits)
            mask = Gdi32.CreateBitmap(size, size, 1, 1, zero);
        try
        {
            if (color == 0 || mask == 0) return 0;
            WriteIconPixels(pixels, new Span<uint>(bits, size * size));
            var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(&info);
        }
        finally
        {
            if (color != 0) _ = Gdi32.DeleteObject(color);
            if (mask != 0) _ = Gdi32.DeleteObject(mask);
        }
    }

    /// <summary>
    /// Premultiplied RGBA pixels as an icon's color bitmap has them: BGRA with straight alpha, as an <c>.ico</c> file's
    /// are, which the system reads them as (drawn, a half-covered white premultiplied would come out a quarter over
    /// black: the tests check how it composites).
    /// </summary>
    internal static void WriteIconPixels(ReadOnlySpan<byte> premultipliedRgba, Span<uint> bgra)
    {
        for (var i = 0; i < bgra.Length; i++)
        {
            var p = premultipliedRgba.Slice(i * 4, 4);
            bgra[i] = StraightPixel(p[0], p[1], p[2], p[3]);
        }
    }

    /// <summary>A premultiplied color as an icon's BGRA pixel, its channels divided by its alpha (rounded to nearest).</summary>
    internal static uint StraightPixel(byte r, byte g, byte b, byte a)
    {
        if (a == 0) return 0;
        uint Straight(byte c) => (uint)Math.Min(255, ((c * 255) + (a / 2)) / a);
        return Straight(b) | (Straight(g) << 8) | (Straight(r) << 16) | ((uint)a << 24);
    }

    /// <summary>
    /// <paramref name="picture"/>'s premultiplied RGBA pixels fitted into a <paramref name="size"/>-pixel square and
    /// centered, keeping its proportions: shrunk by area averaging (<see cref="BitmapScaler"/>), grown bilinearly.
    /// </summary>
    internal static byte[] Fit(Bitmap picture, int size)
    {
        var fit = Math.Min((double)size / picture.Width, (double)size / picture.Height);
        var width = Math.Clamp((int)Math.Round(picture.Width * fit), 1, size);
        var height = Math.Clamp((int)Math.Round(picture.Height * fit), 1, size);
        var scaled = width <= picture.Width && height <= picture.Height
            ? BitmapScaler.Downscale(picture, width, height).Pixels.ToArray()
            : Grow(picture, width, height);
        var square = new byte[size * size * 4];
        var left = (size - width) / 2;
        var top = (size - height) / 2;
        for (var y = 0; y < height; y++)
            scaled.AsSpan(y * width * 4, width * 4).CopyTo(square.AsSpan((((top + y) * size) + left) * 4));
        return square;
    }

    // Bilinear, on the premultiplied bytes, sampling at the centers of the result's pixels.
    private static byte[] Grow(Bitmap picture, int width, int height)
    {
        var source = picture.Pixels;
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var sy = Math.Clamp(((y + 0.5) * picture.Height / height) - 0.5, 0, picture.Height - 1);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, picture.Height - 1);
            var fy = sy - y0;
            for (var x = 0; x < width; x++)
            {
                var sx = Math.Clamp(((x + 0.5) * picture.Width / width) - 0.5, 0, picture.Width - 1);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, picture.Width - 1);
                var fx = sx - x0;
                for (var c = 0; c < 4; c++)
                {
                    var top = (source[(((y0 * picture.Width) + x0) * 4) + c] * (1 - fx)) + (source[(((y0 * picture.Width) + x1) * 4) + c] * fx);
                    var bottom = (source[(((y1 * picture.Width) + x0) * 4) + c] * (1 - fx)) + (source[(((y1 * picture.Width) + x1) * 4) + c] * fx);
                    result[(((y * width) + x) * 4) + c] = (byte)Math.Round((top * (1 - fy)) + (bottom * fy));
                }
            }
        }
        return result;
    }
}
