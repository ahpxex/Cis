using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Cis.Rendering.Software;

/// <summary>
/// A separable Gaussian blur of a coverage mask, in place, treating pixels outside the mask as empty: a horizontal pass
/// into floats, then a vertical pass back to bytes.
/// </summary>
/// <remarks>
/// <para>
/// Every result is the direct convolution's: the sum, in tap order from the first tap inside the mask, of each input
/// times its weight, starting from +0, then (vertically) quantized like the rest of the renderer. What changes is how
/// many results are formed:
/// </para>
/// <list type="bullet">
/// <item>A row identical to the one above it blurs horizontally to the same floats, so they are copied.</item>
/// <item>
/// Horizontally, a window of zeros sums to +0, and a window of one value <c>v</c> that the mask does not cut sums to
/// the same <c>v * w[0] + v * w[1] + ...</c> wherever it lies, which is formed once per value.
/// </item>
/// <item>
/// Vertically, an output row whose taps each see a row equal to the one the row above's same tap saw is that row's
/// result, so it is copied. The rows of a shape between its corners are all alike, so this is most of a shadow.
/// </item>
/// <item>
/// Vertically, the other rows are formed sixteen columns at a time, each vector lane summing its own column in tap
/// order: IEEE single precision gives the same result in a lane as in a register, and the JIT never fuses the
/// multiply and the add.
/// </item>
/// </list>
/// </remarks>
internal sealed class MaskBlur
{
    private float[] _blurred = [];
    private float[] _kernelX = [];
    private float[] _kernelY = [];
    // For each row of the horizontal result, how many rows up to it each equal the row before them.
    private int[] _alike = [];

    /// <summary>
    /// Blurs the <paramref name="width"/> x <paramref name="height"/> mask at the start of <paramref name="coverage"/>
    /// with standard deviations <paramref name="sigmaX"/> and <paramref name="sigmaY"/>, taking taps out to
    /// <paramref name="reachX"/> and <paramref name="reachY"/> pixels (none: that axis is left as it is).
    /// </summary>
    public void Apply(byte[] coverage, int width, int height, float sigmaX, int reachX, float sigmaY, int reachY)
    {
        var size = width * height;
        if (_blurred.Length < size) _blurred = new float[Math.Max(size, _blurred.Length * 2)];
        if (_alike.Length < height) _alike = new int[Math.Max(height, _alike.Length * 2)];

        var kernel = Kernel(ref _kernelX, sigmaX, reachX);
        for (var y = 0; y < height; y++)
        {
            var row = coverage.AsSpan(y * width, width);
            var blurred = _blurred.AsSpan(y * width, width);
            if (y > 0 && row.SequenceEqual(coverage.AsSpan((y - 1) * width, width)))
            {
                _blurred.AsSpan((y - 1) * width, width).CopyTo(blurred);
            }
            else
            {
                BlurRow(row, blurred, kernel, reachX);
            }
        }

        kernel = Kernel(ref _kernelY, sigmaY, reachY);
        BlurColumns(coverage, width, height, kernel, reachY);
    }

    /// <summary>The horizontal pass over one row.</summary>
    private static void BlurRow(ReadOnlySpan<byte> row, Span<float> blurred, ReadOnlySpan<float> kernel, int reach)
    {
        var width = row.Length;
        // The sum of a whole window of one value, for the last value that needed it.
        var uniform = -1;
        var uniformSum = 0f;
        for (var x = 0; x < width;)
        {
            int from = Math.Max(0, x - reach), to = Math.Min(width - 1, x + reach);
            var value = row[from];
            var run = row[from..].IndexOfAnyExcept(value);
            var runEnd = run < 0 ? width : from + run;
            var whole = x - reach >= 0 && x + reach < width;
            if (runEnd > to && (value == 0 || whole))
            {
                // Every result from x on while its window stays in the run is this one: windows only move right, and
                // one that is whole stays whole until it reaches the run's end (the row's end at the furthest).
                var last = value != 0 || runEnd < width ? runEnd - 1 - reach : width - 1;
                float sum = 0;
                if (value != 0)
                {
                    if (value != uniform)
                    {
                        uniformSum = 0;
                        for (var t = 0; t < kernel.Length; t++) uniformSum += value * kernel[t];
                        uniform = value;
                    }
                    sum = uniformSum;
                }
                blurred.Slice(x, last - x + 1).Fill(sum);
                x = last + 1;
                continue;
            }
            var acc = 0f;
            for (var i = from; i <= to; i++) acc += row[i] * kernel[i - x + reach];
            blurred[x++] = acc;
        }
    }

    /// <summary>The vertical pass, from the horizontal result back into <paramref name="coverage"/>.</summary>
    private void BlurColumns(byte[] coverage, int width, int height, ReadOnlySpan<float> kernel, int reach)
    {
        var bits = MemoryMarshal.Cast<float, uint>(_blurred.AsSpan(0, width * height));
        for (var j = 0; j < height; j++)
        {
            var same = j > 0 && bits.Slice(j * width, width).SequenceEqual(bits.Slice((j - 1) * width, width));
            _alike[j] = same ? _alike[j - 1] + 1 : 0;
        }
        for (var y = 0; y < height; y++)
        {
            int from = Math.Max(0, y - reach), to = Math.Min(height - 1, y + reach);
            var output = coverage.AsSpan(y * width, width);
            // Each row y's taps see (y - reach to y + reach) equals the row before it, the one y - 1's same tap saw; so
            // that row exists, and both windows are whole at the top. They are whole at the bottom when y's is.
            if (to == y + reach && _alike[to] >= kernel.Length)
            {
                coverage.AsSpan((y - 1) * width, width).CopyTo(output);
                continue;
            }
            BlurOutputRow(_blurred.AsSpan(from * width, (to - from + 1) * width), output, kernel[(from - y + reach)..(to - y + reach + 1)]);
        }
    }

    /// <summary>
    /// One row of the vertical pass: each column of <paramref name="output"/> is the sum, over the rows of
    /// <paramref name="window"/> in order, of the row's value times its weight.
    /// </summary>
    private static void BlurOutputRow(ReadOnlySpan<float> window, Span<byte> output, ReadOnlySpan<float> weights)
    {
        var width = output.Length;
        ref var first = ref MemoryMarshal.GetReference(window);
        ref var outputFirst = ref MemoryMarshal.GetReference(output);
        var x = 0;
        // Four vectors at a time keep four sums in flight; every load stays inside the window, which holds
        // weights.Length rows of width floats.
        for (; x + 16 <= width; x += 16)
        {
            Vector128<float> a = default, b = default, c = default, d = default;
            for (var j = 0; j < weights.Length; j++)
            {
                var w = Vector128.Create(weights[j]);
                var offset = (nuint)((j * width) + x);
                a += Vector128.LoadUnsafe(ref first, offset) * w;
                b += Vector128.LoadUnsafe(ref first, offset + 4) * w;
                c += Vector128.LoadUnsafe(ref first, offset + 8) * w;
                d += Vector128.LoadUnsafe(ref first, offset + 12) * w;
            }
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref outputFirst, x), Lanes.Pack(a));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref outputFirst, x + 4), Lanes.Pack(b));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref outputFirst, x + 8), Lanes.Pack(c));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref outputFirst, x + 12), Lanes.Pack(d));
        }
        for (; x < width; x++)
        {
            var acc = 0f;
            for (var j = 0; j < weights.Length; j++) acc += window[(j * width) + x] * weights[j];
            output[x] = (byte)Math.Clamp(acc + 0.5f, 0, 255);
        }
    }

    /// <summary>Normalized Gaussian weights for offsets -reach..reach (a single tap of 1 when there is no blur).</summary>
    private static ReadOnlySpan<float> Kernel(ref float[] buffer, float sigma, int reach)
    {
        var taps = (2 * reach) + 1;
        if (buffer.Length < taps) buffer = new float[taps];
        if (reach == 0)
        {
            buffer[0] = 1;
            return buffer.AsSpan(0, 1);
        }
        var sum = 0f;
        for (var i = 0; i < taps; i++)
        {
            var d = i - reach;
            buffer[i] = MathF.Exp(-(d * d) / (2 * sigma * sigma));
            sum += buffer[i];
        }
        for (var i = 0; i < taps; i++) buffer[i] /= sum;
        return buffer.AsSpan(0, taps);
    }
}
