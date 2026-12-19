namespace Cis.Graphics.Tests;

/// <summary>Pixels in the systems' BGRA order, as screen captures hand them over, made into a bitmap's RGBA.</summary>
public sealed class BgraPixelsTests
{
    // A BGRA pixel buffer of width × height pixels in rows of stride bytes: pixel (x, y) is B = x, G = y, R = x + y,
    // A = 255 - x, and the padding past each row's pixels is 0xEE.
    private static byte[] Bgra(int width, int height, int stride)
    {
        var buffer = new byte[stride * height];
        buffer.AsSpan().Fill(0xEE);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * stride) + (x * 4);
                buffer[i] = (byte)x;
                buffer[i + 1] = (byte)y;
                buffer[i + 2] = (byte)(x + y);
                buffer[i + 3] = (byte)(255 - x);
            }
        }
        return buffer;
    }

    [Theory]
    [InlineData(1, 1, 4)]
    [InlineData(3, 2, 12)]
    [InlineData(37, 5, 160)]
    [InlineData(64, 3, 256)]
    public void Bgra_rows_with_padding_become_rgba_rows_of_the_frames_width(int width, int height, int stride)
    {
        var source = Bgra(width, height, stride);
        var frame = new byte[width * height * 4];
        BgraPixels.ToRgba(source, width, height, stride, frame, width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                Assert.Equal(((byte)(x + y), (byte)y, (byte)x, (byte)(255 - x)), (frame[i], frame[i + 1], frame[i + 2], frame[i + 3]));
            }
        }
    }

    [Fact]
    public void A_buffer_smaller_than_the_frame_leaves_the_rest_clear_and_a_larger_one_is_cut()
    {
        var small = Bgra(2, 2, 8);
        var frame = new byte[3 * 3 * 4];
        frame.AsSpan().Fill(0x55);
        BgraPixels.ToRgba(small, 2, 2, 8, frame, 3, 3);
        Assert.Equal((byte)1, frame[(((1 * 3) + 1) * 4) + 1]);
        Assert.All(frame.AsSpan((2 * 3 * 4)..).ToArray(), b => Assert.Equal(0, b));
        Assert.All(frame.AsSpan(8, 4).ToArray(), b => Assert.Equal(0, b));

        var large = Bgra(5, 4, 20);
        var cut = new byte[2 * 2 * 4];
        BgraPixels.ToRgba(large, 5, 4, 20, cut, 2, 2);
        Assert.Equal(((byte)2, (byte)1, (byte)1, (byte)254), (cut[12], cut[13], cut[14], cut[15]));

        Assert.Throws<ArgumentException>(() => BgraPixels.ToRgba(large, 5, 4, 20, new byte[3], 2, 2));
        Assert.Throws<ArgumentException>(() => BgraPixels.ToRgba(large.AsSpan(0, 40), 5, 4, 20, cut, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => BgraPixels.ToRgba(large, 5, 4, 16, cut, 2, 2));
    }

    [Fact]
    public void Red_and_blue_swap_into_another_span_or_in_place_and_back()
    {
        var random = new Random(5);
        var pixels = new byte[4 * 67];
        random.NextBytes(pixels);
        var swapped = new byte[pixels.Length];
        BgraPixels.SwapRedBlue(pixels, swapped);
        for (var i = 0; i < pixels.Length; i += 4)
            Assert.Equal((pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]), (swapped[i], swapped[i + 1], swapped[i + 2], swapped[i + 3]));

        BgraPixels.SwapRedBlue(swapped, swapped);
        Assert.Equal(pixels, swapped);
        Assert.Throws<ArgumentException>(() => BgraPixels.SwapRedBlue(new byte[6], new byte[6]));
        Assert.Throws<ArgumentException>(() => BgraPixels.SwapRedBlue(new byte[8], new byte[4]));
    }
}
