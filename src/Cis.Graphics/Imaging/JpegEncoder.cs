using System.Buffers.Binary;
using System.Numerics;

namespace Cis.Graphics;

/// <summary>How much of a JPEG's color detail is kept beside its brightness, which always keeps all of it.</summary>
public enum JpegSubsampling
{
    /// <summary>All of it (4:4:4): for text, screenshots and other hard edges between colors.</summary>
    None,

    /// <summary>Half across (4:2:2).</summary>
    Horizontal,

    /// <summary>Half across and half down (4:2:0), as cameras and the web keep it: for photographs.</summary>
    Both,
}

/// <summary>Writes baseline JPEG images, which everything that shows pictures reads.</summary>
/// <remarks>
/// The quantization tables, arithmetic and Huffman codes are libjpeg's with its defaults, so an image comes out byte for
/// byte as from <c>cjpeg</c> at the same quality and subsampling (but at the lowest qualities, where
/// that leaves the baseline format).
/// </remarks>
public static class JpegEncoder
{
    /// <summary>The most pixels a side of a JPEG may have.</summary>
    public const int MaxSize = 65535;

    private const int ConstBits = 13, Pass1Bits = 2;

    /// <summary>The place in a block, in rows, of each coefficient in the order they are written.</summary>
    private static ReadOnlySpan<byte> NaturalOrder =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    // The tables of the JPEG standard's annex K, at quality 50, in rows.
    private static ReadOnlySpan<byte> LuminanceQuantizers =>
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static ReadOnlySpan<byte> ChrominanceQuantizers =>
    [
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];

    // Its Huffman codes: how many there are of each length from one bit to sixteen, then their symbols.
    private static ReadOnlySpan<byte> LuminanceDc => [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static ReadOnlySpan<byte> ChrominanceDc => [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static ReadOnlySpan<byte> LuminanceAc =>
    [
        0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D,
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07, 0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08,
        0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0, 0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
        0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6,
        0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8, 0xF9, 0xFA,
    ];

    private static ReadOnlySpan<byte> ChrominanceAc =>
    [
        0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77,
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71, 0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91,
        0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0, 0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
        0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4,
        0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8, 0xF9, 0xFA,
    ];

    /// <summary>
    /// Encodes <paramref name="bitmap"/> at <paramref name="quality"/> from 1 to 100: around 85 for photographs, where
    /// more is hard to see, 95 for one to be edited again. A JPEG has no transparency, so what the bitmap lets through
    /// is <paramref name="background"/> (white by default), itself taken as opaque.
    /// </summary>
    /// <exception cref="ArgumentException">A side is longer than <see cref="MaxSize"/>.</exception>
    public static byte[] Encode(Bitmap bitmap, int quality = 85, JpegSubsampling subsampling = JpegSubsampling.Both, Color? background = null)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan((int)subsampling, 0, nameof(subsampling));
        ArgumentOutOfRangeException.ThrowIfGreaterThan((int)subsampling, (int)JpegSubsampling.Both, nameof(subsampling));
        if (bitmap.Width > MaxSize || bitmap.Height > MaxSize) throw new ArgumentException($"A JPEG's sides are at most {MaxSize} pixels, not {bitmap.Width} x {bitmap.Height}.", nameof(bitmap));

        var output = new Output(Math.Max(1024, bitmap.Width * bitmap.Height / 4));
        var luminance = Quantizers(LuminanceQuantizers, quality);
        var chrominance = Quantizers(ChrominanceQuantizers, quality);
        int across = subsampling == JpegSubsampling.None ? 1 : 2, down = subsampling == JpegSubsampling.Both ? 2 : 1;
        WriteHeaders(output, bitmap, luminance, chrominance, across, down);
        new Scan(output, bitmap, background ?? Colors.White, luminance, chrominance, across, down).Write();
        output.Write([0xFF, 0xD9]);
        return output.ToArray();
    }

    /// <summary>A table at a quality, as <c>jpeg_set_quality</c> makes it, kept within the baseline format's bytes.</summary>
    private static int[] Quantizers(ReadOnlySpan<byte> table, int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - (quality * 2);
        var scaled = new int[64];
        for (var i = 0; i < 64; i++) scaled[i] = Math.Clamp(((table[i] * scale) + 50) / 100, 1, 255);
        return scaled;
    }

    private static void WriteHeaders(Output output, Bitmap bitmap, int[] luminance, int[] chrominance, int across, int down)
    {
        // JFIF 1.01, with square pixels of no stated size.
        output.Write([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Span<byte> table = stackalloc byte[69];
        for (byte id = 0; id < 2; id++)
        {
            ReadOnlySpan<byte> start = [0xFF, 0xDB, 0, 67, id];
            start.CopyTo(table);
            var values = id == 0 ? luminance : chrominance;
            for (var k = 0; k < 64; k++) table[5 + k] = (byte)values[NaturalOrder[k]];
            output.Write(table);
        }
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)bitmap.Height);
        BinaryPrimitives.WriteUInt16BigEndian(size[2..], (ushort)bitmap.Width);
        output.Write([0xFF, 0xC0, 0, 17, 8, .. size, 3, 1, (byte)((across << 4) | down), 0, 2, 0x11, 1, 3, 0x11, 1]);
        WriteCodes(output, 0x00, LuminanceDc);
        WriteCodes(output, 0x10, LuminanceAc);
        WriteCodes(output, 0x01, ChrominanceDc);
        WriteCodes(output, 0x11, ChrominanceAc);
        output.Write([0xFF, 0xDA, 0, 12, 3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    private static void WriteCodes(Output output, byte id, ReadOnlySpan<byte> codes)
    {
        output.Write([0xFF, 0xC4, 0, (byte)(codes.Length + 3), id]);
        output.Write(codes);
    }

    /// <summary>The file so far, and the bits of the byte after it.</summary>
    private sealed class Output(int capacity)
    {
        private byte[] _data = new byte[capacity];
        private int _length;
        private ulong _bits;
        private int _bitCount;

        public void Write(ReadOnlySpan<byte> data)
        {
            Reserve(data.Length);
            data.CopyTo(_data.AsSpan(_length));
            _length += data.Length;
        }

        /// <summary>Writes <paramref name="count"/> bits (up to 32), most significant first, with a zero after every byte that is 0xFF.</summary>
        public void WriteBits(uint bits, int count)
        {
            _bits = (_bits << count) | bits;
            _bitCount += count;
            if (_bitCount < 8) return;
            Reserve(16);
            while (_bitCount >= 8)
            {
                _bitCount -= 8;
                var value = (byte)(_bits >> _bitCount);
                _data[_length++] = value;
                if (value == 0xFF) _data[_length++] = 0;
            }
        }

        /// <summary>Fills the last byte with ones.</summary>
        public void EndBits()
        {
            if (_bitCount > 0) WriteBits((1u << (8 - _bitCount)) - 1, 8 - _bitCount);
        }

        public byte[] ToArray() => _data.AsSpan(0, _length).ToArray();

        private void Reserve(int count)
        {
            if (_length + count > _data.Length) Array.Resize(ref _data, (int)Math.Min(Array.MaxLength, Math.Max(_length + (long)count, _data.Length * 2L)));
        }
    }

    /// <summary>Each symbol's code and its length.</summary>
    private sealed class Codes
    {
        private readonly ushort[] _codes = new ushort[256];
        private readonly byte[] _lengths = new byte[256];

        public Codes(ReadOnlySpan<byte> table)
        {
            int code = 0, at = 16;
            for (var length = 1; length <= 16; length++, code <<= 1)
            {
                for (var i = 0; i < table[length - 1]; i++, at++) (_codes[table[at]], _lengths[table[at]]) = ((ushort)code++, (byte)length);
            }
        }

        /// <summary>Writes a symbol, then the bits it says follow.</summary>
        public void Write(Output output, int symbol, uint bits, int count) => output.WriteBits(((uint)_codes[symbol] << count) | bits, _lengths[symbol] + count);
    }

    /// <summary>One component: its samples of the row of units being written, its tables, and the last block's average.</summary>
    private sealed class Component(int[] quantizers, Codes dc, Codes ac, int across, int down, int stride)
    {
        public readonly byte[] Samples = new byte[stride * down * 8];
        public readonly int[] Quantizers = quantizers;
        public readonly Codes Dc = dc;
        public readonly Codes Ac = ac;
        public readonly int Across = across;
        public readonly int Down = down;
        public readonly int Stride = stride;
        public int LastDc;

        /// <summary>The blocks that have some of the image, across and down; the units at the edges may have more.</summary>
        public int BlocksAcross;
        public int BlocksDown;
    }

    /// <summary>The one scan: units of a block of each component's (or two or four of the brightness), across and down.</summary>
    private sealed class Scan
    {
        private readonly Output _output;
        private readonly Bitmap _bitmap;
        private readonly int _across;
        private readonly int _down;
        private readonly int _unitsAcross;
        private readonly int _backgroundR;
        private readonly int _backgroundG;
        private readonly int _backgroundB;
        private readonly Component[] _components;
        private readonly int[] _block = new int[64];

        /// <summary>A row group's color at full size (the one or two rows that one row of the color components is made from).</summary>
        private readonly byte[] _cb;
        private readonly byte[] _cr;

        public Scan(Output output, Bitmap bitmap, Color background, int[] luminance, int[] chrominance, int across, int down)
        {
            (_output, _bitmap, _across, _down) = (output, bitmap, across, down);
            (_backgroundR, _backgroundG, _backgroundB) = (Byte(background.R), Byte(background.G), Byte(background.B));
            int unitWidth = across * 8, unitHeight = down * 8;
            _unitsAcross = (bitmap.Width + unitWidth - 1) / unitWidth;
            var dc = new Codes(ChrominanceDc);
            var ac = new Codes(ChrominanceAc);
            _components =
            [
                new Component(luminance, new Codes(LuminanceDc), new Codes(LuminanceAc), across, down, _unitsAcross * unitWidth)
                {
                    BlocksAcross = (bitmap.Width + 7) / 8,
                    BlocksDown = (bitmap.Height + 7) / 8,
                },
                Chrominance(),
                Chrominance(),
            ];
            _cb = new byte[_unitsAcross * unitWidth * down];
            _cr = new byte[_cb.Length];

            Component Chrominance() => new(chrominance, dc, ac, 1, 1, _unitsAcross * 8)
            {
                BlocksAcross = _unitsAcross,
                BlocksDown = (bitmap.Height + unitHeight - 1) / unitHeight,
            };

            static int Byte(float channel) => (int)MathF.Round(Math.Clamp(channel, 0, 1) * 255);
        }

        public void Write()
        {
            var unitHeight = _down * 8;
            for (int top = 0, unitRow = 0; top < _bitmap.Height; top += unitHeight, unitRow++)
            {
                ReadRows(top, unitHeight);
                for (var unit = 0; unit < _unitsAcross; unit++)
                {
                    foreach (var component in _components) WriteUnit(component, unit, unitRow);
                }
            }
            _output.EndBits();
        }

        private void WriteUnit(Component component, int unit, int unitRow)
        {
            for (var y = 0; y < component.Down; y++)
            {
                for (var x = 0; x < component.Across; x++)
                {
                    int column = (unit * component.Across) + x, row = (unitRow * component.Down) + y;
                    if (column >= component.BlocksAcross || row >= component.BlocksDown)
                    {
                        // Past the image: a block no different from the last, and flat.
                        component.Dc.Write(_output, 0, 0, 0);
                        component.Ac.Write(_output, 0, 0, 0);
                        continue;
                    }
                    var samples = component.Samples.AsSpan(((y * component.Stride) + column) * 8);
                    for (var line = 0; line < 8; line++)
                    {
                        for (var i = 0; i < 8; i++) _block[(line * 8) + i] = samples[(line * component.Stride) + i] - 128;
                    }
                    Transform(_block);
                    WriteBlock(component);
                }
            }
        }

        /// <summary>
        /// Converts a row of units' pixels to brightness and color, repeating the image's last column and row past its
        /// edges, and averages the color down.
        /// </summary>
        private void ReadRows(int top, int unitHeight)
        {
            var luminance = _components[0];
            int width = _bitmap.Width, height = _bitmap.Height, stride = luminance.Stride;
            for (var y = 0; y < unitHeight; y++)
            {
                var target = luminance.Samples.AsSpan(y * stride, stride);
                var group = y % _down;
                if (top + y >= height)
                {
                    luminance.Samples.AsSpan((y - 1) * stride, stride).CopyTo(target);
                    if (group > 0)
                    {
                        _cb.AsSpan(0, stride).CopyTo(_cb.AsSpan(group * stride));
                        _cr.AsSpan(0, stride).CopyTo(_cr.AsSpan(group * stride));
                    }
                }
                else
                {
                    Convert(_bitmap.Pixels.Slice((top + y) * _bitmap.Stride, _bitmap.Stride), target, _cb.AsSpan(group * stride, stride), _cr.AsSpan(group * stride, stride));
                    target[width..].Fill(target[width - 1]);
                    _cb.AsSpan((group * stride) + width, stride - width).Fill(_cb[(group * stride) + width - 1]);
                    _cr.AsSpan((group * stride) + width, stride - width).Fill(_cr[(group * stride) + width - 1]);
                }
                if (group != _down - 1) continue;
                var into = y / _down;
                // Rows of color past the last that has some of the image repeat it, averaged as it is.
                var past = top + y - group >= height;
                for (var c = 1; c < 3; c++)
                {
                    var component = _components[c];
                    var average = component.Samples.AsSpan(into * component.Stride, component.Stride);
                    if (past) component.Samples.AsSpan((into - 1) * component.Stride, component.Stride).CopyTo(average);
                    else Average(c == 1 ? _cb : _cr, stride, average);
                }
            }
        }

        /// <summary>BT.601's full-range brightness and color, as JFIF has them, in libjpeg's fixed point.</summary>
        private void Convert(ReadOnlySpan<byte> pixels, Span<byte> luminance, Span<byte> cb, Span<byte> cr)
        {
            const int Half = 1 << 15, Center = (128 << 16) + Half - 1;
            for (int x = 0, i = 0; i < pixels.Length; x++, i += 4)
            {
                int r = pixels[i], g = pixels[i + 1], b = pixels[i + 2], alpha = pixels[i + 3];
                if (alpha != 255)
                {
                    var rest = 255 - alpha;
                    r += ((_backgroundR * rest) + 127) / 255;
                    g += ((_backgroundG * rest) + 127) / 255;
                    b += ((_backgroundB * rest) + 127) / 255;
                }
                luminance[x] = (byte)(((19595 * r) + (38470 * g) + (7471 * b) + Half) >> 16);
                cb[x] = (byte)(((-11059 * r) - (21709 * g) + (32768 * b) + Center) >> 16);
                cr[x] = (byte)(((32768 * r) - (27439 * g) - (5329 * b) + Center) >> 16);
            }
        }

        /// <summary>Averages a row group's color into one row; halves round down and up in turn, so they don't drift.</summary>
        private void Average(byte[] group, int stride, Span<byte> average)
        {
            if (_across == 1)
            {
                group.AsSpan(0, stride).CopyTo(average);
                return;
            }
            var first = group.AsSpan(0, stride);
            if (_down == 1)
            {
                for (var x = 0; x < average.Length; x++) average[x] = (byte)((first[x * 2] + first[(x * 2) + 1] + (x & 1)) >> 1);
                return;
            }
            var second = group.AsSpan(stride, stride);
            for (var x = 0; x < average.Length; x++)
            {
                average[x] = (byte)((first[x * 2] + first[(x * 2) + 1] + second[x * 2] + second[(x * 2) + 1] + 1 + (x & 1)) >> 2);
            }
        }

        /// <summary>Quantizes the transformed block and writes its codes.</summary>
        private void WriteBlock(Component component)
        {
            var quantizers = component.Quantizers;
            var average = Quantize(_block[0], quantizers[0]);
            var difference = average - component.LastDc;
            component.LastDc = average;
            var (bits, count) = Magnitude(difference);
            component.Dc.Write(_output, count, bits, count);

            var zeros = 0;
            for (var k = 1; k < 64; k++)
            {
                var at = NaturalOrder[k];
                var value = Quantize(_block[at], quantizers[at]);
                if (value == 0)
                {
                    zeros++;
                    continue;
                }
                for (; zeros > 15; zeros -= 16) component.Ac.Write(_output, 0xF0, 0, 0);
                (bits, count) = Magnitude(value);
                component.Ac.Write(_output, (zeros << 4) | count, bits, count);
                zeros = 0;
            }
            if (zeros > 0) component.Ac.Write(_output, 0, 0, 0);
        }

        /// <summary>A coefficient (scaled up by eight) divided by its quantizer, rounded half away from zero.</summary>
        private static int Quantize(int value, int quantizer)
        {
            var divisor = quantizer * 8;
            return value < 0 ? -((-value + (divisor / 2)) / divisor) : (value + (divisor / 2)) / divisor;
        }

        /// <summary>How many bits a value takes, and the bits: a negative one's are of the value less one.</summary>
        private static (uint Bits, int Count) Magnitude(int value)
        {
            var count = 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));
            return ((uint)(value < 0 ? value - 1 : value) & ((1u << count) - 1), count);
        }

        /// <summary>
        /// The forward cosine transform, scaled up by eight: Loeffler, Ligtenberg and Moschytz's with libjpeg's thirteen-bit
        /// constants (its <c>jfdctint</c>), rows and then columns.
        /// </summary>
        private static void Transform(Span<int> block)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                // Rows keep two more bits, which columns take off again.
                int step = pass == 0 ? 1 : 8, next = pass == 0 ? 8 : 1;
                var shift = pass == 0 ? ConstBits - Pass1Bits : ConstBits + Pass1Bits;
                for (var line = 0; line < 8; line++)
                {
                    var v = block[(line * next)..];
                    int s0 = v[0] + v[step * 7], d0 = v[0] - v[step * 7], s1 = v[step] + v[step * 6], d1 = v[step] - v[step * 6];
                    int s2 = v[step * 2] + v[step * 5], d2 = v[step * 2] - v[step * 5], s3 = v[step * 3] + v[step * 4], d3 = v[step * 3] - v[step * 4];

                    int even0 = s0 + s3, even3 = s0 - s3, even1 = s1 + s2, even2 = s1 - s2;
                    if (pass == 0)
                    {
                        v[0] = (even0 + even1) << Pass1Bits;
                        v[step * 4] = (even0 - even1) << Pass1Bits;
                    }
                    else
                    {
                        v[0] = Descale(even0 + even1, Pass1Bits);
                        v[step * 4] = Descale(even0 - even1, Pass1Bits);
                    }
                    var turn = (even2 + even3) * 4433;
                    v[step * 2] = Descale(turn + (even3 * 6270), shift);
                    v[step * 6] = Descale(turn - (even2 * 15137), shift);

                    int z1 = (d3 + d0) * -7373, z2 = (d2 + d1) * -20995, z3 = d3 + d1, z4 = d2 + d0;
                    var z5 = (z3 + z4) * 9633;
                    z3 = (z3 * -16069) + z5;
                    z4 = (z4 * -3196) + z5;
                    v[step * 7] = Descale((d3 * 2446) + z1 + z3, shift);
                    v[step * 5] = Descale((d2 * 16819) + z2 + z4, shift);
                    v[step * 3] = Descale((d1 * 25172) + z2 + z3, shift);
                    v[step] = Descale((d0 * 12299) + z1 + z4, shift);
                }
            }
        }

        private static int Descale(int value, int shift) => (value + (1 << (shift - 1))) >> shift;
    }
}
