using System.Buffers.Binary;

namespace Cis.Graphics;

public static partial class JpegDecoder
{
    /// <summary>
    /// The position in natural (row-major) order of each coefficient in zigzag order, with 16 more entries all
    /// pointing at the last coefficient: a run in corrupt data can step past the end of a block, and lands there (as in
    /// libjpeg) rather than outside it.
    /// </summary>
    private static ReadOnlySpan<byte> NaturalOrder =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63,
    ];

    /// <summary>The state of one decoding: where it is in the data, the tables so far, the frame, and the bits.</summary>
    private ref struct Decoder
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _maxPixels;
        private readonly int[]?[] _quant = new int[]?[4];
        private readonly HuffmanTable?[] _dcTables = new HuffmanTable?[4];
        private readonly HuffmanTable?[] _acTables = new HuffmanTable?[4];
        private int _position;

        private Component[] _components = [];
        private int _width, _height, _hMax, _vMax, _mcusX, _mcusY;
        private bool _progressive;
        private int _restartInterval;
        private bool _jfif;
        private int _adobeTransform = -1;

        /// <summary>What the first Exif segment says (<see cref="ExifOrientation"/>); 0 while there has been none.</summary>
        private int _orientation;
        private long _visitsLeft;
        private int _scans;

        // The scan being decoded.
        private Component[] _scan = [];
        private int _ss, _se, _ah, _al;
        private int _eobRun;

        // The bits of the scan's entropy-coded data, the last _count of _buffer, of which the last _padding are zeros
        // added past its end (at a marker, or the end of the data): taking those means the data ended early.
        private ulong _buffer;
        private int _count;
        private int _padding;
        private bool _atMarker;

        public Decoder(ReadOnlySpan<byte> data, int maxPixels, bool applyOrientation)
        {
            if (!applyOrientation) _orientation = ExifOrientation.Stored;
            _data = data;
            _maxPixels = maxPixels;
        }

        public Bitmap Run()
        {
            if (_data.Length < 2 || _data[0] != 0xFF || _data[1] != 0xD8) Fail("The data doesn't start with a JPEG start-of-image marker.");
            _position = 2;
            while (true)
            {
                var marker = NextMarker();
                if (marker < 0)
                {
                    // Data that ends after whole scans, without the end-of-image marker, is common and taken as it is.
                    if (_scans > 0) break;
                    Fail("The data ends before the image's data.");
                }
                if (marker == 0xD9) break;
                switch (marker)
                {
                    case 0xD8:
                        Fail("A second start-of-image marker.");
                        break;
                    case >= 0xE0 and <= 0xEF:
                        ReadApplication(marker, Segment());
                        break;
                    case 0xFE:
                        _ = Segment();
                        break;
                    case 0xDB:
                        ReadQuantizationTables(Segment());
                        break;
                    case 0xC4:
                        ReadHuffmanTables(Segment());
                        break;
                    case 0xDD:
                        ReadRestartInterval(Segment());
                        break;
                    case 0xC0 or 0xC1 or 0xC2:
                        ReadFrame(marker, Segment());
                        break;
                    case 0xCC:
                        Fail("The image is arithmetic-coded, which isn't supported.");
                        break;
                    case 0xC3 or (>= 0xC5 and <= 0xCF and not 0xC8):
                        Fail(marker is 0xC3 or 0xC7 or 0xCB or 0xCF ? "The image is lossless, which isn't supported."
                            : marker >= 0xC9 ? "The image is arithmetic-coded, which isn't supported."
                            : "The image is hierarchical, which isn't supported.");
                        break;
                    case 0xDA:
                        if (_components.Length == 0) Fail("A scan before the frame header.");
                        ReadScan(Segment());
                        break;
                    case 0xDC:
                        Fail("The image's height is given after its data (DNL), which isn't supported.");
                        break;
                    case >= 0xD0 and <= 0xD7:
                    case 0x01:
                        // A restart marker between scans, or TEM: nothing to do (libjpeg skips them too).
                        break;
                    default:
                        Fail($"An unknown marker, 0xFF{marker:X2}.");
                        break;
                }
            }
            if (_scans == 0) Fail("The image has no data.");
            return Output();
        }

        // ---- Markers ------------------------------------------------------------------------------------------------

        /// <summary>
        /// The next marker's code, skipping fill bytes and (as libjpeg does) any stray bytes before it; -1 at the end of
        /// the data.
        /// </summary>
        private int NextMarker()
        {
            while (true)
            {
                while (_position < _data.Length && _data[_position] != 0xFF) _position++;
                while (_position < _data.Length && _data[_position] == 0xFF) _position++;
                if (_position >= _data.Length) return -1;
                var code = _data[_position++];
                if (code != 0) return code;
            }
        }

        /// <summary>The marker segment's contents after its length, which it then steps past.</summary>
        private ReadOnlySpan<byte> Segment()
        {
            if (_position + 2 > _data.Length) Fail("A marker segment is cut off.");
            var length = BinaryPrimitives.ReadUInt16BigEndian(_data[_position..]);
            if (length < 2 || _position + length > _data.Length) Fail("A marker segment is cut off.");
            var segment = _data.Slice(_position + 2, length - 2);
            _position += length;
            return segment;
        }

        private void ReadApplication(int marker, ReadOnlySpan<byte> data)
        {
            if (marker == 0xE0 && data.Length >= 14 && data[..5].SequenceEqual("JFIF\0"u8)) _jfif = true;
            if (marker == 0xEE && data.Length >= 12 && data[..5].SequenceEqual("Adobe"u8)) _adobeTransform = data[11];
            if (marker == 0xE1 && _orientation == 0 && _scans == 0 && ExifOrientation.IsExif(data)) _orientation = ExifOrientation.ReadSegment(data);
        }

        private readonly void ReadQuantizationTables(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var precision = data[0] >> 4;
                var index = data[0] & 15;
                if (precision > 1 || index > 3) Fail("A quantization table has a bad precision or number.");
                var size = precision == 0 ? 64 : 128;
                if (data.Length < 1 + size) Fail("A quantization table is cut off.");
                var table = new int[64];
                for (var k = 0; k < 64; k++)
                {
                    table[NaturalOrder[k]] = precision == 0 ? data[1 + k] : BinaryPrimitives.ReadUInt16BigEndian(data[(1 + (2 * k))..]);
                }
                _quant[index] = table;
                data = data[(1 + size)..];
            }
        }

        private readonly void ReadHuffmanTables(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                if (data.Length < 17) Fail("A Huffman table is cut off.");
                var kind = data[0] >> 4;
                var index = data[0] & 15;
                if (kind > 1 || index > 3) Fail("A Huffman table has a bad class or number.");
                var counts = data.Slice(1, 16);
                var total = 0;
                foreach (var count in counts) total += count;
                if (total > 256 || data.Length < 17 + total) Fail("A Huffman table is cut off or too large.");
                var table = HuffmanTable.Build(counts, data.Slice(17, total), isDc: kind == 0);
                (kind == 0 ? _dcTables : _acTables)[index] = table;
                data = data[(17 + total)..];
            }
        }

        private void ReadRestartInterval(ReadOnlySpan<byte> data)
        {
            if (data.Length != 2) Fail("The restart interval segment has the wrong length.");
            _restartInterval = BinaryPrimitives.ReadUInt16BigEndian(data);
        }

        private void ReadFrame(int marker, ReadOnlySpan<byte> data)
        {
            if (_components.Length != 0) Fail("A second frame header.");
            if (data.Length < 6) Fail("The frame header is cut off.");
            if (data[0] != 8) Fail($"The image has {data[0]}-bit samples; only 8-bit ones are supported.");
            _height = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
            _width = BinaryPrimitives.ReadUInt16BigEndian(data[3..]);
            var count = data[5];
            if (_height == 0) Fail("The image's height is given after its data (DNL), which isn't supported.");
            if (_width == 0) Fail("The image has no width.");
            if (count is not (1 or 3 or 4)) Fail($"The image has {count} components; 1, 3 or 4 are supported.");
            if (data.Length != 6 + (3 * count)) Fail("The frame header has the wrong length.");
            if ((long)_width * _height > _maxPixels) Fail($"The image's {_width} x {_height} pixels are more than the {_maxPixels} allowed.");
            _progressive = marker == 0xC2;

            var components = new Component[count];
            for (var i = 0; i < count; i++)
            {
                var entry = data.Slice(6 + (3 * i), 3);
                var h = entry[1] >> 4;
                var v = entry[1] & 15;
                if (h is < 1 or > 4 || v is < 1 or > 4) Fail("A component has a bad sampling factor.");
                if (entry[2] > 3) Fail("A component names a bad quantization table.");
                for (var j = 0; j < i; j++)
                {
                    if (components[j].Id == entry[0]) Fail("Two components have the same id.");
                }
                // A frame of one component is sampled at full resolution whatever its factors say.
                components[i] = new Component { Id = entry[0], H = count == 1 ? 1 : h, V = count == 1 ? 1 : v, QuantIndex = entry[2] };
            }
            _hMax = components.Max(static c => c.H);
            _vMax = components.Max(static c => c.V);
            _mcusX = DivideUp(_width, 8 * _hMax);
            _mcusY = DivideUp(_height, 8 * _vMax);
            long coefficients = 0;
            foreach (var c in components)
            {
                if (_hMax % c.H != 0 || _vMax % c.V != 0) Fail("A component's sampling isn't a whole fraction of the image's.");
                c.SampledWidth = DivideUp(_width * c.H, _hMax);
                c.SampledHeight = DivideUp(_height * c.V, _vMax);
                c.WidthInBlocks = DivideUp(c.SampledWidth, 8);
                c.HeightInBlocks = DivideUp(c.SampledHeight, 8);
                c.BlocksPerLine = _mcusX * c.H;
                c.BlocksPerColumn = _mcusY * c.V;
                coefficients += (long)c.BlocksPerLine * c.BlocksPerColumn * 64;
            }
            foreach (var c in components)
            {
                c.Plane = new byte[c.BlocksPerLine * 8 * c.BlocksPerColumn * 8];
                if (_progressive) c.Coefficients = new short[c.BlocksPerLine * c.BlocksPerColumn * 64];
            }
            _components = components;
            _visitsLeft = MaxPasses * coefficients;
        }

        // ---- Scans --------------------------------------------------------------------------------------------------

        private void ReadScan(ReadOnlySpan<byte> data)
        {
            if (data.Length < 1) Fail("The scan header is cut off.");
            var count = data[0];
            if (count is < 1 or > 4 || data.Length != 4 + (2 * count)) Fail("The scan header has a bad component count or length.");
            var scan = new Component[count];
            for (var i = 0; i < count; i++)
            {
                var id = data[1 + (2 * i)];
                var tables = data[2 + (2 * i)];
                var component = Array.Find(_components, c => c.Id == id);
                if (component is null) Fail("A scan names a component the frame doesn't have.");
                if (Array.IndexOf(scan, component, 0, i) >= 0) Fail("A scan names a component twice.");
                if ((tables >> 4) > 3 || (tables & 15) > 3) Fail("A scan names a bad Huffman table.");
                component.Dc = _dcTables[tables >> 4];
                component.Ac = _acTables[tables & 15];
                scan[i] = component;
            }
            var spectral = data[(1 + (2 * count))..];
            _ss = spectral[0];
            _se = spectral[1];
            _ah = spectral[2] >> 4;
            _al = spectral[2] & 15;
            _scan = scan;

            long blocks;
            if (count == 1)
            {
                blocks = (long)scan[0].WidthInBlocks * scan[0].HeightInBlocks;
            }
            else
            {
                var perMcu = scan.Sum(static c => c.H * c.V);
                if (perMcu > 10) Fail("An interleaved scan has more than ten blocks in each MCU.");
                blocks = (long)_mcusX * _mcusY * perMcu;
            }
            if (_progressive)
            {
                var dc = _ss == 0;
                if (dc ? _se != 0 : _se < _ss || _se > 63 || count != 1) Fail("A progressive scan has a bad band of coefficients.");
                if ((_ah != 0 && _al != _ah - 1) || _al > 13) Fail("A progressive scan has bad successive approximation bits.");
                foreach (var c in scan)
                {
                    if (dc ? _ah == 0 && c.Dc is null : c.Ac is null) Fail("A scan uses a Huffman table that isn't defined.");
                }
                _visitsLeft -= blocks * (_se - _ss + 1);
            }
            else
            {
                // Sequential scans cover every coefficient whatever they say (libjpeg only warns about it).
                foreach (var c in scan)
                {
                    if (c.Dc is null || c.Ac is null) Fail("A scan uses a Huffman table that isn't defined.");
                }
                _visitsLeft -= blocks * 64;
            }
            if (_visitsLeft < 0) Fail($"The image's scans go over its coefficients more than {MaxPasses} times.");
            foreach (var c in scan)
            {
                // The table a component is dequantized with is the one there when its first scan starts.
                if (c.Quant is null)
                {
                    var table = _quant[c.QuantIndex];
                    if (table is null) Fail("A component's quantization table isn't defined.");
                    c.Quant = table;
                }
                c.DcPredictor = 0;
            }
            DecodeScan(count == 1 ? blocks : (long)_mcusX * _mcusY);
            _scans++;
        }

        private void DecodeScan(long mcus)
        {
            ResetBits();
            _eobRun = 0;
            Span<short> block = stackalloc short[64];
            var restart = 0;
            for (long mcu = 0; mcu < mcus; mcu++)
            {
                if (_restartInterval > 0 && mcu > 0 && mcu % _restartInterval == 0)
                {
                    ReadRestart(restart);
                    restart = (restart + 1) & 7;
                }
                if (_scan.Length == 1)
                {
                    var c = _scan[0];
                    var row = (int)(mcu / c.WidthInBlocks);
                    var column = (int)(mcu % c.WidthInBlocks);
                    DecodeBlock(c, column, row, block);
                }
                else
                {
                    var mcuY = (int)(mcu / _mcusX);
                    var mcuX = (int)(mcu % _mcusX);
                    foreach (var c in _scan)
                    {
                        for (var y = 0; y < c.V; y++)
                        {
                            for (var x = 0; x < c.H; x++) DecodeBlock(c, (mcuX * c.H) + x, (mcuY * c.V) + y, block);
                        }
                    }
                }
            }
            EndOfData();
        }

        private void DecodeBlock(Component c, int column, int row, scoped Span<short> block)
        {
            if (!_progressive)
            {
                DecodeSequential(c, block);
                Idct(block, c.Quant!, c.Plane.AsSpan((row * 8 * c.PlaneStride) + (column * 8)), c.PlaneStride);
                return;
            }
            var coefficients = c.Coefficients.AsSpan(((row * c.BlocksPerLine) + column) * 64, 64);
            if (_ss == 0)
            {
                if (_ah == 0) DecodeDcFirst(c, coefficients);
                else if (Bit() != 0) coefficients[0] |= (short)(1 << _al);
            }
            else if (_ah == 0)
            {
                DecodeAcFirst(c, coefficients);
            }
            else
            {
                DecodeAcRefine(c, coefficients);
            }
        }

        /// <summary>A block of a sequential image, all its coefficients at once, in natural order.</summary>
        private void DecodeSequential(Component c, scoped Span<short> block)
        {
            block.Clear();
            var size = Decode(c.Dc!);
            var diff = size == 0 ? 0 : Extend(Bits(size), size);
            c.DcPredictor = unchecked(c.DcPredictor + diff);
            block[0] = unchecked((short)c.DcPredictor);
            var ac = c.Ac!;
            for (var k = 1; k < 64; k++)
            {
                var symbol = Decode(ac);
                var run = symbol >> 4;
                size = symbol & 15;
                if (size != 0)
                {
                    k += run;
                    block[NaturalOrder[k]] = unchecked((short)Extend(Bits(size), size));
                }
                else
                {
                    if (run != 15) break;
                    k += 15;
                }
            }
        }

        private void DecodeDcFirst(Component c, Span<short> coefficients)
        {
            var size = Decode(c.Dc!);
            var diff = size == 0 ? 0 : Extend(Bits(size), size);
            c.DcPredictor = unchecked(c.DcPredictor + diff);
            coefficients[0] = unchecked((short)(c.DcPredictor << _al));
        }

        private void DecodeAcFirst(Component c, Span<short> coefficients)
        {
            if (_eobRun > 0)
            {
                _eobRun--;
                return;
            }
            var ac = c.Ac!;
            for (var k = _ss; k <= _se; k++)
            {
                var symbol = Decode(ac);
                var run = symbol >> 4;
                var size = symbol & 15;
                if (size != 0)
                {
                    k += run;
                    coefficients[Math.Min(k, 63)] = unchecked((short)(Extend(Bits(size), size) << _al));
                }
                else if (run == 15)
                {
                    k += 15;
                }
                else
                {
                    _eobRun = (1 << run) - 1;
                    if (run != 0) _eobRun += Bits(run);
                    break;
                }
            }
        }

        /// <summary>A refinement of AC coefficients: as libjpeg's <c>decode_mcu_AC_refine</c>.</summary>
        private void DecodeAcRefine(Component c, Span<short> coefficients)
        {
            var plus = 1 << _al;
            var minus = -1 << _al;
            var k = _ss;
            if (_eobRun == 0)
            {
                var ac = c.Ac!;
                for (; k <= _se; k++)
                {
                    var symbol = Decode(ac);
                    var run = symbol >> 4;
                    var size = symbol & 15;
                    var value = 0;
                    if (size != 0)
                    {
                        // Newly nonzero coefficients are one bit in size (libjpeg only warns when they aren't).
                        value = Bit() != 0 ? plus : minus;
                    }
                    else if (run != 15)
                    {
                        _eobRun = 1 << run;
                        if (run != 0) _eobRun += Bits(run);
                        break;
                    }
                    // Past the coefficients already nonzero (refining each) and run zero ones, to the one to set.
                    do
                    {
                        var current = coefficients[k];
                        if (current != 0)
                        {
                            Refine(ref coefficients[k], plus, minus);
                        }
                        else if (--run < 0)
                        {
                            break;
                        }
                        k++;
                    }
                    while (k <= _se);
                    if (value != 0) coefficients[Math.Min(k, 63)] = (short)value;
                }
            }
            if (_eobRun > 0)
            {
                // The rest of the band is in an end-of-band run: only the coefficients already nonzero get a bit.
                for (; k <= _se; k++)
                {
                    if (coefficients[k] != 0) Refine(ref coefficients[k], plus, minus);
                }
                _eobRun--;
            }
        }

        private void Refine(ref short coefficient, int plus, int minus)
        {
            if (Bit() != 0 && (coefficient & plus) == 0)
            {
                coefficient = unchecked((short)(coefficient + (coefficient >= 0 ? plus : minus)));
            }
        }

        private void ReadRestart(int expected)
        {
            EndOfData();
            if (_position + 1 >= _data.Length || _data[_position] != 0xFF || _data[_position + 1] != 0xD0 + expected)
            {
                Fail("A restart marker is missing.");
            }
            _position += 2;
            ResetBits();
            _eobRun = 0;
            foreach (var c in _scan) c.DcPredictor = 0;
        }

        /// <summary>
        /// Ends the entropy-coded data of a scan or restart interval: it mustn't have run out before the decoding did;
        /// what is left of its last byte is padding. Leaves the position at the marker that follows.
        /// </summary>
        private void EndOfData()
        {
            if (_count < _padding) Fail("The image's data ends early.");
            ResetBits();
            // Bytes the decoding didn't need before the marker are skipped, as libjpeg does.
            while (_position + 1 < _data.Length && !(_data[_position] == 0xFF && _data[_position + 1] is not (0x00 or 0xFF)))
            {
                _position++;
            }
            if (_position + 1 >= _data.Length) _position = _data.Length;
        }

        // ---- Bits ---------------------------------------------------------------------------------------------------

        private void ResetBits()
        {
            _buffer = 0;
            _count = 0;
            _padding = 0;
            _atMarker = false;
        }

        /// <summary>
        /// Tops the buffer up past 56 bits from the data, unstuffing <c>FF 00</c>; at a marker or the end of the data,
        /// with zeros (counted as padding).
        /// </summary>
        private void Fill()
        {
            while (_count <= 56)
            {
                var value = 0;
                if (!_atMarker && _position < _data.Length)
                {
                    value = _data[_position];
                    if (value != 0xFF)
                    {
                        _position++;
                    }
                    else
                    {
                        var next = _position + 1;
                        while (next < _data.Length && _data[next] == 0xFF) next++;
                        if (next < _data.Length && _data[next] == 0x00)
                        {
                            _position = next + 1;
                        }
                        else
                        {
                            _atMarker = true;
                            value = 0;
                        }
                    }
                }
                else
                {
                    _atMarker = true;
                }
                if (_atMarker) _padding += 8;
                _buffer = (_buffer << 8) | (uint)value;
                _count += 8;
            }
        }

        private int Bits(int count)
        {
            if (count == 0) return 0;
            if (_count < count) Fill();
            _count -= count;
            return (int)(_buffer >> _count) & ((1 << count) - 1);
        }

        private int Bit()
        {
            if (_count < 1) Fill();
            _count--;
            return (int)(_buffer >> _count) & 1;
        }

        private int Decode(HuffmanTable table)
        {
            if (_count < 16) Fill();
            var entry = table.Lookup[(int)(_buffer >> (_count - HuffmanTable.LookupBits)) & ((1 << HuffmanTable.LookupBits) - 1)];
            if (entry != 0)
            {
                _count -= entry >> 8;
                return entry & 0xFF;
            }
            for (var length = HuffmanTable.LookupBits + 1; length <= 16; length++)
            {
                var code = (int)(_buffer >> (_count - length)) & ((1 << length) - 1);
                if (code <= table.MaxCode[length])
                {
                    _count -= length;
                    return table.Values[code + table.ValueOffset[length]];
                }
            }
            Fail("The image's data has a bad Huffman code.");
            return 0;
        }

        /// <summary>The signed value of <paramref name="size"/> bits as JPEG codes them (ones' complement for negatives).</summary>
        private static int Extend(int bits, int size) => bits < (1 << (size - 1)) ? bits - (1 << size) + 1 : bits;

        // ---- Output -------------------------------------------------------------------------------------------------

        private readonly Bitmap Output()
        {
            if (_progressive)
            {
                Span<short> block = stackalloc short[64];
                foreach (var c in _components)
                {
                    if (c.Quant is null) continue;
                    for (var row = 0; row < c.BlocksPerColumn; row++)
                    {
                        for (var column = 0; column < c.BlocksPerLine; column++)
                        {
                            var coefficients = c.Coefficients.AsSpan(((row * c.BlocksPerLine) + column) * 64, 64);
                            for (var k = 0; k < 64; k++) block[NaturalOrder[k]] = coefficients[k];
                            Idct(block, c.Quant, c.Plane.AsSpan((row * 8 * c.PlaneStride) + (column * 8)), c.PlaneStride);
                        }
                    }
                    c.Coefficients = null;
                }
            }
            foreach (var c in _components)
            {
                // A component no scan had: its coefficients are all zero, which is mid-gray (as in libjpeg).
                if (c.Quant is null) c.Plane.AsSpan().Fill(128);
            }
            var pixels = Convert(_components, Transform(), _width, _height, _hMax, _vMax, _adobeTransform >= 0);
            return ExifOrientation.Turn(pixels, _width, _height, Math.Max(_orientation, ExifOrientation.Stored));
        }

        /// <summary>How the components make color, as libjpeg decides it.</summary>
        private readonly ColorTransform Transform()
        {
            switch (_components.Length)
            {
                case 1:
                    return ColorTransform.Gray;
                case 3:
                    if (_jfif) return ColorTransform.YCbCr;
                    if (_adobeTransform >= 0) return _adobeTransform == 0 ? ColorTransform.Rgb : ColorTransform.YCbCr;
                    return _components[0].Id == 'R' && _components[1].Id == 'G' && _components[2].Id == 'B' ? ColorTransform.Rgb : ColorTransform.YCbCr;
                default:
                    if (_adobeTransform > 0) Fail("The image is YCCK, which isn't supported.");
                    return ColorTransform.Cmyk;
            }
        }

        private static int DivideUp(int value, int divisor) => (value + divisor - 1) / divisor;
    }

    /// <summary>A Huffman table, as libjpeg derives one: a lookup of the codes up to nine bits long, then by length.</summary>
    private sealed class HuffmanTable
    {
        public const int LookupBits = 9;

        /// <summary>For each <see cref="LookupBits"/>-bit prefix: the code's length in the high byte and its symbol, or 0 for a longer code.</summary>
        public readonly ushort[] Lookup = new ushort[1 << LookupBits];

        /// <summary>The largest code of each length, or -1 if there is none.</summary>
        public readonly int[] MaxCode = new int[17];

        /// <summary>For each length, what to add to a code to find its symbol in <see cref="Values"/>.</summary>
        public readonly int[] ValueOffset = new int[17];

        public readonly byte[] Values = new byte[256];

        public static HuffmanTable Build(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values, bool isDc)
        {
            var table = new HuffmanTable();
            values.CopyTo(table.Values);
            if (isDc)
            {
                // A DC difference is at most 15 bits long (libjpeg rejects longer ones).
                foreach (var value in values)
                {
                    if (value > 15) Fail("A DC Huffman table has a symbol past 15.");
                }
            }
            var code = 0;
            var index = 0;
            for (var length = 1; length <= 16; length++)
            {
                var count = counts[length - 1];
                table.ValueOffset[length] = index - code;
                for (var i = 0; i < count; i++)
                {
                    // Codes of a length must fit in it, and none may be all ones (libjpeg rejects such tables).
                    if (code >= (1 << length) - 1) Fail("A Huffman table has more codes than fit.");
                    if (length <= LookupBits)
                    {
                        var shift = LookupBits - length;
                        var entry = (ushort)((length << 8) | table.Values[index]);
                        table.Lookup.AsSpan(code << shift, 1 << shift).Fill(entry);
                    }
                    code++;
                    index++;
                }
                table.MaxCode[length] = count == 0 ? -1 : code - 1;
                code <<= 1;
            }
            return table;
        }
    }
}
