using System.IO.Compression;

namespace Cis.Graphics.Tests;

public class PngEncoderTests
{
    /// <summary>
    /// Each filter's loop writes what PNG's per-byte definition gives and scores it the same, with the row above and
    /// without (the first row), down to a row of one pixel: the loops are only faster, the files the same bytes.
    /// </summary>
    [Fact]
    public void The_filters_write_and_score_what_their_definition_gives()
    {
        var random = new Random(7);
        foreach (var pixels in new[] { 1, 2, 3, 17, 64, 301 })
        {
            var row = new byte[pixels * 4];
            var previous = new byte[pixels * 4];
            for (var round = 0; round < 20; round++)
            {
                random.NextBytes(row);
                random.NextBytes(previous);
                // Smooth rows too, where the filters' outputs are small and the scores close.
                if (round % 2 == 1)
                {
                    for (var i = 4; i < row.Length; i++) row[i] = (byte)(row[i - 4] + (random.Next(5) - 2));
                }
                foreach (var above in new[] { previous, [] })
                {
                    for (byte filter = 0; filter <= 4; filter++)
                    {
                        var expected = new byte[row.Length];
                        var expectedScore = Reference(filter, row, above, expected);
                        var actual = new byte[row.Length + 3];
                        var score = PngEncoder.Filter(filter, row, above, actual);
                        Assert.Equal(expected, actual[..row.Length]);
                        Assert.Equal(expectedScore, score);
                        Assert.Equal([0, 0, 0], actual[row.Length..]);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.Fastest)]
    public void A_bitmap_encoded_decodes_as_its_pixels_whatever_their_cover(CompressionLevel compression)
    {
        var random = new Random(11);
        var straight = new byte[37 * 23 * 4];
        random.NextBytes(straight);
        for (var i = 3; i < straight.Length; i += 16) straight[i] = 0;
        for (var i = 7; i < straight.Length; i += 16) straight[i] = 255;
        var bitmap = Bitmap.FromStraightRgba(37, 23, straight);
        var decoded = PngDecoder.Decode(PngEncoder.Encode(bitmap, compression));
        Assert.Equal((37, 23), (decoded.Width, decoded.Height));
        Assert.Equal(bitmap.Pixels.ToArray(), decoded.Pixels.ToArray());
    }

    /// <summary>PNG's filter types as the specification writes them, a byte at a time, and the sum of absolute differences.</summary>
    private static long Reference(byte filter, ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var hasPrevious = !previous.IsEmpty;
        long score = 0;
        for (var i = 0; i < row.Length; i++)
        {
            int left = i >= 4 ? row[i - 4] : 0, up = hasPrevious ? previous[i] : 0, upLeft = hasPrevious && i >= 4 ? previous[i - 4] : 0;
            var predicted = filter switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, upLeft),
                _ => 0,
            };
            output[i] = (byte)(row[i] - predicted);
            score += Math.Abs((int)(sbyte)output[i]);
        }
        return score;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
