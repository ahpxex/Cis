namespace Cis.Rendering.Software.Tests;

/// <summary>
/// <see cref="MaskBlur"/> against the direct convolution it replaced, which wrote the snapshot baselines: every byte it
/// gives must be that one's.
/// </summary>
public class MaskBlurTests
{
    /// <summary>
    /// Masks built to reach each shortcut and each edge: rows repeated in long runs (as between a shape's corners), long
    /// uniform stretches of 0, 255 and other values, nonzero values against every border (so windows are cut), noise,
    /// widths on both sides of the sixteen columns formed together, and one axis without blur.
    /// </summary>
    [Fact]
    public void Blurring_gives_the_bytes_of_the_direct_convolution()
    {
        var random = new Random(5);
        var blur = new MaskBlur();
        for (var round = 0; round < 300; round++)
        {
            int width = random.Next(1, 120), height = random.Next(1, 90);
            var sigmaX = random.Next(5) == 0 ? 0 : (float)(random.NextDouble() * 8);
            var sigmaY = random.Next(5) == 0 ? 0 : (float)(random.NextDouble() * 8);
            int reachX = Reach(sigmaX), reachY = Reach(sigmaY);
            var mask = Mask(random, width, height);
            var expected = (byte[])mask.Clone();
            Direct(expected, width, height, sigmaX, reachX, sigmaY, reachY);
            // Spare bytes past the mask, as in the renderer's grow-only buffer, are left alone.
            var actual = new byte[mask.Length + 7];
            mask.CopyTo(actual, 0);
            blur.Apply(actual, width, height, sigmaX, reachX, sigmaY, reachY);
            Assert.Equal(expected, actual.AsSpan(0, mask.Length).ToArray());
            Assert.All(actual.AsSpan(mask.Length).ToArray(), b => Assert.Equal(0, b));
        }

        static int Reach(float sigma) => sigma > 0.01f ? (int)MathF.Ceiling(3 * sigma) : 0;
    }

    private static byte[] Mask(Random random, int width, int height)
    {
        var mask = new byte[width * height];
        var row = new byte[width];
        for (var y = 0; y < height;)
        {
            for (var x = 0; x < width;)
            {
                var length = Math.Min(width - x, random.Next(3) == 0 ? 1 : random.Next(1, 60));
                var value = random.Next(5) switch { 0 => 0, 1 => 255, 2 => random.Next(256), _ => random.Next(3) == 0 ? random.Next(256) : 0 };
                if (random.Next(6) == 0)
                {
                    for (var i = 0; i < length; i++) row[x + i] = (byte)random.Next(256);
                }
                else
                {
                    row.AsSpan(x, length).Fill((byte)value);
                }
                x += length;
            }
            // The row, repeated: once, or for a long run.
            var repeat = Math.Min(height - y, random.Next(3) == 0 ? random.Next(1, 50) : 1);
            for (var i = 0; i < repeat; i++) row.CopyTo(mask, (y + i) * width);
            y += repeat;
        }
        return mask;
    }

    /// <summary>The blur the renderer used before <see cref="MaskBlur"/>, kept here as the definition.</summary>
    private static void Direct(byte[] coverage, int width, int height, float sigmaX, int reachX, float sigmaY, int reachY)
    {
        var blurred = new float[width * height];
        var kernel = Kernel(sigmaX, reachX);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                int from = Math.Max(0, x - reachX), to = Math.Min(width - 1, x + reachX);
                var acc = 0f;
                for (var i = from; i <= to; i++) acc += coverage[row + i] * kernel[i - x + reachX];
                blurred[row + x] = acc;
            }
        }

        kernel = Kernel(sigmaY, reachY);
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                int from = Math.Max(0, y - reachY), to = Math.Min(height - 1, y + reachY);
                var acc = 0f;
                for (var j = from; j <= to; j++) acc += blurred[(j * width) + x] * kernel[j - y + reachY];
                coverage[(y * width) + x] = (byte)Math.Clamp(acc + 0.5f, 0, 255);
            }
        }

        static float[] Kernel(float sigma, int reach)
        {
            var taps = (2 * reach) + 1;
            var weights = new float[taps];
            if (reach == 0)
            {
                weights[0] = 1;
                return weights;
            }
            var sum = 0f;
            for (var i = 0; i < taps; i++)
            {
                var d = i - reach;
                weights[i] = MathF.Exp(-(d * d) / (2 * sigma * sigma));
                sum += weights[i];
            }
            for (var i = 0; i < taps; i++) weights[i] /= sum;
            return weights;
        }
    }
}
