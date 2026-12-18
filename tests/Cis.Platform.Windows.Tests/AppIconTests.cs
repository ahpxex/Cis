using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's icon on its windows (<see cref="WinAppIcon"/>): a picture fitted into the sizes windows ask for, as the
/// system composites icons, and the icon an executable was built with, read from its resources (Explorer's, loaded as
/// data, stands for the app's).
/// </summary>
public sealed class AppIconTests
{
    private static string Explorer => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private static Bitmap Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }
        return new Bitmap(width, height, pixels);
    }

    [Fact]
    public void A_picture_is_fitted_into_the_square_and_centered_keeping_its_proportions()
    {
        // Twice as wide as tall, shrunk: 8 × 4 in rows 2 to 5 of an 8-pixel square, the rest clear.
        var wide = WinAppIcon.Fit(Solid(64, 32, 255, 0, 0, 255), 8);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var alpha = wide[(((y * 8) + x) * 4) + 3];
                Assert.Equal(y is >= 2 and < 6 ? 255 : 0, alpha);
            }
        }
        // Grown, smaller than the square: as large as fits, still centered.
        var tall = WinAppIcon.Fit(Solid(1, 2, 0, 0, 255, 255), 16);
        Assert.Equal(0, tall[(((8 * 16) + 3) * 4) + 3]);
        Assert.Equal(255, tall[(((8 * 16) + 4) * 4) + 3]);
        Assert.Equal(255, tall[(((8 * 16) + 11) * 4) + 3]);
        Assert.Equal(0, tall[(((8 * 16) + 12) * 4) + 3]);
        Assert.Equal(255, tall[(((8 * 16) + 8) * 4) + 2]);
    }

    [Fact]
    public void Icon_pixels_are_bgra_with_straight_alpha()
    {
        Span<uint> bgra = stackalloc uint[3];
        WinAppIcon.WriteIconPixels([10, 20, 30, 40, 255, 128, 0, 255, 0, 0, 0, 0], bgra);
        // 10, 20, 30 of 40: 64, 128, 191 straight.
        Assert.Equal(0x2840_80BFu, bgra[0]);
        Assert.Equal(0xFFFF_8000u, bgra[1]);
        Assert.Equal(0u, bgra[2]);
    }

    [Fact]
    public void Windows_composites_the_icon_made_from_a_picture_as_the_picture_looks()
    {
        // Half-covered white, premultiplied (128 of 255 in every channel): over black it is mid gray, as the picture
        // drawn by a renderer would be. The system reads an icon's pixels as straight alpha: written premultiplied, as
        // the picture has them, it would come out a quarter.
        var icon = WinAppIcon.FromPicture(Solid(4, 4, 128, 128, 128, 128), 4);
        Assert.NotEqual(0, icon);
        try
        {
            var drawn = IconDrawing.DrawOverBlack(icon, 4);
            Assert.InRange(drawn & 0xFFu, 126u, 130u);
        }
        finally
        {
            _ = Taskbar.DestroyIcon(icon);
        }
    }

    [Fact]
    public void An_executable_built_with_an_icon_has_it_installed_at_every_size_asked()
    {
        var module = Toasts.LoadLibraryExW(Explorer, 0, Toasts.LOAD_LIBRARY_AS_DATAFILE | Toasts.LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        Assert.NotEqual(0, module);
        try
        {
            var icons = new WinAppIcon(Explorer, module);
            Assert.True(icons.IsInstalled);
            var small = icons.IconOf(16);
            var large = icons.IconOf(48);
            Assert.NotEqual(0, small);
            Assert.NotEqual(0, large);
            Assert.NotEqual(small, large);
            Assert.Equal(16, IconDrawing.SizeOf(small));
            Assert.Equal(48, IconDrawing.SizeOf(large));
            // Asked again, the same icon: made once for each size.
            Assert.Equal(small, icons.IconOf(16));

            // A picture takes over; the installed icons come back to be destroyed, and come back made anew without it.
            var picture = Solid(32, 32, 0, 0, 255, 255);
            var stale = icons.Set(picture);
            Assert.Equal(2, stale.Length);
            WinAppIcon.Destroy(stale);
            Assert.Equal(24, IconDrawing.SizeOf(icons.IconOf(24)));
            Assert.Same(picture, icons.Picture);
            icons.Reset();
            Assert.Null(icons.Picture);
            Assert.NotEqual(0, icons.IconOf(16));
            icons.Reset();
        }
        finally
        {
            _ = Toasts.FreeLibrary(module);
        }
    }

    [Fact]
    public void Run_by_the_dotnet_host_nothing_is_installed_and_without_a_picture_there_is_no_icon()
    {
        var host = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dotnet.exe");
        var module = Toasts.LoadLibraryExW(Explorer, 0, Toasts.LOAD_LIBRARY_AS_DATAFILE | Toasts.LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        try
        {
            // The host's own icon is the host's, whatever its resources hold.
            var icons = new WinAppIcon(host, module);
            Assert.False(icons.IsInstalled);
            Assert.Equal(0, icons.IconOf(32));
            WinAppIcon.Destroy(icons.Set(Solid(8, 8, 0, 255, 0, 255)));
            Assert.NotEqual(0, icons.IconOf(32));
            icons.Reset();
            Assert.Equal(0, icons.IconOf(32));
        }
        finally
        {
            _ = Toasts.FreeLibrary(module);
        }
    }
}
