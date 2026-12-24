using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Cis.Graphics;

/// <summary>
/// Decodes the lossy pictures of WebP: the key frames of VP8 (RFC 6386), 4:2:0 luma and chroma predicted from their
/// neighbors, a transformed difference, and a filter over the blocks' edges. The decoder keeps its buffers, so decoding
/// the frames of an animation allocates only when one is larger than any before it.
/// </summary>
/// <remarks>
/// The result is libwebp's to the bit, its smooth upsampling of the chroma included, so a picture looks as it does in a
/// browser. Reads past the end of a partition are noticed macroblock by macroblock and, like anything else wrong,
/// throw <see cref="InvalidDataException"/>.
/// </remarks>
internal sealed partial class Vp8Decoder
{
    /// <summary>The bytes from one row of <see cref="_work"/> to the next.</summary>
    private const int WorkStride = 32;

    /// <summary>Where the macroblock being built starts in <see cref="_work"/>: each part has its neighbors above and to the left.</summary>
    private const int WorkY = WorkStride + 8, WorkU = (18 * WorkStride) + 8, WorkV = WorkU + 16;

    /// <summary>The modes of a whole macroblock (its luma or its chroma).</summary>
    private const int DcPrediction = 0, TrueMotion = 1, Vertical = 2, Horizontal = 3;

    /// <summary>The modes of a 4 × 4 block; the first four mean what a macroblock's do.</summary>
    private const byte RightDown = 4, VerticalRight = 5, LeftDown = 6, VerticalLeft = 7, HorizontalDown = 8, HorizontalUp = 9;

    private static ReadOnlySpan<byte> Zigzag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    /// <summary>Where each coefficient's probabilities start, by its band; one more, for after the last.</summary>
    private static ReadOnlySpan<byte> Bands => [0, 33, 66, 99, 198, 132, 165, 198, 198, 198, 198, 198, 198, 198, 198, 231, 0];

    private static ReadOnlySpan<byte> Category3 => [173, 148, 140];

    private static ReadOnlySpan<byte> Category4 => [176, 155, 140, 135];

    private static ReadOnlySpan<byte> Category5 => [180, 157, 141, 134, 130];

    private static ReadOnlySpan<byte> Category6 => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129];

    /// <summary>How strongly a macroblock's edges are filtered.</summary>
    private struct FilterStrength
    {
        public byte Limit;
        public byte InnerLimit;
        public byte HighVariance;
        public bool Inner;
    }

    /// <summary>A segment's steps between the values a coefficient can have: for the first coefficient and for the rest.</summary>
    private struct Quantizers
    {
        public int YDc, YAc, Y2Dc, Y2Ac, UvDc, UvAc;
    }

    private readonly byte[] _probabilities = new byte[4 * 8 * 3 * 11];
    private readonly byte[] _segmentProbabilities = new byte[3];
    private readonly Quantizers[] _quantizers = new Quantizers[4];
    private readonly FilterStrength[] _strengths = new FilterStrength[8];
    private readonly BoolReader[] _partitions = new BoolReader[8];
    private BoolReader _header;

    private readonly byte[] _work = new byte[WorkStride * 27];
    private readonly short[] _coefficients = new short[25 * 16];

    /// <summary>For each of the 24 blocks: 0 without coefficients, 1 with only the first, 2 with more.</summary>
    private readonly byte[] _filled = new byte[24];
    private readonly byte[] _modes = new byte[16];
    private readonly byte[] _leftModes = new byte[4];

    /// <summary>The 4 × 4 modes along the bottom of the macroblocks above.</summary>
    private byte[] _topModes = [];

    /// <summary>Whether the blocks along the bottom of the macroblocks above have coefficients: nine for each, 4 luma, 2 and 2 chroma, 1 for the luma's averages.</summary>
    private byte[] _topFilled = [];
    private readonly byte[] _leftFilled = new byte[9];
    private FilterStrength[] _filters = [];
    private byte[] _y = [];
    private byte[] _u = [];
    private byte[] _v = [];

    /// <summary>Reads the size from a VP8 key frame's header; false if it doesn't start like one.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length < 10 || (data[0] & 1) != 0 || data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        return width > 0 && height > 0;
    }

    /// <summary>Decodes a picture whose size was read before into opaque RGBA pixels.</summary>
    public void Decode(byte[] data, int offset, int length, int width, int height, Span<byte> rgba)
    {
        int across = (width + 15) >> 4, down = (height + 15) >> 4;
        var blocks = across * down;
        if (_y.Length < blocks * 256) (_y, _u, _v) = (new byte[blocks * 256], new byte[blocks * 64], new byte[blocks * 64]);
        if (_filters.Length < blocks) _filters = new FilterStrength[blocks];
        if (_topModes.Length < across * 4) (_topModes, _topFilled) = (new byte[across * 4], new byte[across * 9]);
        Array.Clear(_topModes);
        Array.Clear(_topFilled);

        ReadHeader(data, offset, length, out var partitions, out var updatesSegments, out var skipProbability, out var filter);
        for (var y = 0; y < down; y++)
        {
            ref var tokens = ref _partitions[y & (partitions - 1)];
            Array.Clear(_leftModes);
            Array.Clear(_leftFilled);
            for (var x = 0; x < across; x++)
            {
                var segment = 0;
                if (updatesSegments)
                {
                    segment = _header.Read(_segmentProbabilities[0]) == 0
                        ? _header.Read(_segmentProbabilities[1])
                        : 2 + _header.Read(_segmentProbabilities[2]);
                }
                var skips = skipProbability >= 0 && _header.Read(skipProbability) != 0;
                var small = ReadModes(x, out var mode, out var chromaMode);
                var filled = !skips && ReadCoefficients(ref tokens, x, small, _quantizers[segment]);
                if (skips)
                {
                    // The luma's averages keep their mark where there are none to skip.
                    var top = _topFilled.AsSpan(x * 9, 9);
                    top[..8].Clear();
                    _leftFilled.AsSpan(0, 8).Clear();
                    if (!small) top[8] = _leftFilled[8] = 0;
                }
                if (tokens.PastEnd) FailEnd();
                Reconstruct(x, y, across, small, mode, chromaMode, filled);
                var strength = _strengths[(segment * 2) + (small ? 1 : 0)];
                strength.Inner |= filled;
                _filters[(y * across) + x] = strength;
            }
            if (_header.PastEnd) FailEnd();
        }
        if (filter != Filter.None) FilterEdges(across, down, filter == Filter.Simple);
        Convert(width, height, across, rgba);
    }

    private enum Filter
    {
        None,
        Simple,
        Normal,
    }

    private void ReadHeader(byte[] data, int offset, int length, out int partitions, out bool updatesSegments, out int skipProbability, out Filter filter)
    {
        var picture = data.AsSpan(offset, length);
        var tag = picture[0] | (picture[1] << 8) | (picture[2] << 16);
        if (((tag >> 1) & 7) > 3) Fail("The WebP's picture is of a version there is none of.");
        if ((tag & 0x10) == 0) Fail("The WebP's picture says it is not to be shown.");
        var firstLength = tag >> 5;
        if (firstLength > length - 10) FailEnd();
        _header = new BoolReader(data, offset + 10, firstLength);
        // The color space, and whether values are known to need no clamping: neither changes anything here.
        _header.ReadValue(2);

        Span<int> quantizers = stackalloc int[4], levels = stackalloc int[4];
        quantizers.Clear();
        levels.Clear();
        updatesSegments = false;
        var absolute = true;
        var segmented = _header.ReadFlag();
        if (segmented)
        {
            updatesSegments = _header.ReadFlag();
            if (_header.ReadFlag())
            {
                absolute = _header.ReadFlag();
                foreach (ref var quantizer in quantizers) quantizer = _header.ReadOptional(7);
                foreach (ref var level in levels) level = _header.ReadOptional(6);
            }
            if (updatesSegments)
            {
                foreach (ref var probability in _segmentProbabilities.AsSpan()) probability = (byte)(_header.ReadFlag() ? _header.ReadValue(8) : 255);
            }
        }

        var simple = _header.ReadFlag();
        var filterLevel = _header.ReadValue(6);
        var sharpness = _header.ReadValue(3);
        int intraDelta = 0, smallDelta = 0;
        var adjusts = _header.ReadFlag();
        if (adjusts && _header.ReadFlag())
        {
            // Changes by what a macroblock is predicted from, then by its mode: a key frame has only the first of each.
            for (var i = 0; i < 8; i++)
            {
                var delta = _header.ReadOptional(6);
                if (i == 0) intraDelta = delta;
                else if (i == 4) smallDelta = delta;
            }
        }
        filter = filterLevel == 0 ? Filter.None : simple ? Filter.Simple : Filter.Normal;

        partitions = 1 << _header.ReadValue(2);
        ReadPartitions(data, offset + 10 + firstLength, offset + length, partitions);

        var baseQuantizer = _header.ReadValue(7);
        int yDc = _header.ReadOptional(4), y2Dc = _header.ReadOptional(4), y2Ac = _header.ReadOptional(4), uvDc = _header.ReadOptional(4), uvAc = _header.ReadOptional(4);
        for (var i = 0; i < 4; i++)
        {
            var q = !segmented ? baseQuantizer : absolute ? quantizers[i] : quantizers[i] + baseQuantizer;
            _quantizers[i] = new Quantizers
            {
                YDc = DcQuantizers[Math.Clamp(q + yDc, 0, 127)],
                YAc = AcQuantizers[Math.Clamp(q, 0, 127)],
                Y2Dc = DcQuantizers[Math.Clamp(q + y2Dc, 0, 127)] * 2,
                Y2Ac = Math.Max(8, AcQuantizers[Math.Clamp(q + y2Ac, 0, 127)] * 155 / 100),
                UvDc = DcQuantizers[Math.Clamp(q + uvDc, 0, 117)],
                UvAc = AcQuantizers[Math.Clamp(q + uvAc, 0, 127)],
            };
            var level = !segmented ? filterLevel : absolute ? levels[i] : levels[i] + filterLevel;
            _strengths[i * 2] = Strength(level + intraDelta, sharpness, small: false);
            _strengths[(i * 2) + 1] = Strength(level + intraDelta + smallDelta, sharpness, small: true);
        }

        // Whether to keep the probabilities for later frames, of which there are none.
        _header.ReadFlag();
        for (var i = 0; i < _probabilities.Length; i++)
        {
            _probabilities[i] = _header.Read(CoefficientUpdateProbabilities[i]) != 0 ? (byte)_header.ReadValue(8) : DefaultCoefficientProbabilities[i];
        }
        skipProbability = _header.ReadFlag() ? _header.ReadValue(8) : -1;
        if (_header.PastEnd) FailEnd();
    }

    private void ReadPartitions(byte[] data, int start, int end, int count)
    {
        var sizes = start;
        start += 3 * (count - 1);
        if (start >= end) FailEnd();
        for (var i = 0; i < count; i++)
        {
            var size = end - start;
            if (i < count - 1)
            {
                size = Math.Min(size, data[sizes] | (data[sizes + 1] << 8) | (data[sizes + 2] << 16));
                sizes += 3;
            }
            _partitions[i] = new BoolReader(data, start, size);
            start += size;
        }
    }

    private static FilterStrength Strength(int level, int sharpness, bool small)
    {
        level = Math.Clamp(level, 0, 63);
        if (level == 0) return default;
        var inner = level;
        if (sharpness > 0) inner = Math.Min(inner >> (sharpness > 4 ? 2 : 1), 9 - sharpness);
        inner = Math.Max(1, inner);
        return new FilterStrength
        {
            Limit = (byte)((2 * level) + inner),
            InnerLimit = (byte)inner,
            HighVariance = (byte)(level >= 40 ? 2 : level >= 15 ? 1 : 0),
            Inner = small,
        };
    }

    /// <summary>Reads a macroblock's modes; true if its luma is predicted in 4 × 4 blocks, whose modes are then in <see cref="_modes"/>.</summary>
    private bool ReadModes(int x, out int mode, out int chromaMode)
    {
        var top = _topModes.AsSpan(x * 4, 4);
        var small = _header.Read(145) == 0;
        mode = DcPrediction;
        if (!small)
        {
            mode = _header.Read(156) != 0 ? (_header.Read(128) != 0 ? TrueMotion : Horizontal) : _header.Read(163) != 0 ? Vertical : DcPrediction;
            top.Fill((byte)mode);
            _leftModes.AsSpan().Fill((byte)mode);
        }
        else
        {
            for (var row = 0; row < 4; row++)
            {
                var left = _leftModes[row];
                for (var column = 0; column < 4; column++)
                {
                    left = ReadSmallMode(SubblockModeProbabilities.Slice((((top[column] * 10) + left) * 9), 9));
                    top[column] = left;
                    _modes[(row * 4) + column] = left;
                }
                _leftModes[row] = left;
            }
        }
        chromaMode = _header.Read(142) == 0 ? DcPrediction : _header.Read(114) == 0 ? Vertical : _header.Read(183) != 0 ? TrueMotion : Horizontal;
        return small;
    }

    private byte ReadSmallMode(ReadOnlySpan<byte> probabilities)
    {
        if (_header.Read(probabilities[0]) == 0) return DcPrediction;
        if (_header.Read(probabilities[1]) == 0) return TrueMotion;
        if (_header.Read(probabilities[2]) == 0) return Vertical;
        if (_header.Read(probabilities[3]) == 0)
        {
            if (_header.Read(probabilities[4]) == 0) return Horizontal;
            return _header.Read(probabilities[5]) == 0 ? RightDown : VerticalRight;
        }
        if (_header.Read(probabilities[6]) == 0) return LeftDown;
        if (_header.Read(probabilities[7]) == 0) return VerticalLeft;
        return _header.Read(probabilities[8]) == 0 ? HorizontalDown : HorizontalUp;
    }

    /// <summary>Reads a macroblock's coefficients, multiplied by their steps; false if it has none.</summary>
    private bool ReadCoefficients(ref BoolReader tokens, int x, bool small, in Quantizers quantizers)
    {
        var top = _topFilled.AsSpan(x * 9, 9);
        var left = _leftFilled.AsSpan();
        Array.Clear(_coefficients);
        var first = 0;
        var kind = 3;
        if (!small)
        {
            // The blocks' averages are a block of their own, transformed again.
            var averages = _coefficients.AsSpan(24 * 16, 16);
            var count = ReadBlock(ref tokens, 1, top[8] + left[8], 0, quantizers.Y2Dc, quantizers.Y2Ac, averages);
            top[8] = left[8] = (byte)(count > 0 ? 1 : 0);
            SpreadAverages(averages, _coefficients);
            first = 1;
            kind = 0;
        }
        var any = false;
        for (var block = 0; block < 16; block++)
        {
            int column = block & 3, row = block >> 2;
            var coefficients = _coefficients.AsSpan(block * 16, 16);
            var count = ReadBlock(ref tokens, kind, top[column] + left[row], first, quantizers.YDc, quantizers.YAc, coefficients);
            top[column] = left[row] = (byte)(count > first ? 1 : 0);
            any |= Mark(block, count, coefficients[0]);
        }
        for (var block = 16; block < 24; block++)
        {
            // Two columns and two rows of U, then of V.
            int plane = (block - 16) >> 2, column = 4 + (plane * 2) + (block & 1), row = 4 + (plane * 2) + ((block >> 1) & 1);
            var coefficients = _coefficients.AsSpan(block * 16, 16);
            var count = ReadBlock(ref tokens, 2, top[column] + left[row], 0, quantizers.UvDc, quantizers.UvAc, coefficients);
            top[column] = left[row] = (byte)(count > 0 ? 1 : 0);
            any |= Mark(block, count, coefficients[0]);
        }
        return any;
    }

    private bool Mark(int block, int count, short average)
    {
        var filled = count > 1 ? 2 : average != 0 ? 1 : 0;
        _filled[block] = (byte)filled;
        return filled != 0;
    }

    /// <summary>Reads a block's coefficients from <paramref name="n"/> on; returns the place after the last that isn't zero.</summary>
    private int ReadBlock(ref BoolReader tokens, int kind, int context, int n, int dc, int ac, Span<short> output)
    {
        var probabilities = _probabilities.AsSpan(kind * 264, 264);
        var p = probabilities.Slice(Bands[n] + (context * 11), 11);
        for (; n < 16; n++)
        {
            if (tokens.Read(p[0]) == 0) return n;
            while (tokens.Read(p[1]) == 0)
            {
                if (++n == 16) return 16;
                p = probabilities.Slice(Bands[n], 11);
            }
            var next = Bands[n + 1];
            int value;
            if (tokens.Read(p[2]) == 0)
            {
                value = 1;
                p = probabilities.Slice(next + 11, 11);
            }
            else
            {
                value = ReadLarge(ref tokens, p);
                p = probabilities.Slice(next + 22, 11);
            }
            if (tokens.Read(128) != 0) value = -value;
            output[Zigzag[n]] = (short)(value * (n > 0 ? ac : dc));
        }
        return 16;
    }

    private static int ReadLarge(ref BoolReader tokens, ReadOnlySpan<byte> p)
    {
        if (tokens.Read(p[3]) == 0) return tokens.Read(p[4]) == 0 ? 2 : 3 + tokens.Read(p[5]);
        if (tokens.Read(p[6]) == 0)
        {
            if (tokens.Read(p[7]) == 0) return 5 + tokens.Read(159);
            var high = tokens.Read(165);
            return 7 + (2 * high) + tokens.Read(145);
        }
        var upper = tokens.Read(p[8]);
        var category = (2 * upper) + tokens.Read(p[9 + upper]);
        var bits = category switch { 0 => Category3, 1 => Category4, 2 => Category5, _ => Category6 };
        var value = 0;
        foreach (var probability in bits) value = (value << 1) + tokens.Read(probability);
        return value + 3 + (8 << category);
    }

    /// <summary>The inverse Walsh–Hadamard transform: each result is the first coefficient of one luma block.</summary>
    private static void SpreadAverages(ReadOnlySpan<short> input, Span<short> output)
    {
        Span<int> t = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            int a0 = input[i] + input[12 + i], a1 = input[4 + i] + input[8 + i], a2 = input[4 + i] - input[8 + i], a3 = input[i] - input[12 + i];
            (t[i], t[8 + i], t[4 + i], t[12 + i]) = (a0 + a1, a0 - a1, a3 + a2, a3 - a2);
        }
        for (var i = 0; i < 4; i++)
        {
            var dc = t[i * 4] + 3;
            int a0 = dc + t[(i * 4) + 3], a1 = t[(i * 4) + 1] + t[(i * 4) + 2], a2 = t[(i * 4) + 1] - t[(i * 4) + 2], a3 = dc - t[(i * 4) + 3];
            output[(i * 64) + 0] = (short)((a0 + a1) >> 3);
            output[(i * 64) + 16] = (short)((a3 + a2) >> 3);
            output[(i * 64) + 32] = (short)((a0 - a1) >> 3);
            output[(i * 64) + 48] = (short)((a3 - a2) >> 3);
        }
    }

    /// <summary>
    /// Predicts a macroblock from its neighbors as they were before filtering (the edges are filtered when the whole
    /// picture is built), adds its difference and stores it. Outside the picture there is 127 above and 129 to the left.
    /// </summary>
    private void Reconstruct(int x, int y, int across, bool small, int mode, int chromaMode, bool filled)
    {
        var work = _work.AsSpan();
        int strideY = across * 16, strideUv = across * 8;
        Surround(work[(WorkY - WorkStride - 1)..], _y, (((y * strideY) + x) * 16), strideY, 16, x > 0, y > 0);
        Surround(work[(WorkU - WorkStride - 1)..], _u, (((y * strideUv) + x) * 8), strideUv, 8, x > 0, y > 0);
        Surround(work[(WorkV - WorkStride - 1)..], _v, (((y * strideUv) + x) * 8), strideUv, 8, x > 0, y > 0);

        if (small)
        {
            // The four pixels above and to the right, which the right column's blocks all use, whatever is above them.
            var corner = work.Slice(WorkY - WorkStride + 16, 4);
            if (y == 0) corner.Fill(127);
            else if (x == across - 1) corner.Fill(work[WorkY - WorkStride + 15]);
            else _y.AsSpan((((y * strideY) + x) * 16) - strideY + 16, 4).CopyTo(corner);
            for (var row = 4; row < 16; row += 4) corner.CopyTo(work[(WorkY + ((row - 1) * WorkStride) + 16)..]);
            for (var block = 0; block < 16; block++)
            {
                var at = WorkY + ((block >> 2) * 4 * WorkStride) + ((block & 3) * 4);
                PredictSmall(work, at, _modes[block]);
                if (filled) AddDifference(block, work[at..]);
            }
        }
        else
        {
            Predict(work, WorkY, 16, mode, x > 0, y > 0);
            for (var block = 0; filled && block < 16; block++) AddDifference(block, work[(WorkY + ((block >> 2) * 4 * WorkStride) + ((block & 3) * 4))..]);
        }
        Predict(work, WorkU, 8, chromaMode, x > 0, y > 0);
        Predict(work, WorkV, 8, chromaMode, x > 0, y > 0);
        for (var block = 16; filled && block < 24; block++)
        {
            AddDifference(block, work[((block < 20 ? WorkU : WorkV) + (((block >> 1) & 1) * 4 * WorkStride) + ((block & 1) * 4))..]);
        }

        Store(work[WorkY..], _y.AsSpan((((y * strideY) + x) * 16)), strideY, 16);
        Store(work[WorkU..], _u.AsSpan((((y * strideUv) + x) * 8)), strideUv, 8);
        Store(work[WorkV..], _v.AsSpan((((y * strideUv) + x) * 8)), strideUv, 8);
    }

    /// <summary>Puts the pixels above and to the left of a block into <paramref name="work"/>, which starts at the corner between them.</summary>
    private static void Surround(Span<byte> work, byte[] plane, int at, int stride, int size, bool hasLeft, bool hasTop)
    {
        work[0] = hasTop ? hasLeft ? plane[at - stride - 1] : (byte)129 : (byte)127;
        if (hasTop) plane.AsSpan(at - stride, size).CopyTo(work[1..]);
        else work.Slice(1, size).Fill(127);
        for (var i = 0; i < size; i++) work[(i + 1) * WorkStride] = hasLeft ? plane[at + (i * stride) - 1] : (byte)129;
    }

    private static void Store(ReadOnlySpan<byte> work, Span<byte> plane, int stride, int size)
    {
        for (var i = 0; i < size; i++) work.Slice(i * WorkStride, size).CopyTo(plane[(i * stride)..]);
    }

    private static void Predict(Span<byte> work, int at, int size, int mode, bool hasLeft, bool hasTop)
    {
        var top = work.Slice(at - WorkStride, size);
        switch (mode)
        {
            case Vertical:
                for (var i = 0; i < size; i++) top.CopyTo(work[(at + (i * WorkStride))..]);
                break;
            case Horizontal:
                for (var i = 0; i < size; i++) work.Slice(at + (i * WorkStride), size).Fill(work[at + (i * WorkStride) - 1]);
                break;
            case TrueMotion:
                PredictMotion(work, at, size);
                break;
            default:
                // The mean of what there is: neither has one, 128.
                int sum = 0, count = 0;
                if (hasTop)
                {
                    foreach (var value in top) sum += value;
                    count += size;
                }
                if (hasLeft)
                {
                    for (var i = 0; i < size; i++) sum += work[at + (i * WorkStride) - 1];
                    count += size;
                }
                var mean = count == 0 ? (byte)128 : (byte)((sum + (count / 2)) / count);
                for (var i = 0; i < size; i++) work.Slice(at + (i * WorkStride), size).Fill(mean);
                break;
        }
    }

    private static void PredictMotion(Span<byte> work, int at, int size)
    {
        var top = work.Slice(at - WorkStride, size);
        var corner = work[at - WorkStride - 1];
        for (var i = 0; i < size; i++)
        {
            var row = work.Slice(at + (i * WorkStride), size);
            var difference = work[at + (i * WorkStride) - 1] - corner;
            for (var j = 0; j < row.Length; j++) row[j] = Clip(top[j] + difference);
        }
    }

    private static byte Mean(int a, int b) => (byte)((a + b + 1) >> 1);

    private static byte Mean(int a, int b, int c) => (byte)((a + (2 * b) + c + 2) >> 2);

    private static void PredictSmall(Span<byte> work, int at, byte mode)
    {
        // The pixels around the block, from below on the left up to the corner and on to the right.
        int l = work[at + (3 * WorkStride) - 1], k = work[at + (2 * WorkStride) - 1], j = work[at + WorkStride - 1], i = work[at - 1], x = work[at - WorkStride - 1];
        var above = work.Slice(at - WorkStride, 8);
        int a = above[0], b = above[1], c = above[2], d = above[3], e = above[4], f = above[5], g = above[6], h = above[7];
        var r0 = work.Slice(at, 4);
        var r1 = work.Slice(at + WorkStride, 4);
        var r2 = work.Slice(at + (2 * WorkStride), 4);
        var r3 = work.Slice(at + (3 * WorkStride), 4);
        switch (mode)
        {
            case TrueMotion:
                PredictMotion(work, at, 4);
                break;
            case Vertical:
                (r0[0], r0[1], r0[2], r0[3]) = (Mean(x, a, b), Mean(a, b, c), Mean(b, c, d), Mean(c, d, e));
                r0.CopyTo(r1);
                r0.CopyTo(r2);
                r0.CopyTo(r3);
                break;
            case Horizontal:
                r0.Fill(Mean(x, i, j));
                r1.Fill(Mean(i, j, k));
                r2.Fill(Mean(j, k, l));
                r3.Fill(Mean(k, l, l));
                break;
            case RightDown:
                r3[0] = Mean(j, k, l);
                r3[1] = r2[0] = Mean(i, j, k);
                r3[2] = r2[1] = r1[0] = Mean(x, i, j);
                r3[3] = r2[2] = r1[1] = r0[0] = Mean(a, x, i);
                r2[3] = r1[2] = r0[1] = Mean(b, a, x);
                r1[3] = r0[2] = Mean(c, b, a);
                r0[3] = Mean(d, c, b);
                break;
            case LeftDown:
                r0[0] = Mean(a, b, c);
                r0[1] = r1[0] = Mean(b, c, d);
                r0[2] = r1[1] = r2[0] = Mean(c, d, e);
                r0[3] = r1[2] = r2[1] = r3[0] = Mean(d, e, f);
                r1[3] = r2[2] = r3[1] = Mean(e, f, g);
                r2[3] = r3[2] = Mean(f, g, h);
                r3[3] = Mean(g, h, h);
                break;
            case VerticalRight:
                r0[0] = r2[1] = Mean(x, a);
                r0[1] = r2[2] = Mean(a, b);
                r0[2] = r2[3] = Mean(b, c);
                r0[3] = Mean(c, d);
                r3[0] = Mean(k, j, i);
                r2[0] = Mean(j, i, x);
                r1[0] = r3[1] = Mean(i, x, a);
                r1[1] = r3[2] = Mean(x, a, b);
                r1[2] = r3[3] = Mean(a, b, c);
                r1[3] = Mean(b, c, d);
                break;
            case VerticalLeft:
                r0[0] = Mean(a, b);
                r0[1] = r2[0] = Mean(b, c);
                r0[2] = r2[1] = Mean(c, d);
                r0[3] = r2[2] = Mean(d, e);
                r1[0] = Mean(a, b, c);
                r1[1] = r3[0] = Mean(b, c, d);
                r1[2] = r3[1] = Mean(c, d, e);
                r1[3] = r3[2] = Mean(d, e, f);
                r2[3] = Mean(e, f, g);
                r3[3] = Mean(f, g, h);
                break;
            case HorizontalUp:
                r0[0] = Mean(i, j);
                r0[2] = r1[0] = Mean(j, k);
                r1[2] = r2[0] = Mean(k, l);
                r0[1] = Mean(i, j, k);
                r0[3] = r1[1] = Mean(j, k, l);
                r1[3] = r2[1] = Mean(k, l, l);
                r2[2] = r2[3] = (byte)l;
                r3.Fill((byte)l);
                break;
            case HorizontalDown:
                r0[0] = r1[2] = Mean(i, x);
                r1[0] = r2[2] = Mean(j, i);
                r2[0] = r3[2] = Mean(k, j);
                r3[0] = Mean(l, k);
                r0[3] = Mean(a, b, c);
                r0[2] = Mean(x, a, b);
                r0[1] = r1[3] = Mean(i, x, a);
                r1[1] = r2[3] = Mean(j, i, x);
                r2[1] = r3[3] = Mean(k, j, i);
                r3[1] = Mean(l, k, j);
                break;
            default:
                var mean = (byte)((a + b + c + d + i + j + k + l + 4) >> 3);
                r0.Fill(mean);
                r1.Fill(mean);
                r2.Fill(mean);
                r3.Fill(mean);
                break;
        }
    }

    /// <summary>Adds a block's inverse transform to its prediction.</summary>
    private void AddDifference(int block, Span<byte> target)
    {
        var filled = _filled[block];
        if (filled == 0) return;
        ReadOnlySpan<short> input = _coefficients.AsSpan(block * 16, 16);
        if (filled == 1)
        {
            var difference = (input[0] + 4) >> 3;
            for (var row = 0; row < 4; row++)
            {
                var pixels = target.Slice(row * WorkStride, 4);
                for (var i = 0; i < pixels.Length; i++) pixels[i] = Clip(pixels[i] + difference);
            }
            return;
        }
        Span<int> t = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            int a = input[i] + input[8 + i], b = input[i] - input[8 + i];
            int c = Sine(input[4 + i]) - Cosine(input[12 + i]), d = Cosine(input[4 + i]) + Sine(input[12 + i]);
            (t[i * 4], t[(i * 4) + 1], t[(i * 4) + 2], t[(i * 4) + 3]) = (a + d, b + c, b - c, a - d);
        }
        for (var i = 0; i < 4; i++)
        {
            var dc = t[i] + 4;
            int a = dc + t[8 + i], b = dc - t[8 + i];
            int c = Sine(t[4 + i]) - Cosine(t[12 + i]), d = Cosine(t[4 + i]) + Sine(t[12 + i]);
            var pixels = target.Slice(i * WorkStride, 4);
            pixels[0] = Clip(pixels[0] + ((a + d) >> 3));
            pixels[1] = Clip(pixels[1] + ((b + c) >> 3));
            pixels[2] = Clip(pixels[2] + ((b - c) >> 3));
            pixels[3] = Clip(pixels[3] + ((a - d) >> 3));
        }
    }

    /// <summary><paramref name="value"/> times √2 cos(π/8), in 16 bits of fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Cosine(int value) => ((value * 20091) >> 16) + value;

    /// <summary><paramref name="value"/> times √2 sin(π/8), in 16 bits of fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Sine(int value) => (value * 35468) >> 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip(int value) => (uint)value <= 255 ? (byte)value : value < 0 ? (byte)0 : (byte)255;

    [DoesNotReturn]
    private static void FailEnd() => Fail("The WebP's picture ends early.");

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);

    /// <summary>The arithmetic decoder of section 7: one bit at a time, each with a probability of being zero in 256ths.</summary>
    private struct BoolReader
    {
        private readonly byte[] _data;
        private int _position;
        private readonly int _end;

        /// <summary>The data read ahead, <see cref="_bits"/> + 8 bits of it still to use.</summary>
        private ulong _value;

        /// <summary>The range less one, so it is 127 to 254.</summary>
        private uint _range;
        private int _bits;

        public BoolReader(byte[] data, int start, int length)
        {
            (_data, _position, _end, _value, _range, _bits) = (data, start, start + length, 0, 254, -8);
            Fill();
        }

        /// <summary>Whether bits were read that the data hasn't got; they read as zeros.</summary>
        public bool PastEnd { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Read(int probability)
        {
            if (_bits < 0) Fill();
            var range = _range;
            var split = (range * (uint)probability) >> 8;
            var bit = 0;
            if ((uint)(_value >> _bits) > split)
            {
                range -= split;
                _value -= (ulong)(split + 1) << _bits;
                bit = 1;
            }
            else
            {
                range = split + 1;
            }
            var shift = 7 ^ BitOperations.Log2(range);
            _range = (range << shift) - 1;
            _bits -= shift;
            return bit;
        }

        private void Fill()
        {
            if (_end - _position >= 8)
            {
                _value = (_value << 56) | (BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(_position)) >> 8);
                _position += 7;
                _bits += 56;
                return;
            }
            _value <<= 8;
            _bits += 8;
            if (_position < _end) _value |= _data[_position++];
            else PastEnd = true;
        }

        public bool ReadFlag() => Read(128) != 0;

        /// <summary>A number of <paramref name="bits"/> bits, the most significant first.</summary>
        public int ReadValue(int bits)
        {
            var value = 0;
            while (bits-- > 0) value = (value << 1) | Read(128);
            return value;
        }

        /// <summary>A flag, and if it is set a number and its sign; else zero.</summary>
        public int ReadOptional(int bits)
        {
            if (!ReadFlag()) return 0;
            var value = ReadValue(bits);
            return ReadFlag() ? -value : value;
        }
    }
}
