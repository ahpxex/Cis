namespace Cis.Pdf;

/// <summary>
/// A separable Gaussian blur of a coverage mask, in place, pixels outside it counting as empty: the blur box shadows
/// are drawn with (<see cref="Cis.Graphics.DrawingContext.DrawBoxShadow"/>), its weights
/// <c>exp(-d² / 2σ²)</c> out to <c>⌈3σ⌉</c> pixels, normalized, as the renderers take them.
/// </summary>
internal static class GaussianBlur
{
    public static void Apply(byte[] coverage, int width, int height, float sigma)
    {
        if (sigma <= 0.01f) return;
        var reach = (int)MathF.Ceiling(3 * sigma);
        var kernel = new float[(2 * reach) + 1];
        var sum = 0f;
        for (var i = 0; i < kernel.Length; i++)
        {
            var d = i - reach;
            kernel[i] = MathF.Exp(-(d * d) / (2 * sigma * sigma));
            sum += kernel[i];
        }
        for (var i = 0; i < kernel.Length; i++) kernel[i] /= sum;

        var rows = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                int from = Math.Max(0, x - reach), to = Math.Min(width - 1, x + reach);
                var acc = 0f;
                for (var i = from; i <= to; i++) acc += coverage[row + i] * kernel[i - x + reach];
                rows[row + x] = acc;
            }
        }
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                int from = Math.Max(0, y - reach), to = Math.Min(height - 1, y + reach);
                var acc = 0f;
                for (var i = from; i <= to; i++) acc += rows[(i * width) + x] * kernel[i - y + reach];
                coverage[(y * width) + x] = (byte)Math.Clamp(MathF.Round(acc), 0, 255);
            }
        }
    }
}
