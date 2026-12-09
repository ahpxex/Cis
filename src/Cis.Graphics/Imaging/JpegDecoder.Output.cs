namespace Cis.Graphics;

public static partial class JpegDecoder
{
    // libjpeg's accurate integer inverse DCT (jidctint.c, "islow"): 13-bit constants, two extra bits kept between the
    // passes. Each constant is FIX(x) = round(x * 2^13).
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private const long Fix0_298631336 = 2446;
    private const long Fix0_390180644 = 3196;
    private const long Fix0_541196100 = 4433;
    private const long Fix0_765366865 = 6270;
    private const long Fix0_899976223 = 7373;
    private const long Fix1_175875602 = 9633;
    private const long Fix1_501321110 = 12299;
    private const long Fix1_847759065 = 15137;
    private const long Fix1_961570560 = 16069;
    private const long Fix2_053119869 = 16819;
    private const long Fix2_562915447 = 20995;
    private const long Fix3_072711026 = 25172;

    /// <summary>
    /// libjpeg's range limit after the inverse DCT: indexed by the output (centered on zero) masked to 10 bits, it
    /// clamps what is a little out of range and wraps what is far out (which only corrupt data reaches), as libjpeg does.
    /// </summary>
    private static readonly byte[] s_rangeLimit = MakeRangeLimit();

    // libjpeg's YCbCr to RGB tables (jdcolor.c): 16-bit fixed point.
    private static readonly int[] s_crToR = new int[256];
    private static readonly int[] s_cbToB = new int[256];
    private static readonly int[] s_crToG = new int[256];
    private static readonly int[] s_cbToG = new int[256];

#pragma warning disable CA1810 // The tables are filled together, from one loop.
    static JpegDecoder()
#pragma warning restore CA1810
    {
        const int ScaleBits = 16;
        const int Half = 1 << (ScaleBits - 1);
        static int Fix(double x) => (int)((x * (1 << ScaleBits)) + 0.5);
        for (var i = 0; i < 256; i++)
        {
            var x = i - 128;
            s_crToR[i] = ((Fix(1.40200) * x) + Half) >> ScaleBits;
            s_cbToB[i] = ((Fix(1.77200) * x) + Half) >> ScaleBits;
            s_crToG[i] = -Fix(0.71414) * x;
            s_cbToG[i] = (-Fix(0.34414) * x) + Half;
        }
    }

    private static byte[] MakeRangeLimit()
    {
        var table = new byte[1024];
        for (var i = 0; i < 1024; i++)
        {
            table[i] = i switch
            {
                < 128 => (byte)(i + 128),
                < 512 => 255,
                < 896 => 0,
                _ => (byte)(i - 896),
            };
        }
        return table;
    }

    /// <summary>
    /// Dequantizes <paramref name="block"/> (natural order) with <paramref name="quant"/> and writes its 8x8 samples at
    /// <paramref name="output"/>, rows <paramref name="stride"/> apart: libjpeg's <c>jpeg_idct_islow</c>.
    /// </summary>
    private static void Idct(ReadOnlySpan<short> block, int[] quant, Span<byte> output, int stride)
    {
        Span<int> work = stackalloc int[64];
        var limit = s_rangeLimit;

        // Pass 1: columns, into the work array, scaled up by Pass1Bits.
        for (var column = 0; column < 8; column++)
        {
            if (block[8 + column] == 0 && block[16 + column] == 0 && block[24 + column] == 0 && block[32 + column] == 0
                && block[40 + column] == 0 && block[48 + column] == 0 && block[56 + column] == 0)
            {
                var dc = (block[column] * quant[column]) << Pass1Bits;
                for (var row = 0; row < 8; row++) work[(row * 8) + column] = dc;
                continue;
            }

            // Even part.
            long z2 = block[16 + column] * quant[16 + column];
            long z3 = block[48 + column] * quant[48 + column];
            var z1 = (z2 + z3) * Fix0_541196100;
            var tmp2 = z1 + (z3 * -Fix1_847759065);
            var tmp3 = z1 + (z2 * Fix0_765366865);
            z2 = block[column] * quant[column];
            z3 = block[32 + column] * quant[32 + column];
            var tmp0 = (z2 + z3) << ConstBits;
            var tmp1 = (z2 - z3) << ConstBits;
            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            // Odd part.
            tmp0 = block[56 + column] * quant[56 + column];
            tmp1 = block[40 + column] * quant[40 + column];
            tmp2 = block[24 + column] * quant[24 + column];
            tmp3 = block[8 + column] * quant[8 + column];
            OddPart(ref tmp0, ref tmp1, ref tmp2, ref tmp3);

            work[column] = (int)Descale(tmp10 + tmp3, ConstBits - Pass1Bits);
            work[56 + column] = (int)Descale(tmp10 - tmp3, ConstBits - Pass1Bits);
            work[8 + column] = (int)Descale(tmp11 + tmp2, ConstBits - Pass1Bits);
            work[48 + column] = (int)Descale(tmp11 - tmp2, ConstBits - Pass1Bits);
            work[16 + column] = (int)Descale(tmp12 + tmp1, ConstBits - Pass1Bits);
            work[40 + column] = (int)Descale(tmp12 - tmp1, ConstBits - Pass1Bits);
            work[24 + column] = (int)Descale(tmp13 + tmp0, ConstBits - Pass1Bits);
            work[32 + column] = (int)Descale(tmp13 - tmp0, ConstBits - Pass1Bits);
        }

        // Pass 2: rows, out of the work array, scaled down by the passes' bits and the DCT's 8.
        for (var row = 0; row < 8; row++)
        {
            var w = work.Slice(row * 8, 8);
            var line = output.Slice(row * stride, 8);
            if (w[1] == 0 && w[2] == 0 && w[3] == 0 && w[4] == 0 && w[5] == 0 && w[6] == 0 && w[7] == 0)
            {
                line.Fill(limit[(int)Descale(w[0], Pass1Bits + 3) & 1023]);
                continue;
            }

            long z2 = w[2];
            long z3 = w[6];
            var z1 = (z2 + z3) * Fix0_541196100;
            var tmp2 = z1 + (z3 * -Fix1_847759065);
            var tmp3 = z1 + (z2 * Fix0_765366865);
            var tmp0 = ((long)w[0] + w[4]) << ConstBits;
            var tmp1 = ((long)w[0] - w[4]) << ConstBits;
            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            tmp0 = w[7];
            tmp1 = w[5];
            tmp2 = w[3];
            tmp3 = w[1];
            OddPart(ref tmp0, ref tmp1, ref tmp2, ref tmp3);

            line[0] = limit[(int)Descale(tmp10 + tmp3, ConstBits + Pass1Bits + 3) & 1023];
            line[7] = limit[(int)Descale(tmp10 - tmp3, ConstBits + Pass1Bits + 3) & 1023];
            line[1] = limit[(int)Descale(tmp11 + tmp2, ConstBits + Pass1Bits + 3) & 1023];
            line[6] = limit[(int)Descale(tmp11 - tmp2, ConstBits + Pass1Bits + 3) & 1023];
            line[2] = limit[(int)Descale(tmp12 + tmp1, ConstBits + Pass1Bits + 3) & 1023];
            line[5] = limit[(int)Descale(tmp12 - tmp1, ConstBits + Pass1Bits + 3) & 1023];
            line[3] = limit[(int)Descale(tmp13 + tmp0, ConstBits + Pass1Bits + 3) & 1023];
            line[4] = limit[(int)Descale(tmp13 - tmp0, ConstBits + Pass1Bits + 3) & 1023];
        }
    }

    /// <summary>The odd part of a pass: from the inputs at 7, 5, 3 and 1 to the terms added to and taken from the even part's.</summary>
    private static void OddPart(ref long tmp0, ref long tmp1, ref long tmp2, ref long tmp3)
    {
        var z1 = tmp0 + tmp3;
        var z2 = tmp1 + tmp2;
        var z3 = tmp0 + tmp2;
        var z4 = tmp1 + tmp3;
        var z5 = (z3 + z4) * Fix1_175875602;
        tmp0 *= Fix0_298631336;
        tmp1 *= Fix2_053119869;
        tmp2 *= Fix3_072711026;
        tmp3 *= Fix1_501321110;
        z1 *= -Fix0_899976223;
        z2 *= -Fix2_562915447;
        z3 *= -Fix1_961570560;
        z4 *= -Fix0_390180644;
        z3 += z5;
        z4 += z5;
        tmp0 += z1 + z3;
        tmp1 += z2 + z4;
        tmp2 += z2 + z3;
        tmp3 += z1 + z4;
    }

    private static long Descale(long value, int shift) => (value + (1L << (shift - 1))) >> shift;

    // ---- Upsampling and color ---------------------------------------------------------------------------------------

    /// <summary>
    /// Turns the components' samples into the image's pixels: each upsampled to full resolution (libjpeg's fancy
    /// upsampling where a component is subsampled by two), then converted to RGB.
    /// </summary>
    private static Bitmap Convert(Component[] components, ColorTransform transform, int width, int height, int hMax, int vMax, bool adobe)
    {
        var pixels = new byte[checked(width * height * 4)];
        var rows = new byte[components.Length][];
        for (var i = 0; i < components.Length; i++)
        {
            var c = components[i];
            rows[i] = new byte[(hMax / c.H * c.SampledWidth) + 8];
        }
        Span<int> rowAt = stackalloc int[4];
        for (var y = 0; y < height; y++)
        {
            for (var i = 0; i < components.Length; i++) rowAt[i] = Upsample(components[i], y, hMax, vMax, rows[i]);
            var output = pixels.AsSpan(y * width * 4, width * 4);
            var c0 = Row(components[0], rows[0], rowAt[0], width);
            switch (transform)
            {
                case ColorTransform.Gray:
                    for (var x = 0; x < width; x++)
                    {
                        var g = c0[x];
                        output[(x * 4) + 0] = g;
                        output[(x * 4) + 1] = g;
                        output[(x * 4) + 2] = g;
                        output[(x * 4) + 3] = 255;
                    }
                    break;
                case ColorTransform.YCbCr:
                    {
                        var cb = Row(components[1], rows[1], rowAt[1], width);
                        var cr = Row(components[2], rows[2], rowAt[2], width);
                        for (var x = 0; x < width; x++)
                        {
                            int luma = c0[x];
                            // libjpeg clamps with its range table; the values here are within -277..532, where that is a clamp.
                            output[(x * 4) + 0] = Clamp(luma + s_crToR[cr[x]]);
                            output[(x * 4) + 1] = Clamp(luma + ((s_cbToG[cb[x]] + s_crToG[cr[x]]) >> 16));
                            output[(x * 4) + 2] = Clamp(luma + s_cbToB[cb[x]]);
                            output[(x * 4) + 3] = 255;
                        }
                        break;
                    }
                case ColorTransform.Rgb:
                    {
                        var g = Row(components[1], rows[1], rowAt[1], width);
                        var b = Row(components[2], rows[2], rowAt[2], width);
                        for (var x = 0; x < width; x++)
                        {
                            output[(x * 4) + 0] = c0[x];
                            output[(x * 4) + 1] = g[x];
                            output[(x * 4) + 2] = b[x];
                            output[(x * 4) + 3] = 255;
                        }
                        break;
                    }
                default:
                    {
                        var m = Row(components[1], rows[1], rowAt[1], width);
                        var ye = Row(components[2], rows[2], rowAt[2], width);
                        var k = Row(components[3], rows[3], rowAt[3], width);
                        for (var x = 0; x < width; x++)
                        {
                            // Adobe's CMYK is stored inverted. Ink to light as Pillow and most viewers do without a profile:
                            // each channel is what the ink and the black let through.
                            var black = adobe ? 255 - k[x] : k[x];
                            var through = 255 - black;
                            output[(x * 4) + 0] = Through(adobe ? 255 - c0[x] : c0[x], through);
                            output[(x * 4) + 1] = Through(adobe ? 255 - m[x] : m[x], through);
                            output[(x * 4) + 2] = Through(adobe ? 255 - ye[x] : ye[x], through);
                            output[(x * 4) + 3] = 255;
                        }
                        break;
                    }
            }
        }
        return Bitmap.Adopt(width, height, pixels);
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>What a channel's ink lets through of <paramref name="through"/>, rounded as Pillow's <c>MULDIV255</c>.</summary>
    private static byte Through(int ink, int through)
    {
        var product = (ink * through) + 128;
        return (byte)Math.Clamp(through - (((product >> 8) + product) >> 8), 0, 255);
    }

    /// <summary>The first <paramref name="width"/> samples of the row <see cref="Upsample"/> made: in <paramref name="row"/> when <paramref name="at"/> is -1, else in the plane at <paramref name="at"/>.</summary>
    private static ReadOnlySpan<byte> Row(Component c, byte[] row, int at, int width) =>
        at < 0 ? row.AsSpan(0, width) : c.Plane.AsSpan(at, width);

    /// <summary>
    /// Makes output row <paramref name="y"/> of the component at full resolution in <paramref name="row"/>, returning
    /// -1; or, for a component at full resolution already, returns where the row starts in its plane.
    /// </summary>
    private static int Upsample(Component c, int y, int hMax, int vMax, byte[] row)
    {
        var plane = c.Plane;
        var stride = c.PlaneStride;
        var hf = hMax / c.H;
        var vf = vMax / c.V;
        if (hf == 1 && vf == 1) return y * stride;
        var width = c.SampledWidth;
        var last = c.SampledHeight - 1;
        if (hf == 2 && vf == 2 && width > 2)
        {
            // Each output sample weighs its nearest input 9/16, the two next to it 3/16 each, the diagonal 1/16.
            var inRow = y >> 1;
            var near = plane.AsSpan(inRow * stride, width);
            var far = plane.AsSpan(Math.Clamp((y & 1) == 0 ? inRow - 1 : inRow + 1, 0, last) * stride, width);
            var thisSum = (near[0] * 3) + far[0];
            var nextSum = (near[1] * 3) + far[1];
            row[0] = (byte)(((thisSum * 4) + 8) >> 4);
            row[1] = (byte)(((thisSum * 3) + nextSum + 7) >> 4);
            var lastSum = thisSum;
            thisSum = nextSum;
            for (var x = 2; x < width; x++)
            {
                nextSum = (near[x] * 3) + far[x];
                row[(2 * x) - 2] = (byte)(((thisSum * 3) + lastSum + 8) >> 4);
                row[(2 * x) - 1] = (byte)(((thisSum * 3) + nextSum + 7) >> 4);
                lastSum = thisSum;
                thisSum = nextSum;
            }
            row[(2 * width) - 2] = (byte)(((thisSum * 3) + lastSum + 8) >> 4);
            row[(2 * width) - 1] = (byte)(((thisSum * 4) + 7) >> 4);
            return -1;
        }
        if (hf == 2 && vf == 1 && width > 2)
        {
            var input = plane.AsSpan(y * stride, width);
            int value = input[0];
            row[0] = (byte)value;
            row[1] = (byte)(((value * 3) + input[1] + 2) >> 2);
            for (var x = 1; x < width - 1; x++)
            {
                value = input[x] * 3;
                row[2 * x] = (byte)((value + input[x - 1] + 1) >> 2);
                row[(2 * x) + 1] = (byte)((value + input[x + 1] + 2) >> 2);
            }
            value = input[width - 1];
            row[(2 * width) - 2] = (byte)(((value * 3) + input[width - 2] + 1) >> 2);
            row[(2 * width) - 1] = (byte)value;
            return -1;
        }
        if (hf == 1 && vf == 2)
        {
            var inRow = y >> 1;
            var near = plane.AsSpan(inRow * stride, width);
            var above = (y & 1) == 0;
            var far = plane.AsSpan(Math.Clamp(above ? inRow - 1 : inRow + 1, 0, last) * stride, width);
            var bias = above ? 1 : 2;
            for (var x = 0; x < width; x++) row[x] = (byte)(((near[x] * 3) + far[x] + bias) >> 2);
            return -1;
        }
        // Anything else is repeated: each input sample fills hf x vf output samples.
        var source = plane.AsSpan(Math.Min(y / vf, last) * stride, width);
        for (var x = 0; x < width; x++) row.AsSpan(x * hf, hf).Fill(source[x]);
        return -1;
    }
}
