using System.Buffers.Binary;
using System.Diagnostics;
using Xunit;

namespace Cis.Testing;

/// <summary>
/// Checks of a sample's app icon files (<c>Cis.Generators app-icons</c>) against the systems' own readers of them,
/// as independent judges of what the generator writes: macOS's <c>iconutil</c> of the <c>.icns</c>, and Windows's
/// <c>LoadImageW</c> of the <c>.ico</c>.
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

    /// <summary>The sizes of the images in an app's <c>.ico</c>, smallest first.</summary>
    private static readonly int[] s_icoSizes = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>
    /// <paramref name="ico"/> holds an image for each size Windows shows an executable's icon at, the largest as PNG and
    /// the rest as bitmaps, each opaque in the middle and see-through at the corners; and Windows, asked for each size,
    /// picks that image and reads from it the pixels it holds: nothing is scaled, and the bitmaps' row order, channel
    /// order and alpha are as Windows takes them.
    /// </summary>
    public static void CheckIco(string ico)
    {
        var bytes = File.ReadAllBytes(ico);
        Assert.True(bytes.Length > 6 && BinaryPrimitives.ReadUInt16LittleEndian(bytes) == 0 && BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2)) == 1,
            "the file starts as an icon file does");
        var entries = IcoEntries(bytes);
        Assert.Equal(s_icoSizes, entries.Select(e => e.Pixels));
        Assert.Equal(entries.Select(e => e.Pixels == 256), entries.Select(e => e.IsPng));
        foreach (var (pixels, _, rgba) in entries)
        {
            var middle = (((pixels / 2) * pixels) + (pixels / 2)) * 4;
            Assert.True(rgba[middle + 3] == 255, $"the {pixels}-pixel image is opaque in the middle");
            Assert.True(rgba[3] == 0, $"the {pixels}-pixel image is see-through at its top left corner");
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("LoadImageW, which reads the icon as Windows does, is on Windows only.");
            return;
        }
        foreach (var (pixels, _, rgba) in entries)
        {
            var (width, height, read) = WindowsIcons.LoadFromFile(ico, pixels);
            Assert.True(width == pixels && height == pixels, $"asked for {pixels} pixels, Windows gave {width}×{height}");
            AssertSamePixels(rgba, read, $"the {pixels}-pixel image");
        }
    }

    /// <summary>
    /// The executable at <paramref name="executable"/>, built for Windows, carries the icon in <paramref name="ico"/>:
    /// the shell, extracting its first icon at each of the sizes it shows one at, gets that size's image of the file.
    /// </summary>
    public static void CheckExecutableIcon(string executable, string ico)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The shell, which reads an executable's icon, is on Windows only.");
            return;
        }
        Assert.True(WindowsIcons.CountInExecutable(executable) >= 1, $"{executable} has an icon");
        foreach (var (pixels, _, rgba) in IcoEntries(File.ReadAllBytes(ico)))
        {
            var (width, height, read) = WindowsIcons.ExtractFromExecutable(executable, pixels);
            Assert.True(width == pixels && height == pixels, $"asked for {pixels} pixels, the shell gave {width}×{height}");
            AssertSamePixels(rgba, read, $"the executable's {pixels}-pixel icon");
        }
    }

    /// <summary>The application manifest the executable at <paramref name="executable"/> carries, as the loader finds it; null when none.</summary>
    public static string? ExecutableManifest(string executable)
    {
        if (OperatingSystem.IsWindows()) return WindowsExecutables.Manifest(executable);
        Assert.Skip("The loader, which reads an executable's manifest, is on Windows only.");
        return null;
    }

    /// <summary>
    /// The subsystem the executable at <paramref name="executable"/> is built for, from its PE header: 2 for a windowed
    /// program (no console window opens for it), 3 for a console program.
    /// </summary>
    public static int ExecutableSubsystem(string executable)
    {
        var bytes = File.ReadAllBytes(executable).AsSpan();
        var header = BinaryPrimitives.ReadInt32LittleEndian(bytes[0x3C..]);
        if (!bytes[header..].StartsWith((ReadOnlySpan<byte>)[(byte)'P', (byte)'E', 0, 0])) throw new InvalidDataException($"{executable} has no PE header");
        // The optional header follows the signature and the 20-byte file header; its subsystem is at 68 in either form.
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[(header + 4 + 20 + 68)..]);
    }

    /// <summary>
    /// <paramref name="read"/> has the opacity of <paramref name="written"/> everywhere and its color wherever it shows:
    /// exactly where opaque, to one level where partly see-through (where a reader may go through premultiplied color).
    /// </summary>
    internal static void AssertSamePixels(byte[] written, byte[] read, string what)
    {
        Assert.Equal(written.Length, read.Length);
        for (var i = 0; i < written.Length; i += 4)
        {
            int alpha = written[i + 3];
            Assert.True(read[i + 3] == alpha, $"pixel {i / 4} of {what} is read with opacity {read[i + 3]}, written with {alpha}");
            if (alpha == 0) continue;
            for (var c = 0; c < 3; c++)
            {
                Assert.True(Math.Abs(read[i + c] - written[i + c]) <= (alpha == 255 ? 0 : 1),
                    $"channel {c} of pixel {i / 4} of {what} is read as {read[i + c]}, written as {written[i + c]} at opacity {alpha}");
            }
        }
    }

    /// <summary>
    /// The images of an <c>.ico</c> file as written: each entry's size and pixels, straight-alpha RGBA, top row first,
    /// decoded from the PNG or the bottom-up 32-bit bitmap it holds.
    /// </summary>
    private static List<(int Pixels, bool IsPng, byte[] Rgba)> IcoEntries(ReadOnlySpan<byte> ico)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(ico[4..]);
        var entries = new List<(int, bool, byte[])>();
        for (var i = 0; i < count; i++)
        {
            var entry = ico.Slice(6 + (16 * i), 16);
            var pixels = entry[0] == 0 ? 256 : entry[0];
            var image = ico.Slice(BinaryPrimitives.ReadInt32LittleEndian(entry[12..]), BinaryPrimitives.ReadInt32LittleEndian(entry[8..]));
            if (image.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']))
            {
                var (width, height, rgba) = Png.Decode(image);
                if (width != pixels || height != pixels) throw new InvalidOperationException($"entry {i} says {pixels} pixels and holds a {width}×{height} PNG");
                entries.Add((pixels, true, rgba));
                continue;
            }
            var headerLength = BinaryPrimitives.ReadInt32LittleEndian(image);
            var colors = image[headerLength..];
            var decoded = new byte[pixels * pixels * 4];
            for (var y = 0; y < pixels; y++)
            {
                var row = colors.Slice((pixels - 1 - y) * pixels * 4, pixels * 4);
                for (var x = 0; x < pixels; x++)
                {
                    var to = ((y * pixels) + x) * 4;
                    decoded[to] = row[(x * 4) + 2];
                    decoded[to + 1] = row[(x * 4) + 1];
                    decoded[to + 2] = row[x * 4];
                    decoded[to + 3] = row[(x * 4) + 3];
                }
            }
            entries.Add((pixels, false, decoded));
        }
        return entries;
    }
}
