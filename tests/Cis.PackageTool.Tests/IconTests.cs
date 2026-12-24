using System.Buffers.Binary;
using System.Text;
using Cis.Graphics;
using Path = System.IO.Path;

namespace Cis.PackageTool.Tests;

public sealed class IconTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private string Picture(int pixels) => _app.Write($"icon-{pixels}.png", TestApp.Picture(pixels));

    [Fact]
    public void One_picture_makes_the_icon_of_every_platform()
    {
        var output = Path.Combine(_app.Root, "icons");
        Assert.Equal(0, Tool.Run(["icons", Picture(1024), "--out", output], TextWriter.Null, TextWriter.Null));

        // An .icns: each entry its type and length, up to the length its header says.
        var icns = File.ReadAllBytes(Path.Combine(output, "AppIcon.icns"));
        Assert.True(icns.AsSpan().StartsWith("icns"u8));
        Assert.Equal(icns.Length, BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(4)));
        var types = new List<string>();
        for (var at = 8; at < icns.Length; at += BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(at + 4)))
        {
            var type = Encoding.ASCII.GetString(icns, at, 4);
            types.Add(type);
            if (type is "ic04" or "ic05") continue;
            var pixels = PngDecoder.Decode(icns.AsSpan(at + 8, BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(at + 4)) - 8)).Width;
            Assert.Equal(type switch { "ic11" => 32, "ic12" => 64, "ic07" => 128, "ic13" or "ic08" => 256, "ic14" or "ic09" => 512, _ => 1024 }, pixels);
        }
        Assert.Equal(["ic04", "ic11", "ic05", "ic12", "ic07", "ic13", "ic08", "ic14", "ic09", "ic10"], types);

        // An .ico: a directory of the images' sizes and places, 256 written as 0.
        var ico = File.ReadAllBytes(Path.Combine(output, "AppIcon.ico"));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        Assert.Equal([16, 20, 24, 32, 40, 48, 64, 0], Enumerable.Range(0, count).Select(i => (int)ico[6 + (i * 16)]));
        var last = ico.AsSpan(6 + ((count - 1) * 16));
        var large = PngDecoder.Decode(ico.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(last[12..]), BinaryPrimitives.ReadInt32LittleEndian(last[8..])));
        Assert.Equal(256, large.Width);
        // The left half red, the right half see-through, as the picture is.
        Assert.Equal([255, 0, 0, 255], large.Pixels.Slice(((128 * 256) + 40) * 4, 4).ToArray());
        Assert.Equal(0, large.Pixels[(((128 * 256) + 200) * 4) + 3]);

        Assert.Equal(512, PngDecoder.Decode(File.ReadAllBytes(Path.Combine(output, "AppIcon.png"))).Width);
    }

    [Fact]
    public void A_smaller_picture_is_not_blown_up()
    {
        var picture = IconSet.Read(Picture(300));
        Assert.Equal([16, 24, 32, 48, 64, 128, 256], IconSet.Theme(picture).Select(t => t.Pixels));
        Assert.Equal(300, PngDecoder.Decode(IconSet.Png(picture)).Width);
        Assert.DoesNotContain("ic09", Encoding.Latin1.GetString(IconSet.Icns(picture)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_picture_that_is_not_an_icon_says_what_an_icon_needs()
    {
        Assert.Contains("better 1024", Assert.Throws<PackageException>(() => IconSet.Read(Picture(64))).Message, StringComparison.Ordinal);
        var wide = _app.Write("wide.png", PngEncoder.Encode(600, 300, new byte[600 * 300 * 4], System.IO.Compression.CompressionLevel.Fastest));
        Assert.Contains("an icon is square", Assert.Throws<PackageException>(() => IconSet.Read(wide)).Message, StringComparison.Ordinal);
        var text = _app.Write("text.png", "not a picture");
        Assert.Contains("isn't a PNG", Assert.Throws<PackageException>(() => IconSet.Read(text)).Message, StringComparison.Ordinal);
    }
}
