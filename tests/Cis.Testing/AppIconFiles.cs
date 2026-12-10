using System.Buffers.Binary;
using System.Diagnostics;
using Xunit;

namespace Cis.Testing;

/// <summary>
/// Checks of a sample's app icon files (<c>Cis.Generators app-icons</c>) against macOS's own reader of them,
/// <c>iconutil</c>, as an independent judge of the <c>.icns</c> the generator writes.
/// </summary>
public static class AppIconFiles
{
    /// <summary>The images <c>iconutil</c> unpacks from an icon set for a bundle, with the pixels each has.</summary>
    private static readonly (string Name, int Pixels)[] s_images =
    [
        ("icon_16x16.png", 16), ("icon_16x16@2x.png", 32), ("icon_32x32.png", 32), ("icon_32x32@2x.png", 64),
        ("icon_128x128.png", 128), ("icon_128x128@2x.png", 256), ("icon_256x256.png", 256), ("icon_256x256@2x.png", 512),
        ("icon_512x512.png", 512), ("icon_512x512@2x.png", 1024),
    ];

    /// <summary>
    /// <paramref name="icns"/> unpacks into every size a bundle's icon has, each as large as it says; the 32-pixel
    /// image kept as uncompressed ARGB (as macOS reads the smallest sizes) shows the same as the one kept as PNG; and
    /// <paramref name="png"/>, the picture the app sets while it runs, is the icon's 512-pixel image.
    /// </summary>
    public static void Check(string icns, string png)
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("iconutil, which reads the icon as macOS does, is on macOS only.");
        var bytes = File.ReadAllBytes(icns);
        Assert.True("icns"u8.SequenceEqual(bytes.AsSpan(0, 4)), "the file starts as an icns does");
        Assert.Equal(bytes.Length, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4)));

        var folder = Directory.CreateTempSubdirectory("cis-icon-");
        try
        {
            var set = System.IO.Path.Combine(folder.FullName, "icon.iconset");
            using (var process = Process.Start(new ProcessStartInfo("iconutil", ["-c", "iconset", icns, "-o", set]) { RedirectStandardError = true })!)
            {
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, $"iconutil read the icon: {error}");
            }
            var images = new Dictionary<string, byte[]>();
            foreach (var (name, pixels) in s_images)
            {
                var (width, height, rgba) = Png.Decode(File.ReadAllBytes(System.IO.Path.Combine(set, name)));
                Assert.True(width == pixels && height == pixels, $"{name} is {pixels} pixels square (it is {width}×{height})");
                Assert.Contains(rgba.Where((_, i) => i % 4 == 3), alpha => alpha == 255);
                images[name] = rgba;
            }
            CheckArgbReadsAsPng(images["icon_32x32.png"], images["icon_16x16@2x.png"]);
            Assert.Equal(Png.Decode(File.ReadAllBytes(png)).Rgba, images["icon_256x256@2x.png"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The 32-pixel image kept as ARGB (unpacked as <paramref name="fromArgb"/>) holds what the one kept as PNG
    /// (<paramref name="fromPng"/>) does: the same opacity, and the same color where opaque. Where see-through,
    /// <c>iconutil</c> takes ARGB's color as premultiplied and divides it by the opacity as it unpacks, while AppKit,
    /// which shows the icon, takes it straight (an <c>NSImage</c> of the file reads both 32-pixel images alike), as the
    /// generator writes it: so there <paramref name="fromArgb"/> is the straight color so divided, up to 255.
    /// </summary>
    private static void CheckArgbReadsAsPng(byte[] fromArgb, byte[] fromPng)
    {
        for (var i = 0; i < fromPng.Length; i += 4)
        {
            int alpha = fromPng[i + 3];
            Assert.True(fromArgb[i + 3] == alpha, $"pixel {i / 4} of the ARGB image has the opacity of the PNG one");
            if (alpha == 0) continue;
            for (var c = 0; c < 3; c++)
            {
                var expected = alpha == 255 ? fromPng[i + c] : Math.Min(255, ((fromPng[i + c] * 255) + (alpha / 2)) / alpha);
                Assert.True(Math.Abs(fromArgb[i + c] - expected) <= 1,
                    $"channel {c} of pixel {i / 4} of the ARGB image is {fromArgb[i + c]}, of the PNG one {fromPng[i + c]} at opacity {alpha}");
            }
        }
    }
}
