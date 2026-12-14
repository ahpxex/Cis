namespace Cis.Generators.Jpeg;

/// <summary>
/// Encodes CMYK as Adobe applications write it (an Adobe marker with no transform, and the samples inverted), byte for
/// byte as libjpeg-turbo encodes it with its defaults: baseline, every component unsampled with quantization table 0
/// and the standard luminance Huffman tables, the accurate integer DCT, and no optimized tables or restarts.
/// </summary>
/// <remarks>
/// cjpeg reads no CMYK input, so the suite's CMYK image was first written by Pillow (which hands libjpeg-turbo its
/// CMYK inverted, <c>CMYK;I</c>); this does what libjpeg-turbo did then, so the image comes out the same. It follows
/// <c>jcparam.c</c> (tables and quality scaling), <c>jfdctint.c</c> (<c>jpeg_fdct_islow</c>), <c>jcdctmgr.c</c>
/// (quantizing by reciprocal with 16-bit elements, as the SIMD build does), <c>jchuff.c</c> and <c>jcmarker.c</c>.
/// </remarks>
internal static class AdobeCmykEncoder
{
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;

    // jcparam.c: the luminance table of the JPEG standard's Annex K, scaled by quality.
    private static readonly int[] s_luminanceTable =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    // The position in a block of each coefficient in zigzag order.
    private static readonly int[] s_zigzag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    // The standard luminance Huffman tables (Annex K.3): code counts by length, then the symbols.
    private static readonly byte[] s_dcCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] s_dcSymbols = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] s_acCounts = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d];
    private static readonly byte[] s_acSymbols =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    // The component ids libjpeg gives CMYK: 'C', 'M', 'Y', 'K'.
    private static readonly byte[] s_componentIds = [0x43, 0x4D, 0x59, 0x4B];

    /// <summary>
    /// The JPEG of <paramref name="samples"/>: four bytes a pixel, rows from the top, already inverted as Adobe stores
    /// CMYK (255 is no ink), at libjpeg's <paramref name="quality"/> (1 to 100).
    /// </summary>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> samples, int quality)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfNotEqual(samples.Length, width * height * 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);

        var table = QuantizationTable(quality);
        var output = new List<byte>();
        output.AddRange([0xFF, 0xD8]);
        // APP14 "Adobe": version 100, no flags, transform 0 (none: the components are CMYK as they are).
        output.AddRange([0xFF, 0xEE, 0x00, 0x0E, (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0x00, 0x64, 0x00, 0x00, 0x00, 0x00, 0x00]);
        output.AddRange([0xFF, 0xDB, 0x00, 0x43, 0x00]);
        foreach (var position in s_zigzag) output.Add((byte)table[position]);
        output.AddRange([0xFF, 0xC0, 0x00, 0x14, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x04]);
        foreach (var id in s_componentIds) output.AddRange([id, 0x11, 0x00]);
        WriteHuffmanTable(output, 0x00, s_dcCounts, s_dcSymbols);
        WriteHuffmanTable(output, 0x10, s_acCounts, s_acSymbols);
        output.AddRange([0xFF, 0xDA, 0x00, 0x0E, 0x04]);
        foreach (var id in s_componentIds) output.AddRange([id, 0x00]);
        output.AddRange([0x00, 0x3F, 0x00]);

        var dc = new HuffmanCodes(s_dcCounts, s_dcSymbols);
        var ac = new HuffmanCodes(s_acCounts, s_acSymbols);
        var divisors = Divisors(table);
        var bits = new BitWriter(output);
        Span<int> lastDc = stackalloc int[4];
        Span<int> block = stackalloc int[64];
        // Each block row and column holds one block of each component (all unsampled); the edges are padded by
        // repeating the last column and row, as libjpeg's preprocessing does.
        for (var blockY = 0; blockY < (height + 7) / 8; blockY++)
        {
            for (var blockX = 0; blockX < (width + 7) / 8; blockX++)
            {
                for (var component = 0; component < 4; component++)
                {
                    for (var y = 0; y < 8; y++)
                    {
                        var row = Math.Min(blockY * 8 + y, height - 1);
                        for (var x = 0; x < 8; x++)
                        {
                            var column = Math.Min(blockX * 8 + x, width - 1);
                            block[y * 8 + x] = samples[(row * width + column) * 4 + component] - 128;
                        }
                    }
                    ForwardDct(block);
                    Quantize(block, divisors);
                    EncodeBlock(bits, block, ref lastDc[component], dc, ac);
                }
            }
        }
        bits.Flush();
        output.AddRange([0xFF, 0xD9]);
        return [.. output];
    }

    /// <summary>The luminance table at the quality, as <c>jpeg_set_quality</c> makes it, limited to baseline.</summary>
    private static int[] QuantizationTable(int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        return [.. s_luminanceTable.Select(value => Math.Clamp((value * scale + 50) / 100, 1, 255))];
    }

    private static void WriteHuffmanTable(List<byte> output, byte classAndId, byte[] counts, byte[] symbols)
    {
        var length = 2 + 1 + 16 + symbols.Length;
        output.AddRange([0xFF, 0xC4, (byte)(length >> 8), (byte)length, classAndId]);
        output.AddRange(counts);
        output.AddRange(symbols);
    }

    /// <summary>
    /// <c>jpeg_fdct_islow</c>: the scaled integer DCT of the Loeffler, Ligtenberg and Moschytz algorithm, rows then
    /// columns, leaving the output scaled up by 8.
    /// </summary>
    private static void ForwardDct(Span<int> data)
    {
        const long Fix0_298631336 = 2446;
        const long Fix0_390180644 = 3196;
        const long Fix0_541196100 = 4433;
        const long Fix0_765366865 = 6270;
        const long Fix0_899976223 = 7373;
        const long Fix1_175875602 = 9633;
        const long Fix1_501321110 = 12299;
        const long Fix1_847759065 = 15137;
        const long Fix1_961570560 = 16069;
        const long Fix2_053119869 = 16819;
        const long Fix2_562915447 = 20995;
        const long Fix3_072711026 = 25172;

        for (var pass = 0; pass < 2; pass++)
        {
            // Rows keep PASS1_BITS more precision; columns take it off again.
            var step = pass == 0 ? 1 : 8;
            var next = pass == 0 ? 8 : 1;
            var evenShift = pass == 0 ? 0 : Pass1Bits;
            var oddShift = pass == 0 ? ConstBits - Pass1Bits : ConstBits + Pass1Bits;
            for (var line = 0; line < 8; line++)
            {
                var o = line * next;
                long tmp0 = data[o] + data[o + step * 7];
                long tmp7 = data[o] - data[o + step * 7];
                long tmp1 = data[o + step] + data[o + step * 6];
                long tmp6 = data[o + step] - data[o + step * 6];
                long tmp2 = data[o + step * 2] + data[o + step * 5];
                long tmp5 = data[o + step * 2] - data[o + step * 5];
                long tmp3 = data[o + step * 3] + data[o + step * 4];
                long tmp4 = data[o + step * 3] - data[o + step * 4];

                var tmp10 = tmp0 + tmp3;
                var tmp13 = tmp0 - tmp3;
                var tmp11 = tmp1 + tmp2;
                var tmp12 = tmp1 - tmp2;
                if (pass == 0)
                {
                    data[o] = (int)((tmp10 + tmp11) << Pass1Bits);
                    data[o + step * 4] = (int)((tmp10 - tmp11) << Pass1Bits);
                }
                else
                {
                    data[o] = Descale(tmp10 + tmp11, evenShift);
                    data[o + step * 4] = Descale(tmp10 - tmp11, evenShift);
                }
                var z1 = (tmp12 + tmp13) * Fix0_541196100;
                data[o + step * 2] = Descale(z1 + tmp13 * Fix0_765366865, oddShift);
                data[o + step * 6] = Descale(z1 + tmp12 * -Fix1_847759065, oddShift);

                z1 = tmp4 + tmp7;
                var z2 = tmp5 + tmp6;
                var z3 = tmp4 + tmp6;
                var z4 = tmp5 + tmp7;
                var z5 = (z3 + z4) * Fix1_175875602;
                tmp4 *= Fix0_298631336;
                tmp5 *= Fix2_053119869;
                tmp6 *= Fix3_072711026;
                tmp7 *= Fix1_501321110;
                z1 *= -Fix0_899976223;
                z2 *= -Fix2_562915447;
                z3 *= -Fix1_961570560;
                z4 *= -Fix0_390180644;
                z3 += z5;
                z4 += z5;
                data[o + step * 7] = Descale(tmp4 + z1 + z3, oddShift);
                data[o + step * 5] = Descale(tmp5 + z2 + z4, oddShift);
                data[o + step * 3] = Descale(tmp6 + z2 + z3, oddShift);
                data[o + step * 1] = Descale(tmp7 + z1 + z4, oddShift);
            }
        }
    }

    private static int Descale(long value, int shift) => (int)((value + (1L << (shift - 1))) >> shift);

    /// <summary>
    /// <c>compute_reciprocal</c> for each entry's divisor (the quantizer times 8, the DCT's scale): the reciprocal, the
    /// rounding correction and the shift that make a multiply and shift of 16-bit elements a rounded division.
    /// </summary>
    private static (ushort Reciprocal, ushort Correction, int Shift)[] Divisors(int[] table)
    {
        var divisors = new (ushort, ushort, int)[64];
        for (var i = 0; i < 64; i++)
        {
            var divisor = (uint)(table[i] << 3);
            var b = 31 - System.Numerics.BitOperations.LeadingZeroCount(divisor);
            var r = 16 + b;
            var fq = (1u << r) / divisor;
            var fr = (1u << r) % divisor;
            var c = divisor / 2;
            if (fr == 0)
            {
                // A power of two: the reciprocal would be one bit too wide.
                fq >>= 1;
                r--;
            }
            else if (fr <= divisor / 2)
            {
                c++;
            }
            else
            {
                fq++;
            }
            divisors[i] = ((ushort)fq, (ushort)c, r - 16);
        }
        return divisors;
    }

    /// <summary><c>quantize</c>: each coefficient's magnitude, corrected, times the reciprocal, shifted down.</summary>
    private static void Quantize(Span<int> block, (ushort Reciprocal, ushort Correction, int Shift)[] divisors)
    {
        for (var i = 0; i < 64; i++)
        {
            var (reciprocal, correction, shift) = divisors[i];
            var value = (short)block[i];
            var magnitude = value < 0 ? -value : value;
            var product = (uint)(magnitude + correction) * reciprocal;
            var quantized = (short)(product >> (shift + 16));
            block[i] = value < 0 ? -quantized : quantized;
        }
    }

    /// <summary><c>encode_one_block</c>: the DC difference, then the AC coefficients in zigzag order as runs.</summary>
    private static void EncodeBlock(BitWriter bits, Span<int> block, ref int lastDc, HuffmanCodes dc, HuffmanCodes ac)
    {
        var difference = block[0] - lastDc;
        lastDc = block[0];
        var size = Magnitude(difference);
        bits.Write(dc.Codes[size], dc.Lengths[size]);
        if (size > 0) bits.Write(AdditionalBits(difference, size), size);

        var run = 0;
        for (var k = 1; k < 64; k++)
        {
            var value = block[s_zigzag[k]];
            if (value == 0)
            {
                run++;
                continue;
            }
            for (; run > 15; run -= 16) bits.Write(ac.Codes[0xF0], ac.Lengths[0xF0]);
            size = Magnitude(value);
            var symbol = (run << 4) + size;
            bits.Write(ac.Codes[symbol], ac.Lengths[symbol]);
            bits.Write(AdditionalBits(value, size), size);
            run = 0;
        }
        if (run > 0) bits.Write(ac.Codes[0], ac.Lengths[0]);
    }

    /// <summary>The number of bits of the value's magnitude.</summary>
    private static int Magnitude(int value) => value == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    /// <summary>The value's bits after its size: itself when positive, one less (its complement's bits) when negative.</summary>
    private static int AdditionalBits(int value, int size) => (value < 0 ? value - 1 : value) & ((1 << size) - 1);

    /// <summary>The canonical codes of a Huffman table given as counts by length and symbols (Annex C).</summary>
    private sealed class HuffmanCodes
    {
        public HuffmanCodes(byte[] counts, byte[] symbols)
        {
            var code = 0;
            var k = 0;
            for (var length = 1; length <= 16; length++)
            {
                for (var i = 0; i < counts[length - 1]; i++)
                {
                    Codes[symbols[k]] = code++;
                    Lengths[symbols[k++]] = length;
                }
                code <<= 1;
            }
        }

        public int[] Codes { get; } = new int[256];

        public int[] Lengths { get; } = new int[256];
    }

    /// <summary>Entropy-coded bits, most significant first, with a zero stuffed after each 0xFF byte.</summary>
    private sealed class BitWriter(List<byte> output)
    {
        private int _buffer;
        private int _count;

        public void Write(int value, int length)
        {
            if (length == 0) throw new InvalidOperationException("a symbol with no code");
            for (var i = length - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((value >> i) & 1);
                if (++_count == 8) Emit();
            }
        }

        /// <summary>Fills the last byte with ones.</summary>
        public void Flush()
        {
            while (_count != 0)
            {
                _buffer = (_buffer << 1) | 1;
                if (++_count == 8) Emit();
            }
        }

        private void Emit()
        {
            output.Add((byte)_buffer);
            if (_buffer == 0xFF) output.Add(0);
            _buffer = 0;
            _count = 0;
        }
    }
}
