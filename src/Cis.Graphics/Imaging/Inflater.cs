using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Cis.Graphics;

/// <summary>Data inflated as it is asked for.</summary>
internal interface IInflatedData
{
    /// <summary>Fills <paramref name="buffer"/> with what comes next; false if the data ends before it is full.</summary>
    /// <exception cref="InvalidDataException">The compressed data is damaged.</exception>
    bool TryFill(Span<byte> buffer);
}

/// <summary>
/// Reads zlib data (RFC 1950 and 1951) from memory, again and again without allocating: <see cref="Start"/> points it at
/// other data.
/// </summary>
/// <remarks>
/// For an animated PNG, whose every frame is a zlib stream of its own: the runtime's <c>ZLibStream</c> can't be pointed
/// at another, and making one a frame allocates. A still image, and everything else, uses the runtime's, which is
/// faster. Damaged data throws <see cref="InvalidDataException"/>; data that just ends reads as ended, for the caller
/// to compare with what it wanted. The checksum at the end isn't read, as a picture needn't read that far.
/// </remarks>
internal sealed class Inflater : IInflatedData
{
    private const int WindowSize = 1 << 15, BufferSize = WindowSize * 2, MaxBits = 15;

    private static ReadOnlySpan<ushort> LengthBases => [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    private static ReadOnlySpan<byte> LengthExtraBits => [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    private static ReadOnlySpan<ushort> DistanceBases =>
        [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];

    private static ReadOnlySpan<byte> DistanceExtraBits => [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    private static ReadOnlySpan<byte> LengthOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private readonly byte[] _window = new byte[BufferSize];
    private readonly Huffman _literals = new(288);
    private readonly Huffman _distances = new(32);
    private readonly Huffman _lengths = new(19);
    private readonly byte[] _codeLengths = new byte[288 + 32];

    private byte[] _data = [];
    private int _position;
    private int _end;
    private ulong _bits;
    private int _bitCount;

    /// <summary>How much has been written into the window and how much of that has been read; both wrap only as they are used to index it.</summary>
    private long _written;
    private long _read;

    private Block _block;
    private bool _lastBlock;
    private int _storedLeft;
    private int _copyLength;
    private int _copyDistance;

    private enum Block : byte
    {
        None,
        Stored,
        Compressed,
        End,
    }

    /// <summary>Starts reading the zlib stream that is <paramref name="data"/>'s first <paramref name="length"/> bytes, which stay unchanged while it is read.</summary>
    public void Start(byte[] data, int length)
    {
        (_data, _position, _end) = (data, 0, length);
        (_bits, _bitCount, _written, _read) = (0, 0, 0, 0);
        (_block, _lastBlock, _storedLeft, _copyLength) = (Block.None, false, 0, 0);
        if (length < 2 || (data[0] & 0x0F) != 8 || data[0] >> 4 > 7 || ((data[0] << 8) | data[1]) % 31 != 0 || (data[1] & 0x20) != 0)
        {
            Fail("The data does not start with a zlib header.");
        }
        _position = 2;
    }

    public bool TryFill(Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            if (_written == _read)
            {
                Fill();
                if (_written == _read) return false;
            }
            var from = (int)(_read & (BufferSize - 1));
            var count = Math.Min((int)Math.Min(_written - _read, buffer.Length), BufferSize - from);
            _window.AsSpan(from, count).CopyTo(buffer);
            buffer = buffer[count..];
            _read += count;
        }
        return true;
    }

    /// <summary>Writes into the window until half of it is new or the data ends.</summary>
    private void Fill()
    {
        var limit = _read + WindowSize;
        while (_written < limit)
        {
            if (_copyLength > 0)
            {
                Copy(limit);
                continue;
            }
            switch (_block)
            {
                case Block.None:
                    if (_lastBlock || !StartBlock()) _block = Block.End;
                    break;
                case Block.Stored:
                    if (!CopyStored(limit)) _block = Block.End;
                    break;
                case Block.Compressed:
                    if (!ReadSymbols(limit)) _block = Block.End;
                    break;
                default:
                    return;
            }
        }
    }

    /// <summary>Reads a block's header; false if the data ends in it.</summary>
    private bool StartBlock()
    {
        if (!TryRead(3, out var header)) return false;
        _lastBlock = (header & 1) != 0;
        switch (header >> 1)
        {
            case 0:
                // The rest of the byte is padding; the lengths follow in whole bytes.
                TryRead(_bitCount & 7, out _);
                if (!TryRead(16, out var length) || !TryRead(16, out var complement)) return false;
                if (length != (~complement & 0xFFFF)) Fail("A stored block's length is damaged.");
                _storedLeft = length;
                _block = Block.Stored;
                return true;
            case 1:
                var fixedLengths = _codeLengths.AsSpan(0, 288);
                fixedLengths[..144].Fill(8);
                fixedLengths[144..256].Fill(9);
                fixedLengths[256..280].Fill(7);
                fixedLengths[280..].Fill(8);
                _literals.Build(fixedLengths, allowIncomplete: false);
                fixedLengths[..30].Fill(5);
                _distances.Build(fixedLengths[..30], allowIncomplete: true);
                _block = Block.Compressed;
                return true;
            case 2:
                if (!ReadCodes()) return false;
                _block = Block.Compressed;
                return true;
            default:
                Fail("The data has a block of a kind there is none of.");
                return false;
        }
    }

    private bool ReadCodes()
    {
        if (!TryRead(14, out var counts)) return false;
        int literals = (counts & 31) + 257, distances = ((counts >> 5) & 31) + 1, lengths = (counts >> 10) + 4;
        if (literals > 286 || distances > 30) Fail("A block has more codes than there are.");
        Span<byte> codeLengthLengths = stackalloc byte[19];
        codeLengthLengths.Clear();
        for (var i = 0; i < lengths; i++)
        {
            if (!TryRead(3, out var length)) return false;
            codeLengthLengths[LengthOrder[i]] = (byte)length;
        }
        _lengths.Build(codeLengthLengths, allowIncomplete: false);
        var total = literals + distances;
        for (var i = 0; i < total;)
        {
            var symbol = Decode(_lengths);
            if (symbol < 0) return false;
            if (symbol < 16)
            {
                _codeLengths[i++] = (byte)symbol;
                continue;
            }
            byte repeated = 0;
            int repeat;
            if (symbol == 16)
            {
                if (i == 0) Fail("A block repeats a code length before the first.");
                repeated = _codeLengths[i - 1];
                if (!TryRead(2, out repeat)) return false;
                repeat += 3;
            }
            else if (symbol == 17)
            {
                if (!TryRead(3, out repeat)) return false;
                repeat += 3;
            }
            else
            {
                if (!TryRead(7, out repeat)) return false;
                repeat += 11;
            }
            if (i + repeat > total) Fail("A block has more code lengths than codes.");
            _codeLengths.AsSpan(i, repeat).Fill(repeated);
            i += repeat;
        }
        if (_codeLengths[256] == 0) Fail("A block has no code for its end.");
        _literals.Build(_codeLengths.AsSpan(0, literals), allowIncomplete: false);
        _distances.Build(_codeLengths.AsSpan(literals, distances), allowIncomplete: true);
        return true;
    }

    /// <summary>Reads literals and matches up to <paramref name="limit"/>; false if the data ends.</summary>
    private bool ReadSymbols(long limit)
    {
        while (_written < limit)
        {
            var symbol = Decode(_literals);
            if (symbol < 0) return false;
            if (symbol < 256)
            {
                _window[(int)(_written++ & (BufferSize - 1))] = (byte)symbol;
                continue;
            }
            if (symbol == 256)
            {
                _block = Block.None;
                return true;
            }
            symbol -= 257;
            if (symbol >= LengthBases.Length) Fail("A match has a length there is none of.");
            if (!TryRead(LengthExtraBits[symbol], out var extra)) return false;
            var length = LengthBases[symbol] + extra;
            var distance = Decode(_distances);
            if (distance < 0) return false;
            if (distance >= DistanceBases.Length) Fail("A match has a distance there is none of.");
            if (!TryRead(DistanceExtraBits[distance], out extra)) return false;
            _copyDistance = DistanceBases[distance] + extra;
            if (_copyDistance > _written) Fail("A match starts before the data.");
            _copyLength = length;
            Copy(limit);
        }
        return true;
    }

    private void Copy(long limit)
    {
        var count = (int)Math.Min(_copyLength, limit - _written);
        _copyLength -= count;
        for (; count > 0; count--, _written++) _window[(int)(_written & (BufferSize - 1))] = _window[(int)((_written - _copyDistance) & (BufferSize - 1))];
    }

    private bool CopyStored(long limit)
    {
        while (_storedLeft > 0 && _written < limit)
        {
            if (!TryRead(8, out var value)) return false;
            _window[(int)(_written++ & (BufferSize - 1))] = (byte)value;
            _storedLeft--;
        }
        if (_storedLeft == 0) _block = Block.None;
        return true;
    }

    private void Refill()
    {
        while (_bitCount <= 56 && _position < _end)
        {
            _bits |= (ulong)_data[_position++] << _bitCount;
            _bitCount += 8;
        }
    }

    private bool TryRead(int count, out int value)
    {
        if (_bitCount < count) Refill();
        value = (int)(_bits & ((1u << count) - 1));
        if (_bitCount < count) return false;
        _bits >>= count;
        _bitCount -= count;
        return true;
    }

    /// <summary>The next symbol of <paramref name="code"/>; -1 if the data ends.</summary>
    private int Decode(Huffman code)
    {
        if (_bitCount < MaxBits) Refill();
        var entry = code.Find((uint)_bits);
        if (entry < 0)
        {
            if (_bitCount < MaxBits) return -1;
            Fail("The data has bits that are no code.");
        }
        var length = entry & 15;
        if (length > _bitCount) return -1;
        _bits >>= length;
        _bitCount -= length;
        return entry >> 4;
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);

    /// <summary>
    /// A canonical Huffman code read least significant bit first: codes up to nine bits from a table, longer ones by
    /// counting through the lengths.
    /// </summary>
    private sealed class Huffman(int maxSymbols)
    {
        private const int TableBits = 9;

        /// <summary>For each nine bits, the symbol whose code they start with (times 16) and its length; -1 for none so short.</summary>
        private readonly short[] _table = new short[1 << TableBits];
        private readonly int[] _counts = new int[MaxBits + 1];
        private readonly ushort[] _symbols = new ushort[maxSymbols];

        public void Build(ReadOnlySpan<byte> lengths, bool allowIncomplete)
        {
            Array.Clear(_counts);
            foreach (var length in lengths) _counts[length]++;
            var used = lengths.Length - _counts[0];
            _counts[0] = 0;
            var left = 1;
            Span<int> offsets = stackalloc int[MaxBits + 2];
            offsets[1] = 0;
            for (var length = 1; length <= MaxBits; length++)
            {
                left = (left << 1) - _counts[length];
                if (left < 0) Fail("A block has more codes than their lengths have room for.");
                offsets[length + 1] = offsets[length] + _counts[length];
            }
            // Codes that leave some bits meaning nothing: allowed for distances, where a block may use one or none.
            if (left > 0 && !(allowIncomplete || used == 1)) Fail("A block's codes are incomplete.");
            for (var symbol = 0; symbol < lengths.Length; symbol++)
            {
                if (lengths[symbol] != 0) _symbols[offsets[lengths[symbol]]++] = (ushort)symbol;
            }

            Array.Fill(_table, (short)-1);
            int code = 0, index = 0;
            for (var length = 1; length <= TableBits; length++)
            {
                for (var i = 0; i < _counts[length]; i++, code++)
                {
                    var reversed = (int)(Reverse((uint)code) >> (32 - length));
                    var entry = (short)((_symbols[index++] << 4) | length);
                    for (var at = reversed; at < _table.Length; at += 1 << length) _table[at] = entry;
                }
                code <<= 1;
            }
        }

        /// <summary>The symbol <paramref name="bits"/> start with times 16, plus its code's length; -1 if they start with none.</summary>
        public int Find(uint bits)
        {
            int entry = _table[bits & ((1 << TableBits) - 1)];
            if (entry >= 0) return entry;
            int code = 0, first = 0, index = 0;
            for (var length = 1; length <= MaxBits; length++)
            {
                code |= (int)(bits & 1);
                bits >>= 1;
                var count = _counts[length];
                if (code - count < first) return (_symbols[index + (code - first)] << 4) | length;
                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }
            return -1;
        }

        private static uint Reverse(uint value)
        {
            value = ((value >> 1) & 0x55555555) | ((value & 0x55555555) << 1);
            value = ((value >> 2) & 0x33333333) | ((value & 0x33333333) << 2);
            value = ((value >> 4) & 0x0F0F0F0F) | ((value & 0x0F0F0F0F) << 4);
            return BitOperations.RotateRight(value & 0x00FF00FF, 8) | BitOperations.RotateLeft(value & 0xFF00FF00, 8);
        }
    }
}
