using System.Globalization;
using System.Numerics;

namespace Cis.Graphics.Svg;

/// <summary>Reads the values of SVG attributes and CSS properties: numbers, lengths, lists, colors and transforms.</summary>
/// <remarks>What isn't valid reads as nothing, and the attribute then as if it weren't there, as browsers take it.</remarks>
internal ref struct SvgScanner(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _at;

    public readonly bool AtEnd => _at >= _text.Length;

    public void SkipSpace()
    {
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++;
    }

    /// <summary>Skips white space with at most one comma in it.</summary>
    public void SkipSeparator()
    {
        SkipSpace();
        if (_at >= _text.Length || _text[_at] != ',') return;
        _at++;
        SkipSpace();
    }

    public bool Skip(char expected)
    {
        if (_at >= _text.Length || _text[_at] != expected) return false;
        _at++;
        return true;
    }

    /// <summary>A name: letters, digits and dashes.</summary>
    public ReadOnlySpan<char> Word()
    {
        var start = _at;
        while (_at < _text.Length && (char.IsAsciiLetterOrDigit(_text[_at]) || _text[_at] == '-')) _at++;
        return _text[start.._at];
    }

    /// <summary>What comes before <paramref name="end"/>, which is skipped; false if it doesn't come.</summary>
    public bool TryUntil(char end, out ReadOnlySpan<char> value)
    {
        var length = _text[_at..].IndexOf(end);
        value = length < 0 ? default : _text.Slice(_at, length);
        if (length < 0) return false;
        _at += length + 1;
        return true;
    }

    public readonly ReadOnlySpan<char> Rest => _text[_at..];

    /// <summary>A finite number, of a magnitude that stays finite in what is made of it.</summary>
    public bool TryNumber(out float value)
    {
        var start = _at;
        var at = _at;
        if (at < _text.Length && _text[at] is '+' or '-') at++;
        var digits = at;
        while (at < _text.Length && char.IsAsciiDigit(_text[at])) at++;
        var count = at - digits;
        if (at < _text.Length && _text[at] == '.')
        {
            var fraction = ++at;
            while (at < _text.Length && char.IsAsciiDigit(_text[at])) at++;
            count += at - fraction;
        }
        value = 0;
        if (count == 0) return false;
        // An e is an exponent only with digits after it: in "2em" it is a unit.
        if (at < _text.Length && _text[at] is 'e' or 'E')
        {
            var exponent = at + 1;
            if (exponent < _text.Length && _text[exponent] is '+' or '-') exponent++;
            if (exponent < _text.Length && char.IsAsciiDigit(_text[exponent]))
            {
                while (exponent < _text.Length && char.IsAsciiDigit(_text[exponent])) exponent++;
                at = exponent;
            }
        }
        if (!float.TryParse(_text[start..at], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !(MathF.Abs(value) <= SvgLength.Most)) return false;
        _at = at;
        return true;
    }

    /// <summary>A number and the unit right after it.</summary>
    public bool TryLength(out SvgLength length)
    {
        length = default;
        if (!TryNumber(out var value)) return false;
        if (Skip('%'))
        {
            length = new SvgLength(value / 100, SvgUnit.Percent);
            return true;
        }
        var word = Word();
        (var factor, var unit) = word switch
        {
            "" or "px" => (1f, SvgUnit.Number),
            "pt" => (96f / 72, SvgUnit.Number),
            "pc" => (16f, SvgUnit.Number),
            "in" => (96f, SvgUnit.Number),
            "cm" => (96f / 2.54f, SvgUnit.Number),
            "mm" => (96f / 25.4f, SvgUnit.Number),
            "q" or "Q" => (96f / 101.6f, SvgUnit.Number),
            "em" => (1f, SvgUnit.Em),
            "rem" => (16f, SvgUnit.Number),
            "ex" or "ch" => (0.5f, SvgUnit.Em),
            _ => (0f, SvgUnit.None),
        };
        if (unit == SvgUnit.None) return false;
        length = new SvgLength(value * factor, unit);
        return true;
    }

    public static bool TryParseLength(string? text, out SvgLength length)
    {
        length = default;
        if (text is null) return false;
        var scanner = new SvgScanner(text);
        scanner.SkipSpace();
        if (!scanner.TryLength(out length)) return false;
        scanner.SkipSpace();
        return scanner.AtEnd;
    }

    public static bool TryParseNumber(string? text, out float value)
    {
        value = 0;
        if (text is null) return false;
        var scanner = new SvgScanner(text);
        scanner.SkipSpace();
        if (!scanner.TryNumber(out value)) return false;
        scanner.SkipSpace();
        return scanner.AtEnd;
    }

    /// <summary>A number, or a percentage as a part of one, kept between 0 and 1.</summary>
    public static bool TryParseFraction(string? text, out float value)
    {
        value = 0;
        if (!TryParseLength(text, out var length) || length.Unit is not (SvgUnit.Number or SvgUnit.Percent)) return false;
        value = Math.Clamp(length.Value, 0, 1);
        return true;
    }

    /// <summary>Numbers apart by white space or commas, up to where they stop being numbers.</summary>
    public static List<float> ParseNumbers(string? text)
    {
        var numbers = new List<float>();
        var scanner = new SvgScanner(text);
        scanner.SkipSpace();
        while (scanner.TryNumber(out var value))
        {
            numbers.Add(value);
            scanner.SkipSeparator();
        }
        return numbers;
    }

    /// <summary>A list of transforms as one: the last applies to a point first.</summary>
    public static bool TryParseTransform(string text, out Matrix3x2 transform)
    {
        transform = Matrix3x2.Identity;
        var scanner = new SvgScanner(text);
        scanner.SkipSpace();
        if (scanner.Rest.SequenceEqual("none")) return true;
        Span<float> v = stackalloc float[6];
        while (!scanner.AtEnd)
        {
            var name = scanner.Word();
            scanner.SkipSpace();
            if (!scanner.Skip('(')) return false;
            var count = 0;
            scanner.SkipSpace();
            while (!scanner.Skip(')'))
            {
                if (count == 6 || !scanner.TryNumber(out v[count])) return false;
                // CSS writes units: pixels change nothing, and angles are turned into degrees.
                v[count] *= scanner.Word() switch { "" or "px" or "deg" => 1, "rad" => 180 / MathF.PI, "turn" => 360, "grad" => 0.9f, _ => float.NaN };
                if (float.IsNaN(v[count++])) return false;
                scanner.SkipSeparator();
            }
            Matrix3x2? step = (name.ToString(), count) switch
            {
                ("matrix", 6) => new Matrix3x2(v[0], v[1], v[2], v[3], v[4], v[5]),
                ("translate", 1) => Matrix3x2.CreateTranslation(v[0], 0),
                ("translate", 2) => Matrix3x2.CreateTranslation(v[0], v[1]),
                ("translateX", 1) => Matrix3x2.CreateTranslation(v[0], 0),
                ("translateY", 1) => Matrix3x2.CreateTranslation(0, v[0]),
                ("scale", 1) => Matrix3x2.CreateScale(v[0]),
                ("scale", 2) => Matrix3x2.CreateScale(v[0], v[1]),
                ("scaleX", 1) => Matrix3x2.CreateScale(v[0], 1),
                ("scaleY", 1) => Matrix3x2.CreateScale(1, v[0]),
                ("rotate", 1) => Rotation(v[0]),
                ("rotate", 3) => Matrix3x2.CreateTranslation(-v[1], -v[2]) * Rotation(v[0]) * Matrix3x2.CreateTranslation(v[1], v[2]),
                ("skewX", 1) => new Matrix3x2(1, 0, MathF.Tan(v[0] * MathF.PI / 180), 1, 0, 0),
                ("skewY", 1) => new Matrix3x2(1, MathF.Tan(v[0] * MathF.PI / 180), 0, 1, 0, 0),
                _ => null,
            };
            if (step is null) return false;
            transform = step.Value * transform;
            scanner.SkipSeparator();
        }
        return SvgGeometry.IsFinite(transform);

        // Right angles come out exact, so what is upright stays so.
        static Matrix3x2 Rotation(float degrees)
        {
            var (sin, cos) = (degrees % 360) switch
            {
                0 => (0f, 1f),
                90 or -270 => (1f, 0f),
                180 or -180 => (0f, -1f),
                270 or -90 => (-1f, 0f),
                var other => MathF.SinCos(other * MathF.PI / 180),
            };
            return new Matrix3x2(cos, sin, -sin, cos, 0, 0);
        }
    }

    /// <summary>A CSS color: a name, <c>#rgb</c> with or without alpha, in three to eight digits, <c>rgb()</c> and <c>hsl()</c> in either way of writing them, or <c>color()</c> of sRGB or Display P3.</summary>
    public static bool TryParseColor(ReadOnlySpan<char> text, out Color color)
    {
        text = text.Trim();
        color = default;
        if (text.IsEmpty) return false;
        if (text[0] == '#') return text.Length is 4 or 5 or 7 or 9 && TryParseHex(text[1..], out color);
        var scanner = new SvgScanner(text);
        var name = scanner.Word();
        if (!scanner.Skip('(')) return SvgColors.TryGet(text, out color);
        var isHsl = name.StartsWith("hsl", StringComparison.OrdinalIgnoreCase);
        var isP3 = false;
        // Numbers of color() go to 1.
        var most = 255f;
        if (name.Equals("color", StringComparison.OrdinalIgnoreCase))
        {
            scanner.SkipSpace();
            var space = scanner.Word();
            isP3 = space.Equals("display-p3", StringComparison.OrdinalIgnoreCase);
            if (!isP3 && !space.Equals("srgb", StringComparison.OrdinalIgnoreCase)) return false;
            most = 1;
        }
        else if (!isHsl && !name.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        Span<float> v = [0, 0, 0, 1];
        for (var i = 0; i < 4; i++)
        {
            scanner.SkipSeparator();
            if (i == 3)
            {
                scanner.Skip('/');
                scanner.SkipSpace();
                if (scanner.Skip(')')) break;
            }
            if (!scanner.TryNumber(out v[i])) return false;
            var isPercent = scanner.Skip('%');
            if (!isPercent && isHsl && i == 0) scanner.Word();
            v[i] = i == 3 ? isPercent ? v[i] / 100 : v[i] : isHsl ? i == 0 ? v[i] : v[i] / 100 : v[i] / (isPercent ? 100 : most);
        }
        color = isHsl
            ? Color.FromHsl(((v[0] % 360) + 360) % 360, Math.Clamp(v[1], 0, 1), Math.Clamp(v[2], 0, 1), Math.Clamp(v[3], 0, 1))
            : new Color(Math.Clamp(v[0], 0, 1), Math.Clamp(v[1], 0, 1), Math.Clamp(v[2], 0, 1), Math.Clamp(v[3], 0, 1));
        if (isP3) color = FromDisplayP3(color);
        return true;
    }

    /// <summary>The nearest color in sRGB: what it can't show of a channel is left out, as on a screen that is sRGB.</summary>
    private static Color FromDisplayP3(Color color)
    {
        float r = ToLight(color.R), g = ToLight(color.G), b = ToLight(color.B);
        return new Color(
            FromLight((1.2249401f * r) - (0.2249401f * g)), FromLight((-0.0420569f * r) + (1.0420569f * g)),
            FromLight((-0.0196376f * r) - (0.0786361f * g) + (1.0982737f * b)), color.A);

        static float ToLight(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);

        static float FromLight(float value)
        {
            value = Math.Clamp(value, 0, 1);
            return value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1 / 2.4f)) - 0.055f;
        }
    }

    private static bool TryParseHex(ReadOnlySpan<char> digits, out Color color)
    {
        color = default;
        Span<byte> channels = [0, 0, 0, 255];
        var size = digits.Length <= 4 ? 1 : 2;
        for (var i = 0; i * size < digits.Length; i++)
        {
            if (!byte.TryParse(digits.Slice(i * size, size), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out channels[i])) return false;
            if (size == 1) channels[i] *= 17;
        }
        color = Color.FromRgba(channels[0], channels[1], channels[2], channels[3]);
        return true;
    }
}

internal enum SvgUnit : byte
{
    None,
    Number,
    Percent,
    Em,
}

/// <summary>A length: in user units, or as a part of the viewport (0 to 1) or of the font's size.</summary>
internal readonly record struct SvgLength(float Value, SvgUnit Unit)
{
    /// <summary>The largest number taken for one: what is made of larger ones would not stay finite.</summary>
    public const float Most = 1e9f;

    /// <summary>In user units, where all of a percentage is <paramref name="whole"/>.</summary>
    public float In(float whole, float fontSize) => Unit switch { SvgUnit.Percent => Value * whole, SvgUnit.Em => Value * fontSize, _ => Value };
}
