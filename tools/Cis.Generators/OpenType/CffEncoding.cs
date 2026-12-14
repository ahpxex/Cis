using System.Globalization;

namespace Cis.Generators.OpenType;

/// <summary>
/// How CFF writes numbers, as fontTools 4.63's <c>psCharStrings.py</c> encodes them: integers in the shortest of the
/// one-, two-, three-byte forms, then 16-bit (and in DICTs 32-bit); reals in DICTs as nibbles of their
/// <c>%.8G</c> text; fractional numbers in charstrings as 16.16 fixed.
/// </summary>
internal static class CffEncoding
{
    /// <summary>An integer in a DICT (<c>encodeIntCFF</c>).</summary>
    public static byte[] IntDict(long value) => Int(value, fourByteOp: 29);

    /// <summary>An integer in a Type 2 charstring (<c>encodeIntT2</c>), which has no 32-bit integer form.</summary>
    public static byte[] IntCharString(long value) => Int(value, fourByteOp: 255);

    private static byte[] Int(long value, byte fourByteOp)
    {
        if (value is >= -107 and <= 107) return [(byte)(value + 139)];
        if (value is >= 108 and <= 1131)
        {
            var v = value - 108;
            return [(byte)((v >> 8) + 247), (byte)(v & 0xFF)];
        }
        if (value is >= -1131 and <= -108)
        {
            var v = -value - 108;
            return [(byte)((v >> 8) + 251), (byte)(v & 0xFF)];
        }
        if (value is >= short.MinValue and <= short.MaxValue) return [28, (byte)(value >> 8), (byte)value];
        if (value is < int.MinValue or > int.MaxValue) throw new GeneratorException($"{value} does not fit a CFF integer");
        return [fourByteOp, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    /// <summary>A fractional number in a charstring (<c>encodeFixed</c>): 16.16 fixed, or an integer when it is one.</summary>
    public static byte[] Fixed(double value)
    {
        var fixedValue = (long)Math.Floor(value * 65536 + 0.5);
        if ((fixedValue & 0xFFFF) == 0) return IntCharString(fixedValue >> 16);
        return [255, (byte)(fixedValue >> 24), (byte)(fixedValue >> 16), (byte)(fixedValue >> 8), (byte)fixedValue];
    }

    /// <summary>A number in a DICT (<c>encodeNumber</c>): an integer as one, anything else as a real.</summary>
    public static byte[] Number(object value) => value switch
    {
        int i => IntDict(i),
        long l => IntDict(l),
        double d => Real(d),
        _ => throw new GeneratorException($"not a CFF number: {value}"),
    };

    /// <summary>A real in a DICT (<c>encodeFloat</c>): its <c>%.8G</c> text reshaped and packed as nibbles.</summary>
    public static byte[] Real(double value)
    {
        if (value == 0) return [30, 0x0F];
        var s = FormatG8(value);
        if (s.StartsWith("0.", StringComparison.Ordinal))
        {
            s = s[1..];
        }
        else if (s.StartsWith("-0.", StringComparison.Ordinal))
        {
            s = "-" + s[2..];
        }
        else if (s.EndsWith("000", StringComparison.Ordinal))
        {
            var significant = s.TrimEnd('0');
            s = $"{significant}E{s.Length - significant.Length}";
        }
        else
        {
            var dot = s.IndexOf('.', StringComparison.Ordinal);
            var e = s.IndexOf('E', StringComparison.Ordinal);
            if (dot != -1 && e != -1)
            {
                var integerPart = s[..dot];
                var fraction = s[(dot + 1)..e];
                var exponent = int.Parse(s[(e + 1)..], CultureInfo.InvariantCulture) - fraction.Length;
                s = exponent == 1 ? $"{integerPart}{fraction}0" : $"{integerPart}{fraction}E{exponent}";
            }
        }
        if (s.StartsWith(".0", StringComparison.Ordinal) || s.StartsWith("-.0", StringComparison.Ordinal))
        {
            var dot = s.IndexOf('.', StringComparison.Ordinal);
            var sign = s[..dot];
            var rest = s[(dot + 1)..];
            s = $"{sign}{rest.TrimStart('0')}E-{rest.Length}";
        }

        var nibbles = new List<int>();
        while (s.Length > 0)
        {
            var c = s[0];
            s = s[1..];
            int nibble;
            if (c == 'E')
            {
                nibble = 0xB;
                if (s.StartsWith('-'))
                {
                    s = s[1..];
                    nibble = 0xC;
                }
                else if (s.StartsWith('+'))
                {
                    s = s[1..];
                }
                if (s.StartsWith('0')) s = s[1..];
            }
            else
            {
                nibble = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    '.' => 0xA,
                    '-' => 0xE,
                    _ => throw new GeneratorException($"'{c}' in a CFF real"),
                };
            }
            nibbles.Add(nibble);
        }
        nibbles.Add(0xF);
        if (nibbles.Count % 2 == 1) nibbles.Add(0xF);
        var bytes = new byte[1 + nibbles.Count / 2];
        bytes[0] = 30;
        for (var i = 0; i < nibbles.Count; i += 2) bytes[1 + i / 2] = (byte)(nibbles[i] << 4 | nibbles[i + 1]);
        return bytes;
    }

    /// <summary>
    /// The number as Python's <c>"%.8G"</c> writes it: eight significant digits, in scientific form when the exponent
    /// is below -4 or from 8, trailing zeros dropped, the exponent with at least two digits.
    /// </summary>
    public static string FormatG8(double value)
    {
        var scientific = value.ToString("E7", CultureInfo.InvariantCulture);
        var e = scientific.IndexOf('E', StringComparison.Ordinal);
        var exponent = int.Parse(scientific[(e + 1)..], CultureInfo.InvariantCulture);
        if (exponent is < -4 or >= 8)
        {
            var mantissa = scientific[..e];
            if (mantissa.Contains('.', StringComparison.Ordinal)) mantissa = mantissa.TrimEnd('0').TrimEnd('.');
            return $"{mantissa}E{(exponent < 0 ? '-' : '+')}{Math.Abs(exponent):00}";
        }
        var fixedText = value.ToString("F" + (7 - exponent).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if (fixedText.Contains('.', StringComparison.Ordinal)) fixedText = fixedText.TrimEnd('0').TrimEnd('.');
        return fixedText;
    }
}
