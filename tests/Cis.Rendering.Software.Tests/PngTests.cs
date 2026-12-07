using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

public class PngTests
{
    [Fact]
    public void Images_round_trip_through_every_filter()
    {
        // Noise, flat areas and gradients make the encoder choose different filters for different rows.
        var random = new Random(1234);
        int width = 37, height = 23;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                if (y % 3 == 0) random.NextBytes(rgba.AsSpan(i, 4));
                else if (y % 3 == 1) rgba[i] = rgba[i + 1] = rgba[i + 2] = rgba[i + 3] = (byte)(x * 7);
                else rgba[i + 3] = 255;
            }
        }
        var (w, h, decoded) = Png.Decode(Png.Encode(width, height, rgba));
        Assert.Equal((width, height), (w, h));
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void Corrupted_files_are_rejected()
    {
        var png = Png.Encode(2, 2, new byte[16]);
        png[^20] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => Png.Decode(png));
        Assert.Throws<InvalidDataException>(() => Png.Decode([1, 2, 3]));
    }

    [Fact]
    public void Premultiplied_pixels_survive_conversion_to_straight_alpha_and_back()
    {
        // Every valid premultiplied (color, alpha) pair: snapshots store straight alpha but compare premultiplied.
        var bgra = new byte[256 * 256 * 4];
        var count = 0;
        for (var a = 0; a < 256; a++)
        {
            for (var c = 0; c <= a; c++, count++)
            {
                bgra[count * 4] = (byte)c;
                bgra[(count * 4) + 1] = (byte)(a - c);
                bgra[(count * 4) + 2] = (byte)(c / 2);
                bgra[(count * 4) + 3] = (byte)a;
            }
        }
        var back = PixelFormats.StraightRgbaToPremultipliedBgra(PixelFormats.PremultipliedBgraToStraightRgba(bgra));
        Assert.Equal(bgra, back);
    }
}
