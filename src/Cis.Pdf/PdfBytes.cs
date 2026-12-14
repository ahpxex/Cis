using System.Globalization;
using System.Numerics;
using System.Text;

namespace Cis.Pdf;

/// <summary>
/// A growing buffer of PDF syntax: dictionaries, arrays, strings and content-stream operators, written as the bytes a
/// PDF holds. Numbers are written in fixed point with at most <see cref="Decimals"/> decimals and never in exponent
/// form (which PDF does not have), so the same values always give the same bytes.
/// </summary>
internal sealed class PdfBytes
{
    /// <summary>
    /// Decimals of every real number written: a hundred-thousandth of a point in coordinates, far below anything a
    /// device shows, and colors and alphas to within a fiftieth of an 8-bit level.
    /// </summary>
    public const int Decimals = 5;

    private byte[] _bytes;
    private int _length;

    public PdfBytes(int capacity = 256) => _bytes = new byte[capacity];

    public int Length => _length;

    public ReadOnlySpan<byte> Span => _bytes.AsSpan(0, _length);

    public void Clear() => _length = 0;

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _bytes.Length) Array.Resize(ref _bytes, Math.Max(_length + count, _bytes.Length * 2));
        return _bytes.AsSpan(_length, count);
    }

    public PdfBytes Byte(byte value)
    {
        Reserve(1)[0] = value;
        _length++;
        return this;
    }

    public PdfBytes Bytes(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(Reserve(bytes.Length));
        _length += bytes.Length;
        return this;
    }

    /// <summary>Writes ASCII text as is (syntax: operators, keywords, delimiters).</summary>
    public PdfBytes Raw(string ascii)
    {
        var span = Reserve(ascii.Length);
        for (var i = 0; i < ascii.Length; i++) span[i] = (byte)ascii[i];
        _length += ascii.Length;
        return this;
    }

    /// <summary>Writes a space unless the buffer is empty or already ends in white space or a delimiter.</summary>
    public PdfBytes Space()
    {
        if (_length > 0 && _bytes[_length - 1] is not ((byte)' ' or (byte)'\n' or (byte)'[' or (byte)'(' or (byte)'<' or (byte)'{')) Byte((byte)' ');
        return this;
    }

    public PdfBytes Int(long value)
    {
        Space();
        var span = Reserve(20);
        value.TryFormat(span, out var written, default, CultureInfo.InvariantCulture);
        _length += written;
        return this;
    }

    /// <summary>A real number, rounded to <see cref="Decimals"/> decimals; non-finite values are written as 0.</summary>
    public PdfBytes Real(double value)
    {
        Space();
        if (!double.IsFinite(value)) value = 0;
        value = Math.Round(value, Decimals, MidpointRounding.AwayFromZero);
        // Negative zero, and values that round to it, are written as 0.
        if (value == 0) value = 0;
        var span = Reserve(48);
        value.TryFormat(span, out var written, "0.#####", CultureInfo.InvariantCulture);
        _length += written;
        return this;
    }

    public PdfBytes Reals(params ReadOnlySpan<double> values)
    {
        foreach (var value in values) Real(value);
        return this;
    }

    public PdfBytes Matrix(in Matrix3x2 m) => Reals(m.M11, m.M12, m.M21, m.M22, m.M31, m.M32);

    /// <summary>Writes an operator after its operands, ending the line.</summary>
    public PdfBytes Op(string op)
    {
        Space();
        Raw(op);
        return Byte((byte)'\n');
    }

    /// <summary>A name object (<c>/Name</c>), escaping the characters a name can't hold as they are.</summary>
    public PdfBytes Name(string name)
    {
        Space();
        Byte((byte)'/');
        foreach (var b in Encoding.UTF8.GetBytes(name))
        {
            if (b is < 0x21 or > 0x7E or (byte)'#' or (byte)'/' or (byte)'%' or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}')
            {
                Byte((byte)'#');
                Hex(b);
            }
            else
            {
                Byte(b);
            }
        }
        return this;
    }

    public PdfBytes Ref(int objectNumber)
    {
        Int(objectNumber);
        return Raw(" 0 R");
    }

    /// <summary>A hex string of raw bytes: <c>&lt;0A1B&gt;</c>.</summary>
    public PdfBytes HexString(ReadOnlySpan<byte> bytes)
    {
        Space();
        Byte((byte)'<');
        foreach (var b in bytes) Hex(b);
        return Byte((byte)'>');
    }

    /// <summary>
    /// A text string (document information, ActualText): a literal string when it is printable ASCII, else UTF-16BE
    /// after a byte order mark, as a hex string.
    /// </summary>
    public PdfBytes TextString(string text)
    {
        Space();
        var ascii = true;
        foreach (var c in text) ascii &= c is >= ' ' and <= '~';
        if (ascii)
        {
            Byte((byte)'(');
            foreach (var c in text)
            {
                if (c is '(' or ')' or '\\') Byte((byte)'\\');
                Byte((byte)c);
            }
            return Byte((byte)')');
        }
        Byte((byte)'<');
        Hex(0xFE);
        Hex(0xFF);
        foreach (var c in text)
        {
            Hex((byte)(c >> 8));
            Hex((byte)c);
        }
        return Byte((byte)'>');
    }

    /// <summary>Two hex digits of a 16-bit code, big-endian, without delimiters.</summary>
    public PdfBytes HexCode(ushort code)
    {
        Hex((byte)(code >> 8));
        Hex((byte)code);
        return this;
    }

    /// <summary>A byte as two hexadecimal digits, as a one-byte code goes in a hexadecimal string.</summary>
    public PdfBytes HexByte(byte b)
    {
        Hex(b);
        return this;
    }

    private void Hex(byte b)
    {
        const string Digits = "0123456789ABCDEF";
        var span = Reserve(2);
        span[0] = (byte)Digits[b >> 4];
        span[1] = (byte)Digits[b & 15];
        _length += 2;
    }

    public PdfBytes Line() => Byte((byte)'\n');

    /// <summary>Starts a dictionary: <c>&lt;&lt;</c>.</summary>
    public PdfBytes Open()
    {
        Space();
        return Raw("<<");
    }

    /// <summary>Ends a dictionary: <c>&gt;&gt;</c>.</summary>
    public PdfBytes Close()
    {
        Space();
        return Raw(">>");
    }

    /// <summary>A dictionary key: a name.</summary>
    public PdfBytes Key(string key)
    {
        Byte((byte)' ');
        return Name(key);
    }

    public PdfBytes OpenArray()
    {
        Space();
        return Byte((byte)'[');
    }

    public PdfBytes CloseArray() => Byte((byte)']');
}
