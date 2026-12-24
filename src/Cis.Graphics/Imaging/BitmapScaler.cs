using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// Shrinks bitmaps by area averaging: each pixel of the result is the mean of the source area it covers, partly covered
/// source pixels weighted by how much of them it covers.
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
    /// <paramref name="source"/> at <paramref name="width"/> × <paramref name="height"/>, whichever way that is: shrunk
    /// by area averaging (<see cref="Downscale(Bitmap, int, int)"/>) where neither side grows, else sampled bilinearly
    /// (edges clamped). For a small image the system draws pixel for pixel (a pointer's cursor on a denser display).
    /// </summary>
    public static Bitmap Resize(Bitmap source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (width <= source.Width && height <= source.Height) return Downscale(source, width, height);
        return Bitmap.Create(width, height, (source, width, height), static (pixels, state) =>
        {
            var (from, width, height) = state;
            for (var y = 0; y < height; y++)
            {
                var sourceY = ((y + 0.5) * from.Height / height) - 0.5;
                for (var x = 0; x < width; x++)
                {
                    var sourceX = ((x + 0.5) * from.Width / width) - 0.5;
                    var at = ((y * width) + x) * 4;
                    for (var channel = 0; channel < 4; channel++) pixels[at + channel] = Sample(from, sourceX, sourceY, channel);
                }
            }
        });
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
                result[((top + y) * size) + left + x] = shrinks ? pixels[(((y * width) + x) * 4) + 3] : Sample(template, ((x + 0.5) / fit) - 0.5, ((y + 0.5) / fit) - 0.5, 3);
            }
        }
        return result;
    }

    /// <summary><paramref name="bitmap"/>'s <paramref name="channel"/> at (<paramref name="x"/>, <paramref name="y"/>) in its pixels, bilinearly, edges clamped.</summary>
    private static byte Sample(Bitmap bitmap, double x, double y, int channel)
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
        var top = (pixels[(((y0 * width) + x0) * 4) + channel] * (1 - fx)) + (pixels[(((y0 * width) + x1) * 4) + channel] * fx);
        var bottom = (pixels[(((y1 * width) + x0) * 4) + channel] * (1 - fx)) + (pixels[(((y1 * width) + x1) * 4) + channel] * fx);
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
}
