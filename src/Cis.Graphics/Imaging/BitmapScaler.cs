using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// Shrinks bitmaps by area averaging (each pixel of the result is the mean of the source area it covers, partly covered
/// source pixels weighted by how much of them it covers) and grows them with a smooth cubic (<see cref="Resize"/>).
/// </summary>
/// <remarks>
/// <para>
/// Renderers sample bitmaps bilinearly, which reads four source pixels for each one drawn: a bitmap drawn at less than
/// about half its size skips pixels and shimmers or loses thin lines. Shrinking it to the device pixels it is drawn
/// at first (off the UI thread, once) keeps every source pixel in the result, and keeps a much smaller bitmap alive.
/// </para>
/// <para>
/// The mean is taken of the premultiplied, sRGB-encoded bytes, the values renderers sample, so a transparent pixel adds
/// nothing to its neighbors' color and the result looks like the source drawn smaller. It is exact: weights are whole
/// numbers (positions are measured in units of 1 / (source size × result size)), and each mean is rounded to the
/// nearest byte, halves up.
/// </para>
/// </remarks>
public static class BitmapScaler
{
    /// <summary>
    /// <paramref name="source"/> shrunk to <paramref name="width"/> × <paramref name="height"/>, which are no larger
    /// than it (one side may stay the same); the same size gives a copy.
    /// </summary>
    public static Bitmap Downscale(Bitmap source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (width < 1 || height < 1 || width > source.Width || height > source.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"A {source.Width} × {source.Height} bitmap shrinks to at least 1 × 1 and at most its own size, not {width} × {height}.");
        }
        return Bitmap.Create(width, height, (source, width, height), static (pixels, state) =>
            Shrink(state.source.Pixels, state.source.Width, state.source.Height, state.source.Stride, pixels, state.width, state.height, state.width * 4));
    }

    /// <summary>
    /// <paramref name="source"/> at <paramref name="width"/> × <paramref name="height"/>, whichever way each side
    /// changes: a side that gets shorter is averaged as <see cref="Downscale(Bitmap, int, int)"/> does it, one that gets
    /// longer interpolated through the pixels with Catmull and Rom's cubic, which keeps edges sharper than the bilinear
    /// sampling renderers grow a bitmap with. The same size gives the source itself.
    /// </summary>
    public static Bitmap Resize(Bitmap source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (width == source.Width && height == source.Height) return source;
        int shrunkWidth = Math.Min(width, source.Width), shrunkHeight = Math.Min(height, source.Height);
        if (shrunkWidth != source.Width || shrunkHeight != source.Height) source = Downscale(source, shrunkWidth, shrunkHeight);
        if (width == source.Width && height == source.Height) return source;
        return Bitmap.Create(width, height, (source, width, height), static (pixels, state) => Grow(state.source, pixels, state.width, state.height));
    }

    /// <summary>
    /// As <see cref="Downscale(Bitmap, int, int)"/>, writing the result's premultiplied RGBA pixels into
    /// <paramref name="output"/> (<c>width * height * 4</c> bytes) instead of a new bitmap: into a frame of a
    /// <see cref="BitmapPool"/>, say.
    /// </summary>
    public static void Downscale(Bitmap source, int width, int height, Span<byte> output)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (width < 1 || height < 1 || width > source.Width || height > source.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"A {source.Width} × {source.Height} bitmap shrinks to at least 1 × 1 and at most its own size, not {width} × {height}.");
        }
        if (output.Length != (long)width * height * 4) throw new ArgumentException("The output's size does not match the dimensions.", nameof(output));
        Shrink(source.Pixels, source.Width, source.Height, source.Stride, output, width, height, width * 4);
    }

    /// <summary>
    /// As <see cref="Downscale(Bitmap, int, int, Span{byte})"/>, from pixels that aren't a bitmap's: four bytes a pixel
    /// in rows <paramref name="sourceStride"/> bytes apart (a texture mapped to read, say), into rows
    /// <paramref name="outputStride"/> bytes apart (part of a larger image). The channels are averaged each on its own,
    /// so their order is the source's: BGRA comes out BGRA. Steady use allocates nothing.
    /// </summary>
    public static void Downscale(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourceStride, Span<byte> output, int width, int height, int outputStride)
    {
        if (sourceWidth < 1 || sourceHeight < 1) throw new ArgumentOutOfRangeException(nameof(sourceWidth), $"A source is at least 1 × 1, not {sourceWidth} × {sourceHeight}.");
        if (width < 1 || height < 1 || width > sourceWidth || height > sourceHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"A {sourceWidth} × {sourceHeight} image shrinks to at least 1 × 1 and at most its own size, not {width} × {height}.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStride, sourceWidth * 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputStride, width * 4);
        if (source.Length < ((long)(sourceHeight - 1) * sourceStride) + (sourceWidth * 4)) throw new ArgumentException("The source is shorter than its rows.", nameof(source));
        if (output.Length < ((long)(height - 1) * outputStride) + (width * 4)) throw new ArgumentException("The output is shorter than its rows.", nameof(output));
        Shrink(source, sourceWidth, sourceHeight, sourceStride, output, width, height, outputStride);
    }

    /// <summary>
    /// <paramref name="template"/>'s coverage (its alpha) fitted into a square of <paramref name="size"/> pixels and
    /// centered in it, one byte a pixel, rows <paramref name="size"/> bytes apart: shrunk by area averaging, or grown
    /// bilinearly (edges clamped). For a template icon (a status item's) a system bar draws in its own color.
    /// </summary>
    public static byte[] FitAlpha(Bitmap template, int size)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var fit = Math.Min((double)size / template.Width, (double)size / template.Height);
        var width = Math.Clamp((int)Math.Round(template.Width * fit), 1, size);
        var height = Math.Clamp((int)Math.Round(template.Height * fit), 1, size);
        var shrinks = width <= template.Width && height <= template.Height;
        var source = shrinks ? Downscale(template, width, height) : template;
        var pixels = source.Pixels;
        var result = new byte[size * size];
        var left = (size - width) / 2;
        var top = (size - height) / 2;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                result[((top + y) * size) + left + x] = shrinks ? pixels[(((y * width) + x) * 4) + 3] : SampleAlpha(template, ((x + 0.5) / fit) - 0.5, ((y + 0.5) / fit) - 0.5);
            }
        }
        return result;
    }

    /// <summary><paramref name="bitmap"/>'s alpha at (<paramref name="x"/>, <paramref name="y"/>) in its pixels, bilinearly, edges clamped.</summary>
    private static byte SampleAlpha(Bitmap bitmap, double x, double y)
    {
        var pixels = bitmap.Pixels;
        x = Math.Clamp(x, 0, bitmap.Width - 1);
        y = Math.Clamp(y, 0, bitmap.Height - 1);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, bitmap.Width - 1);
        var y1 = Math.Min(y0 + 1, bitmap.Height - 1);
        var width = bitmap.Width;
        var fx = x - x0;
        var fy = y - y0;
        var top = (pixels[(((y0 * width) + x0) * 4) + 3] * (1 - fx)) + (pixels[(((y0 * width) + x1) * 4) + 3] * fx);
        var bottom = (pixels[(((y1 * width) + x0) * 4) + 3] * (1 - fx)) + (pixels[(((y1 * width) + x1) * 4) + 3] * fx);
        return (byte)Math.Round((top * (1 - fy)) + (bottom * fy));
    }

    /// <summary>
    /// The largest size with <paramref name="width"/> × <paramref name="height"/>'s proportions (rounded to whole
    /// pixels, at least one) that fits in <paramref name="maxWidth"/> × <paramref name="maxHeight"/>, and is no larger
    /// than the size itself.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int maxWidth, int maxHeight)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width), $"A size is at least 1 × 1, not {width} × {height}.");
        if (maxWidth < 1 || maxHeight < 1) throw new ArgumentOutOfRangeException(nameof(maxWidth), $"A size is at least 1 × 1, not {maxWidth} × {maxHeight}.");
        if (width <= maxWidth && height <= maxHeight) return (width, height);
        // Whichever side is more constrained sets the scale; the other is rounded, so the proportions hold to a pixel.
        if ((long)maxWidth * height <= (long)maxHeight * width)
            return (maxWidth, (int)Math.Clamp(((2L * height * maxWidth) + width) / (2L * width), 1, maxHeight));
        return ((int)Math.Clamp(((2L * width * maxHeight) + height) / (2L * height), 1, maxWidth), maxHeight);
    }

    /// <summary>
    /// Writes the area means into <paramref name="output"/>. Along an axis of source length S and result length D, the
    /// result's pixel x covers [x·S, (x+1)·S) and the source's pixel i covers [i·D, (i+1)·D), in the same units; their
    /// overlap is the weight, and the weights of one result pixel add up to S. As D ≤ S, a source pixel overlaps at most
    /// two result pixels, so the source is read once, row by row.
    /// </summary>
    private static void Shrink(ReadOnlySpan<byte> pixels, int sourceWidth, int sourceHeight, int stride, Span<byte> output, int width, int height, int outputStride)
    {
        // One source row averaged across (unnormalized: each sum's weights add up to sourceWidth), and the sums of the
        // result row being built (weights add up to sourceWidth × sourceHeight); lent, as a recording shrinks every frame.
        var length = width * 4;
        var acrossArray = ArrayPool<long>.Shared.Rent(length);
        var sumsArray = ArrayPool<long>.Shared.Rent(length);
        try
        {
            var across = acrossArray.AsSpan(0, length);
            var sums = sumsArray.AsSpan(0, length);
            sums.Clear();
            var divisor = (long)sourceWidth * sourceHeight;

            var y = 0;
            long yEnd = sourceHeight; // Where result row y ends, in the vertical units.
            for (var row = 0; row < sourceHeight; row++)
            {
                Across(pixels.Slice(row * stride, sourceWidth * 4), sourceWidth, width, across);

                long rowStart = (long)row * height, rowEnd = rowStart + height;
                if (rowEnd <= yEnd)
                {
                    // The row lies within result row y.
                    Add(sums, across, height);
                    if (rowEnd == yEnd) Emit(sums, output.Slice(y++ * outputStride, length), divisor, ref yEnd, sourceHeight);
                }
                else
                {
                    // It straddles the end of result row y: the part before goes to y, the rest starts y + 1.
                    var before = (int)(yEnd - rowStart);
                    Add(sums, across, before);
                    Emit(sums, output.Slice(y++ * outputStride, length), divisor, ref yEnd, sourceHeight);
                    Add(sums, across, height - before);
                }
            }
        }
        finally
        {
            ArrayPool<long>.Shared.Return(acrossArray);
            ArrayPool<long>.Shared.Return(sumsArray);
        }
    }

    /// <summary>Writes the finished result row's means into <paramref name="target"/>, and starts the next row's sums.</summary>
    private static void Emit(Span<long> sums, Span<byte> target, long divisor, ref long yEnd, int sourceHeight)
    {
        var half = divisor / 2;
        for (var i = 0; i < target.Length; i++)
        {
            target[i] = (byte)((sums[i] + half) / divisor);
            sums[i] = 0;
        }
        yEnd += sourceHeight;
    }

    /// <summary>One row's horizontal sums: each result pixel's channels weighted by overlap; weights add up to <paramref name="sourceWidth"/>.</summary>
    private static void Across(ReadOnlySpan<byte> row, int sourceWidth, int width, Span<long> across)
    {
        across.Clear();
        var x = 0;
        long xEnd = sourceWidth;
        for (var i = 0; i < sourceWidth; i++)
        {
            var p = i * 4;
            long start = (long)i * width, end = start + width;
            if (end <= xEnd)
            {
                Weigh(across, x, row, p, width);
                if (end == xEnd)
                {
                    x++;
                    xEnd += sourceWidth;
                }
            }
            else
            {
                var before = (int)(xEnd - start);
                Weigh(across, x, row, p, before);
                x++;
                xEnd += sourceWidth;
                Weigh(across, x, row, p, width - before);
            }
        }
    }

    private static void Weigh(Span<long> across, int x, ReadOnlySpan<byte> row, int p, int weight)
    {
        var q = x * 4;
        across[q] += row[p] * weight;
        across[q + 1] += row[p + 1] * weight;
        across[q + 2] += row[p + 2] * weight;
        across[q + 3] += row[p + 3] * weight;
    }

    private static void Add(Span<long> sums, ReadOnlySpan<long> across, int weight)
    {
        for (var i = 0; i < sums.Length; i++) sums[i] += across[i] * weight;
    }

    /// <summary>
    /// Interpolates across, then down: a result pixel's center falls between four source pixels a side, of which those
    /// past an edge are left out and the others' weights scaled to add up to one.
    /// </summary>
    private static void Grow(Bitmap source, Span<byte> output, int width, int height)
    {
        var (columns, columnWeights) = Taps(source.Width, width);
        var (rows, rowWeights) = Taps(source.Height, height);
        var length = width * 4;
        // The source rows a result row is made from, grown across: any four in a row have places of their own here, and
        // as result rows go down, each is grown once.
        var grown = new float[4][];
        for (var i = 0; i < 4; i++) grown[i] = new float[length];
        Span<int> held = [-1, -1, -1, -1];
        for (var y = 0; y < height; y++)
        {
            for (var i = y * 4; i < (y * 4) + 4; i++)
            {
                var row = rows[i];
                if (rowWeights[i] == 0 || held[row & 3] == row) continue;
                held[row & 3] = row;
                GrowAcross(source.Pixels.Slice(row * source.Stride, source.Stride), columns, columnWeights, grown[row & 3]);
            }
            float[] a = grown[rows[y * 4] & 3], b = grown[rows[(y * 4) + 1] & 3], c = grown[rows[(y * 4) + 2] & 3], d = grown[rows[(y * 4) + 3] & 3];
            float wa = rowWeights[y * 4], wb = rowWeights[(y * 4) + 1], wc = rowWeights[(y * 4) + 2], wd = rowWeights[(y * 4) + 3];
            var target = output.Slice(y * length, length);
            for (var x = 0; x < target.Length; x += 4)
            {
                // The cubic overshoots beside edges: alpha is kept within a byte, and colors within alpha, as premultiplied ones are.
                var alpha = Round((a[x + 3] * wa) + (b[x + 3] * wb) + (c[x + 3] * wc) + (d[x + 3] * wd), 255);
                for (var i = x; i < x + 3; i++) target[i] = Round((a[i] * wa) + (b[i] * wb) + (c[i] * wc) + (d[i] * wd), alpha);
                target[x + 3] = alpha;
            }
        }
    }

    private static byte Round(float value, byte most) => (byte)Math.Clamp((int)MathF.Floor(value + 0.5f), 0, most);

    private static void GrowAcross(ReadOnlySpan<byte> row, int[] columns, float[] weights, float[] grown)
    {
        for (var i = 0; i < columns.Length; i += 4)
        {
            int a = columns[i] * 4, b = columns[i + 1] * 4, c = columns[i + 2] * 4, d = columns[i + 3] * 4;
            float wa = weights[i], wb = weights[i + 1], wc = weights[i + 2], wd = weights[i + 3];
            for (var channel = 0; channel < 4; channel++)
            {
                grown[i + channel] = (row[a + channel] * wa) + (row[b + channel] * wb) + (row[c + channel] * wc) + (row[d + channel] * wd);
            }
        }
    }

    /// <summary>For each of <paramref name="result"/> pixels, the four source pixels it is made from and their weights; one past an edge has none.</summary>
    private static (int[] Pixels, float[] Weights) Taps(int source, int result)
    {
        var pixels = new int[checked(result * 4)];
        var weights = new float[pixels.Length];
        for (var i = 0; i < result; i++)
        {
            var center = ((i + 0.5) * source / result) - 0.5;
            var first = (int)Math.Floor(center) - 1;
            double sum = 0;
            for (var tap = 0; tap < 4; tap++)
            {
                if (first + tap >= 0 && first + tap < source) sum += Cubic(center - (first + tap));
            }
            for (var tap = 0; tap < 4; tap++)
            {
                var inside = first + tap >= 0 && first + tap < source;
                pixels[(i * 4) + tap] = Math.Clamp(first + tap, 0, source - 1);
                weights[(i * 4) + tap] = inside ? (float)(Cubic(center - (first + tap)) / sum) : 0;
            }
        }
        return (pixels, weights);
    }

    /// <summary>Catmull and Rom's cubic: the weight of a pixel <paramref name="distance"/> pixels away.</summary>
    private static double Cubic(double distance)
    {
        distance = Math.Abs(distance);
        if (distance >= 2) return 0;
        return distance < 1
            ? (((1.5 * distance) - 2.5) * distance * distance) + 1
            : ((((-0.5 * distance) + 2.5) * distance) - 4) * distance + 2;
    }
}
