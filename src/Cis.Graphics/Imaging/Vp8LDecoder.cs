using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Cis.Graphics;

/// <summary>
/// Decodes the lossless pictures of WebP (VP8L): prefix-coded pixels, copies and a color cache, and the four transforms
/// that are undone afterwards. The decoder keeps its buffers, so decoding the frames of an animation allocates only
/// when one needs more than any before it.
/// </summary>
/// <remarks>
/// Follows the bitstream's specification (RFC 9649) as libwebp implements it, where the specification leaves room. Every
/// read is checked for the end of the data, every copy for the picture's bounds, and every code for being complete, and
/// damage throws <see cref="InvalidDataException"/>. Work and memory are bounded by the picture's pixels and the data's
/// length: tables are no larger than their codes need, and only those of code groups some pixel uses are kept.
/// </remarks>
internal sealed class Vp8LDecoder
{
    private const int LiteralCodes = 256, LengthCodes = 24, DistanceCodes = 40, MaxCacheBits = 11, MaxCodeLength = 15, RootBits = 8;

    /// <summary>The five codes of a group, in the order the data gives them.</summary>
    private const int Green = 0, Red = 1, Blue = 2, Alpha = 3, Distance = 4, CodesPerGroup = 5;

    private const int Predictor = 0, CrossColor = 1, SubtractGreen = 2, ColorIndexing = 3;

    private static ReadOnlySpan<byte> CodeLengthOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>Short distances as places near the pixel: rows up in the high four bits, 8 less the columns left in the low.</summary>
    private static ReadOnlySpan<byte> NearDistances =>
    [
        0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1A, 0x26, 0x2A, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1B, 0x36, 0x3A,
        0x25, 0x2B, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1C, 0x35, 0x3B, 0x46, 0x4A, 0x24, 0x2C, 0x58, 0x45, 0x4B, 0x34, 0x3C, 0x03,
        0x57, 0x59, 0x13, 0x1D, 0x56, 0x5A, 0x23, 0x2D, 0x44, 0x4C, 0x55, 0x5B, 0x33, 0x3D, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1E,
        0x66, 0x6A, 0x22, 0x2E, 0x54, 0x5C, 0x43, 0x4D, 0x65, 0x6B, 0x32, 0x3E, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5D, 0x11, 0x1F,
        0x64, 0x6C, 0x42, 0x4E, 0x76, 0x7A, 0x21, 0x2F, 0x75, 0x7B, 0x31, 0x3F, 0x63, 0x6D, 0x52, 0x5E, 0x00, 0x74, 0x7C, 0x41,
        0x4F, 0x10, 0x20, 0x62, 0x6E, 0x30, 0x73, 0x7D, 0x51, 0x5F, 0x40, 0x72, 0x7E, 0x61, 0x6F, 0x50, 0x71, 0x7F, 0x60, 0x70,
    ];

    /// <summary>One prefix code: where its table starts in <see cref="_tables"/> and the bits its first level is indexed by.</summary>
    private struct Code
    {
        public int Start;
        public uint Mask;
    }

    private struct Transform
    {
        public int Type;
        public int Bits;
        public int Width;
        public int Height;
    }

    private readonly int[] _codeLengths = new int[LiteralCodes + LengthCodes + (1 << MaxCacheBits)];
    private readonly ushort[] _sorted = new ushort[LiteralCodes + LengthCodes + (1 << MaxCacheBits)];
    private readonly uint[] _cache = new uint[1 << MaxCacheBits];
    private readonly Transform[] _transforms = new Transform[4];

    /// <summary>Each transform type's data: a mode or multipliers for each block, or a palette.</summary>
    private readonly uint[][] _transformData = [[], [], [], []];

    /// <summary>Two-level tables: an entry is the symbol times 256 plus its code's length, or the second level's place and bits.</summary>
    private int[] _tables = [];
    private int _tablesUsed;
    private Code[] _codes = [];
    private uint[] _groupImage = [];
    private int[] _groupMap = [];
    private uint[] _pixels = [];

    private byte[] _data = [];
    private int _position;
    private int _end;
    private ulong _bits;

    /// <summary>How many of <see cref="_bits"/> are data; less than zero once more was read than there was.</summary>
    private int _bitCount;

    /// <summary>Reads the size from a VP8L chunk's header; false if it doesn't start like one.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height, out bool hasAlpha)
    {
        (width, height, hasAlpha) = (0, 0, false);
        if (data.Length < 5 || data[0] != 0x2F) return false;
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
        if (bits >> 29 != 0) return false;
        (width, height, hasAlpha) = ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1, ((bits >> 28) & 1) != 0);
        return true;
    }

    /// <summary>
    /// Decodes a picture of a size read before (<see cref="TryReadSize"/>, or a lossy picture's for its alpha, whose data
    /// has no header) into 0xAARRGGBB pixels, straight alpha; valid until the next call.
    /// </summary>
    public ReadOnlySpan<uint> Decode(byte[] data, int offset, int length, int width, int height, bool hasHeader)
    {
        (_data, _position, _end, _bits, _bitCount) = (data, offset + (hasHeader ? 5 : 0), offset + length, 0, 0);
        var count = width * height;

        // The transforms, in the order the encoder made them, so they are undone from the last. Each comes once at most.
        int transforms = 0, seen = 0, packedWidth = width;
        while (Read(1) != 0)
        {
            var type = Read(2);
            if ((seen & (1 << type)) != 0) Fail("The WebP has the same transform twice.");
            seen |= 1 << type;
            var transform = new Transform { Type = type, Width = packedWidth, Height = height };
            if (type is Predictor or CrossColor)
            {
                transform.Bits = Read(3) + 2;
                int across = SubSample(packedWidth, transform.Bits), down = SubSample(height, transform.Bits);
                DecodeImage(ref _transformData[type], across, down, isMain: false);
            }
            else if (type == ColorIndexing)
            {
                var colors = Read(8) + 1;
                transform.Bits = colors > 16 ? 0 : colors > 4 ? 1 : colors > 2 ? 2 : 3;
                DecodeImage(ref _transformData[type], colors, 1, isMain: false);
                ExpandPalette(colors, transform.Bits);
                packedWidth = SubSample(packedWidth, transform.Bits);
            }
            _transforms[transforms++] = transform;
        }

        if (_pixels.Length < count) _pixels = new uint[count];
        DecodeImage(ref _pixels, packedWidth, height, isMain: true);
        while (transforms-- > 0) Undo(_transforms[transforms]);
        return _pixels.AsSpan(0, count);
    }

    private static int SubSample(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    /// <summary>
    /// Decodes an entropy-coded image: the picture (<paramref name="isMain"/>, which may use several code groups), or one
    /// that describes it.
    /// </summary>
    private void DecodeImage(ref uint[] pixels, int width, int height, bool isMain)
    {
        var cacheBits = 0;
        if (Read(1) != 0)
        {
            cacheBits = Read(4);
            if (cacheBits is < 1 or > MaxCacheBits) Fail("The WebP has a color cache of a size there is none of.");
        }
        int groupBits = 0, groups = 1, declared = 1;
        if (isMain && Read(1) != 0)
        {
            groupBits = Read(3) + 2;
            int across = SubSample(width, groupBits), down = SubSample(height, groupBits);
            DecodeImage(ref _groupImage, across, down, isMain: false);
            (groups, declared) = MapGroups(_groupImage.AsSpan(0, across * down));
        }
        if (_bitCount < 0) FailEnd();
        ReadGroups(cacheBits, groups, declared, mapped: isMain && groupBits > 0);

        var count = width * height;
        if (pixels.Length < count) pixels = new uint[count];
        if (cacheBits > 0) Array.Clear(_cache, 0, 1 << cacheBits);
        DecodePixels(pixels.AsSpan(0, count), width, cacheBits, groupBits);
    }

    /// <summary>
    /// Turns the group image's pixels into group numbers, renumbered so that only groups some block uses have one: the
    /// data may name many more than it uses. Returns how many are used, and how many the data has codes for.
    /// </summary>
    private (int Used, int Declared) MapGroups(Span<uint> image)
    {
        var largest = 0u;
        foreach (ref var pixel in image)
        {
            pixel = (pixel >> 8) & 0xFFFF;
            largest = Math.Max(largest, pixel);
        }
        var declared = (int)largest + 1;
        if (_groupMap.Length < declared) _groupMap = new int[declared];
        var map = _groupMap.AsSpan(0, declared);
        map.Fill(-1);
        var used = 0;
        foreach (ref var pixel in image)
        {
            ref var number = ref map[(int)pixel];
            if (number < 0) number = used++;
            pixel = (uint)number;
        }
        return (used, declared);
    }

    private void ReadGroups(int cacheBits, int groups, int declared, bool mapped)
    {
        // A group takes 20 bits at least: more of them than the data has room for is damage, found before allocating.
        if (declared * 20L > ((_end - _position) * 8L) + Math.Max(0, _bitCount)) FailEnd();
        if (_codes.Length < groups * CodesPerGroup) _codes = new Code[groups * CodesPerGroup];
        _tablesUsed = 0;
        for (var i = 0; i < declared; i++)
        {
            var number = mapped ? _groupMap[i] : i;
            for (var code = 0; code < CodesPerGroup; code++)
            {
                var symbols = code switch
                {
                    Green => LiteralCodes + LengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0),
                    Distance => DistanceCodes,
                    _ => LiteralCodes,
                };
                // An unused group's codes are read, as the next group's follow them, and checked, but not kept.
                var keep = _tablesUsed;
                var built = ReadCode(symbols);
                if (number >= 0) _codes[(number * CodesPerGroup) + code] = built;
                else _tablesUsed = keep;
            }
        }
    }

    private Code ReadCode(int symbols)
    {
        var lengths = _codeLengths.AsSpan(0, Math.Max(symbols, LiteralCodes));
        lengths.Clear();
        if (Read(1) != 0)
        {
            // One or two symbols, spelled out.
            var two = Read(1) != 0;
            lengths[Read(Read(1) == 0 ? 1 : 8)] = 1;
            if (two) lengths[Read(8)] = 1;
        }
        else
        {
            Span<int> codeLengthLengths = stackalloc int[19];
            codeLengthLengths.Clear();
            var count = Read(4) + 4;
            for (var i = 0; i < count; i++) codeLengthLengths[CodeLengthOrder[i]] = Read(3);
            ReadCodeLengths(codeLengthLengths, lengths[..symbols]);
        }
        if (_bitCount < 0) FailEnd();
        return Build(lengths[..symbols]);
    }

    private void ReadCodeLengths(ReadOnlySpan<int> codeLengthLengths, Span<int> lengths)
    {
        var start = _tablesUsed;
        var code = Build(codeLengthLengths);
        var left = lengths.Length;
        if (Read(1) != 0)
        {
            left = 2 + Read(2 + (2 * Read(3)));
            if (left > lengths.Length) Fail("The WebP has more code lengths than codes.");
        }
        var previous = 8;
        for (var symbol = 0; symbol < lengths.Length && left > 0; left--)
        {
            Refill();
            var length = ReadSymbol(code);
            if (_bitCount < 0) FailEnd();
            if (length < 16)
            {
                lengths[symbol++] = length;
                if (length != 0) previous = length;
                continue;
            }
            var repeat = length switch { 16 => 3 + Read(2), 17 => 3 + Read(3), _ => 11 + Read(7) };
            if (symbol + repeat > lengths.Length) Fail("The WebP has more code lengths than codes.");
            if (length == 16) lengths.Slice(symbol, repeat).Fill(previous);
            symbol += repeat;
        }
        // The table has done its work: the next takes its place.
        _tablesUsed = start;
    }

    /// <summary>
    /// Builds a canonical code's table: a first level indexed by as many bits as the longest code has (eight at most),
    /// whose entries for longer codes lead to second levels. A code of one symbol takes no bits.
    /// </summary>
    private Code Build(ReadOnlySpan<int> lengths)
    {
        Span<int> counts = stackalloc int[MaxCodeLength + 1];
        counts.Clear();
        foreach (var length in lengths) counts[length]++;
        var used = lengths.Length - counts[0];
        if (used == 0) Fail("The WebP has a code of no symbols.");
        Span<int> offsets = stackalloc int[MaxCodeLength + 2];
        offsets[1] = 0;
        int longest = 0, left = 1;
        for (var length = 1; length <= MaxCodeLength; length++)
        {
            offsets[length + 1] = offsets[length] + counts[length];
            if (counts[length] > 0) longest = length;
            left = (left << 1) - counts[length];
            if (left < 0 && used > 1) Fail("The WebP has more codes than their lengths have room for.");
        }
        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            if (lengths[symbol] > 0) _sorted[offsets[lengths[symbol]]++] = (ushort)symbol;
        }
        var start = _tablesUsed;
        if (used == 1)
        {
            Reserve(1);
            _tables[start] = _sorted[0] << 8;
            return new Code { Start = start, Mask = 0 };
        }
        if (left != 0) Fail("The WebP has an incomplete code.");

        var rootBits = Math.Min(longest, RootBits);
        var rootSize = 1 << rootBits;
        Reserve(rootSize);
        int index = 0, key = 0;
        for (int length = 1, step = 2; length <= rootBits; length++, step <<= 1)
        {
            for (var i = counts[length]; i > 0; i--)
            {
                Replicate(start + key, step, rootSize, (_sorted[index++] << 8) | length);
                key = NextKey(key, length);
            }
        }
        int low = -1, table = start, tableSize = 0;
        for (int length = rootBits + 1, step = 2; length <= longest; length++, step <<= 1)
        {
            for (; counts[length] > 0; counts[length]--)
            {
                if ((key & (rootSize - 1)) != low)
                {
                    low = key & (rootSize - 1);
                    // The second level is as large as the codes that start with these bits need.
                    int tableBits = length - rootBits, room = 1 << tableBits;
                    for (var at = length; at < longest; tableBits++)
                    {
                        room -= counts[at];
                        if (room <= 0) break;
                        at++;
                        room <<= 1;
                    }
                    tableSize = 1 << tableBits;
                    table = _tablesUsed;
                    Reserve(tableSize);
                    _tables[start + low] = ((table - start) << 8) | (tableBits + rootBits);
                }
                Replicate(table + (key >> rootBits), step, tableSize, (_sorted[index++] << 8) | (length - rootBits));
                key = NextKey(key, length);
            }
        }
        return new Code { Start = start, Mask = (uint)rootSize - 1 };
    }

    private void Reserve(int size)
    {
        if (_tablesUsed + size > _tables.Length) Array.Resize(ref _tables, Math.Max(_tablesUsed + size, Math.Max(4096, _tables.Length * 2)));
        _tablesUsed += size;
    }

    private void Replicate(int at, int step, int size, int entry)
    {
        for (var i = size - step; i >= 0; i -= step) _tables[at + i] = entry;
    }

    /// <summary>The next code of a length, its bits in reverse, as the data has them.</summary>
    private static int NextKey(int key, int length)
    {
        var step = 1 << (length - 1);
        while ((key & step) != 0) step >>= 1;
        return step == 0 ? key : (key & (step - 1)) + step;
    }

    private void DecodePixels(Span<uint> pixels, int width, int cacheBits, int groupBits)
    {
        int at = 0, cached = 0, x = 0, y = 0;
        var groupsAcross = SubSample(width, groupBits);
        var groupMask = groupBits == 0 ? -1 : (1 << groupBits) - 1;
        var cacheShift = 32 - cacheBits;
        var cacheLimit = LiteralCodes + LengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0);
        ReadOnlySpan<Code> group = _codes.AsSpan(0, CodesPerGroup);
        if (groupBits > 0) group = _codes.AsSpan((int)_groupImage[0] * CodesPerGroup, CodesPerGroup);
        while (at < pixels.Length)
        {
            if ((x & groupMask) == 0 && groupBits > 0)
            {
                group = _codes.AsSpan((int)_groupImage[((y >> groupBits) * groupsAcross) + (x >> groupBits)] * CodesPerGroup, CodesPerGroup);
            }
            Refill();
            var green = ReadSymbol(group[Green]);
            if (green < LiteralCodes)
            {
                var red = ReadSymbol(group[Red]);
                Refill();
                var blue = ReadSymbol(group[Blue]);
                var alpha = ReadSymbol(group[Alpha]);
                if (_bitCount < 0) FailEnd();
                pixels[at++] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)green << 8) | (uint)blue;
                if (++x == width) (x, y) = (0, y + 1);
                continue;
            }
            if (green < LiteralCodes + LengthCodes)
            {
                var length = ReadExtended(green - LiteralCodes);
                Refill();
                var distance = ReadExtended(ReadSymbol(group[Distance]));
                if (_bitCount < 0) FailEnd();
                if (distance > NearDistances.Length)
                {
                    distance -= NearDistances.Length;
                }
                else
                {
                    var near = NearDistances[distance - 1];
                    distance = Math.Max(1, ((near >> 4) * width) + 8 - (near & 15));
                }
                if (distance > at || length > pixels.Length - at) Fail("The WebP copies pixels from outside the picture.");
                if (distance >= length)
                {
                    pixels.Slice(at - distance, length).CopyTo(pixels[at..]);
                    at += length;
                }
                else
                {
                    for (var end = at + length; at < end; at++) pixels[at] = pixels[at - distance];
                }
                x += length;
                if (x >= width)
                {
                    y += x / width;
                    x %= width;
                }
                // Copies end anywhere in a block, and the block's group is only looked up where one starts.
                if (groupBits > 0 && at < pixels.Length)
                {
                    group = _codes.AsSpan((int)_groupImage[((y >> groupBits) * groupsAcross) + (x >> groupBits)] * CodesPerGroup, CodesPerGroup);
                }
                continue;
            }
            if (green >= cacheLimit) Fail("The WebP names a color its cache has no place for.");
            // The cache holds every pixel so far; it is only brought up to date when it is used.
            for (; cached < at; cached++) _cache[Hash(pixels[cached], cacheShift)] = pixels[cached];
            if (_bitCount < 0) FailEnd();
            pixels[at++] = _cache[green - LiteralCodes - LengthCodes];
            if (++x == width) (x, y) = (0, y + 1);
        }
        if (_bitCount < 0) FailEnd();
    }

    private static uint Hash(uint pixel, int shift) => (pixel * 0x1E35A7BD) >> shift;

    /// <summary>A length or distance from its prefix symbol: the first four are themselves, the rest have extra bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReadExtended(int symbol)
    {
        if (symbol < 4) return symbol + 1;
        var extra = (symbol - 2) >> 1;
        return ((2 + (symbol & 1)) << extra) + Read(extra) + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReadSymbol(in Code code)
    {
        var entry = _tables[code.Start + (int)((uint)_bits & code.Mask)];
        var length = entry & 0xFF;
        if (length > RootBits)
        {
            entry = _tables[code.Start + (entry >> 8) + (int)((uint)(_bits >> RootBits) & ((1u << (length - RootBits)) - 1))];
            length = RootBits + (entry & 0xFF);
        }
        _bits >>= length;
        _bitCount -= length;
        return entry >> 8;
    }

    /// <summary>Makes at least 57 bits available, zeros past the data's end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Refill()
    {
        if (_end - _position >= 8)
        {
            _bits |= BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_position)) << _bitCount;
            _position += (63 - _bitCount) >> 3;
            _bitCount |= 56;
            return;
        }
        while (_bitCount is >= 0 and <= 56 && _position < _end)
        {
            _bits |= (ulong)_data[_position++] << _bitCount;
            _bitCount += 8;
        }
    }

    /// <summary>The next <paramref name="count"/> bits, 24 at most; zeros past the data's end, which <see cref="_bitCount"/> then tells.</summary>
    private int Read(int count)
    {
        if (_bitCount < count) Refill();
        var value = (int)(_bits & ((1ul << count) - 1));
        _bits >>= count;
        _bitCount -= count;
        return value;
    }

    /// <summary>
    /// Turns the palette, whose colors are each stored as the difference to the one before, into colors, as many as the
    /// packed pixels can name: those past the palette are transparent black.
    /// </summary>
    private void ExpandPalette(int colors, int bits)
    {
        ref var palette = ref _transformData[ColorIndexing];
        var size = bits == 0 ? 256 : 1 << (8 >> bits);
        if (palette.Length < size) Array.Resize(ref palette, 256);
        for (var i = 1; i < colors; i++) palette[i] = Add(palette[i], palette[i - 1]);
        if (colors < size) palette.AsSpan(colors, size - colors).Clear();
    }

    /// <summary>The sum of two pixels, each channel on its own.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Add(uint a, uint b) =>
        (((a & 0xFF00FF00) + (b & 0xFF00FF00)) & 0xFF00FF00) | (((a & 0x00FF00FF) + (b & 0x00FF00FF)) & 0x00FF00FF);

    private void Undo(in Transform transform)
    {
        var width = transform.Width;
        var pixels = _pixels.AsSpan(0, width * transform.Height);
        var data = _transformData[transform.Type];
        switch (transform.Type)
        {
            case Predictor:
                UndoPrediction(pixels, width, transform.Bits, data);
                break;
            case CrossColor:
                UndoCrossColor(pixels, width, transform.Bits, data);
                break;
            case SubtractGreen:
                foreach (ref var pixel in pixels)
                {
                    var green = (pixel >> 8) & 0xFF;
                    pixel = (pixel & 0xFF00FF00) | (((pixel & 0x00FF00FF) + (green << 16) + green) & 0x00FF00FF);
                }
                break;
            default:
                var bits = transform.Bits;
                if (bits == 0)
                {
                    foreach (ref var pixel in pixels) pixel = data[(int)(pixel >> 8) & 0xFF];
                    break;
                }
                // Several indices share a packed pixel, so the picture grows in place: from its end, where what is
                // written is never yet to be read.
                int packedWidth = SubSample(width, bits), indexBits = 8 >> bits, last = (1 << bits) - 1, mask = (1 << indexBits) - 1;
                for (var y = transform.Height - 1; y >= 0; y--)
                {
                    int source = y * packedWidth, target = y * width;
                    for (var x = width - 1; x >= 0;)
                    {
                        var packed = (int)(pixels[source + (x >> bits)] >> 8) & 0xFF;
                        for (var i = x & last; i >= 0; i--, x--) pixels[target + x] = data[(packed >> (i * indexBits)) & mask];
                    }
                }
                break;
        }
    }

    private static void UndoCrossColor(Span<uint> pixels, int width, int bits, uint[] multipliers)
    {
        var across = SubSample(width, bits);
        for (int y = 0, start = 0; start < pixels.Length; y++, start += width)
        {
            var row = pixels.Slice(start, width);
            var blocks = multipliers.AsSpan((y >> bits) * across, across);
            for (var x = 0; x < width; x++)
            {
                var code = blocks[x >> bits];
                var pixel = row[x];
                int green = (sbyte)(pixel >> 8);
                var red = (int)(pixel >> 16) + (((sbyte)code * green) >> 5);
                var blue = (int)pixel + (((sbyte)(code >> 8) * green) >> 5);
                blue += ((sbyte)(code >> 16) * (sbyte)red) >> 5;
                row[x] = (pixel & 0xFF00FF00) | ((uint)(red & 0xFF) << 16) | (uint)(blue & 0xFF);
            }
        }
    }

    private static void UndoPrediction(Span<uint> pixels, int width, int bits, uint[] modes)
    {
        var across = SubSample(width, bits);
        // The first pixel is predicted opaque black, the rest of its row from the left, each other row's first from above.
        pixels[0] = Add(pixels[0], 0xFF000000);
        for (var x = 1; x < width; x++) pixels[x] = Add(pixels[x], pixels[x - 1]);
        for (int y = 1, start = width; start < pixels.Length; y++, start += width)
        {
            pixels[start] = Add(pixels[start], pixels[start - width]);
            var blocks = modes.AsSpan((y >> bits) * across, across);
            for (var x = 1; x < width;)
            {
                var mode = (blocks[x >> bits] >> 8) & 15;
                var end = Math.Min(((x >> bits) + 1) << bits, width);
                // Row by row with what is above and to the left: the pixel above right of a row's last is the row's own first.
                Predict(pixels, start + x, start + end, width, mode);
                x = end;
            }
        }
    }

    private static void Predict(Span<uint> pixels, int from, int to, int width, uint mode)
    {
        var left = pixels[from - 1];
        var upLeft = pixels[from - width - 1];
        switch (mode)
        {
            case 1:
                for (var i = from; i < to; i++) pixels[i] = left = Add(pixels[i], left);
                break;
            case 2:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], pixels[i - width]);
                break;
            case 3:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], pixels[i - width + 1]);
                break;
            case 4:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], pixels[i - width - 1]);
                break;
            case 5:
                for (var i = from; i < to; i++) pixels[i] = left = Add(pixels[i], Average(Average(left, pixels[i - width + 1]), pixels[i - width]));
                break;
            case 6:
                for (var i = from; i < to; i++) pixels[i] = left = Add(pixels[i], Average(left, pixels[i - width - 1]));
                break;
            case 7:
                for (var i = from; i < to; i++) pixels[i] = left = Add(pixels[i], Average(left, pixels[i - width]));
                break;
            case 8:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], Average(pixels[i - width - 1], pixels[i - width]));
                break;
            case 9:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], Average(pixels[i - width], pixels[i - width + 1]));
                break;
            case 10:
                for (var i = from; i < to; i++)
                {
                    pixels[i] = left = Add(pixels[i], Average(Average(left, pixels[i - width - 1]), Average(pixels[i - width], pixels[i - width + 1])));
                }
                break;
            case 11:
                for (var i = from; i < to; i++)
                {
                    var up = pixels[i - width];
                    pixels[i] = left = Add(pixels[i], Select(up, left, upLeft));
                    upLeft = up;
                }
                break;
            case 12:
                for (var i = from; i < to; i++)
                {
                    var up = pixels[i - width];
                    pixels[i] = left = Add(pixels[i], AddSubtract(left, up, upLeft));
                    upLeft = up;
                }
                break;
            case 13:
                for (var i = from; i < to; i++)
                {
                    var up = pixels[i - width];
                    pixels[i] = left = Add(pixels[i], AddHalfDifference(Average(left, up), upLeft));
                    upLeft = up;
                }
                break;
            default:
                for (var i = from; i < to; i++) pixels[i] = Add(pixels[i], 0xFF000000);
                break;
        }
    }

    /// <summary>The mean of each channel, rounded down.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Average(uint a, uint b) => (((a ^ b) & 0xFEFEFEFE) >> 1) + (a & b);

    /// <summary>Whichever of <paramref name="up"/> and <paramref name="left"/> is nearer to their sum less <paramref name="upLeft"/>.</summary>
    private static uint Select(uint up, uint left, uint upLeft)
    {
        var difference = 0;
        for (var shift = 0; shift < 32; shift += 8)
        {
            int u = (byte)(up >> shift), l = (byte)(left >> shift), c = (byte)(upLeft >> shift);
            difference += Math.Abs(l - c) - Math.Abs(u - c);
        }
        return difference <= 0 ? up : left;
    }

    private static uint AddSubtract(uint left, uint up, uint upLeft)
    {
        var result = 0u;
        for (var shift = 0; shift < 32; shift += 8)
        {
            result |= (uint)Math.Clamp((byte)(left >> shift) + (byte)(up >> shift) - (byte)(upLeft >> shift), 0, 255) << shift;
        }
        return result;
    }

    private static uint AddHalfDifference(uint average, uint upLeft)
    {
        var result = 0u;
        for (var shift = 0; shift < 32; shift += 8)
        {
            int a = (byte)(average >> shift), c = (byte)(upLeft >> shift);
            result |= (uint)Math.Clamp(a + ((a - c) / 2), 0, 255) << shift;
        }
        return result;
    }

    [DoesNotReturn]
    private static void FailEnd() => Fail("The WebP's pixels end early.");

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}
