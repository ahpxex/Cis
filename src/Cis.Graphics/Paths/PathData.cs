using System.Globalization;

namespace Cis.Graphics;

/// <summary>
/// Reads SVG path data (the <c>d</c> attribute of an SVG <c>&lt;path&gt;</c>): the commands M, L, H, V, C, S, Q, T, A
/// and Z, each absolute in upper case and relative to the current point in lower case, as the SVG 2 grammar has them.
/// </summary>
/// <remarks>
/// As in SVG: a command's arguments may repeat without the letter (after M or m, the repeats are lines); numbers part
/// at a comma, white space, a sign or a second decimal point (<c>1.5.5</c> is two numbers); an arc's two flags may be
/// written with nothing between them and what follows (<c>a1 1 0 01 2 2</c>); S and T reflect the previous curve's
/// last control point, or take the current point after anything else; after Z the current point is the subpath's
/// start. An empty string, or only white space, is an empty path. Anything else is a <see cref="FormatException"/>
/// saying where.
/// </remarks>
internal ref struct PathData
{
    private readonly ReadOnlySpan<char> _data;
    private int _at;

    private PathData(ReadOnlySpan<char> data)
    {
        _data = data;
        _at = 0;
    }

    /// <summary>Appends the path <paramref name="data"/> describes to <paramref name="builder"/>.</summary>
    public static void Append(PathBuilder builder, ReadOnlySpan<char> data)
    {
        var reader = new PathData(data);
        reader.Read(builder);
    }

    private void Read(PathBuilder builder)
    {
        SkipSpace();
        if (_at == _data.Length) return;
        if (char.ToUpperInvariant(_data[_at]) != 'M') throw Error("path data starts with a move (M or m)");
        var current = default(Point);
        var start = default(Point);
        // The last control point of the curve before, for S (cubic) and T (quadratic) to reflect; null after anything else.
        Point? lastCubic = null;
        Point? lastQuad = null;
        var command = '\0';
        while (true)
        {
            SkipSpace();
            if (_at == _data.Length) return;
            var c = _data[_at];
            if (IsCommand(c))
            {
                command = c;
                _at++;
            }
            else if (command is '\0' or 'Z' or 'z')
            {
                throw Error($"'{c}' isn't a command");
            }
            // Otherwise the arguments of the command before, again.
            var relative = char.IsLower(command);
            var origin = relative ? current : default;
            Point? cubic = null;
            Point? quad = null;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    current = origin + Pair();
                    builder.MoveTo(current);
                    start = current;
                    // Further pairs are lines, relative if the move was.
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    current = origin + Pair();
                    builder.LineTo(current);
                    break;
                case 'H':
                    current = new Point((relative ? current.X : 0) + Number(), current.Y);
                    builder.LineTo(current);
                    break;
                case 'V':
                    current = new Point(current.X, (relative ? current.Y : 0) + Number());
                    builder.LineTo(current);
                    break;
                case 'C':
                    {
                        var c1 = origin + Pair();
                        var c2 = origin + Pair();
                        current = origin + Pair();
                        builder.CubicTo(c1, c2, current);
                        cubic = c2;
                        break;
                    }
                case 'S':
                    {
                        var c1 = lastCubic is { } last ? Reflect(last, current) : current;
                        var c2 = origin + Pair();
                        current = origin + Pair();
                        builder.CubicTo(c1, c2, current);
                        cubic = c2;
                        break;
                    }
                case 'Q':
                    {
                        var control = origin + Pair();
                        current = origin + Pair();
                        builder.QuadTo(control, current);
                        quad = control;
                        break;
                    }
                case 'T':
                    {
                        var control = lastQuad is { } last ? Reflect(last, current) : current;
                        current = origin + Pair();
                        builder.QuadTo(control, current);
                        quad = control;
                        break;
                    }
                case 'A':
                    {
                        var rx = Number();
                        var ry = Number();
                        var rotation = Number();
                        var largeArc = Flag();
                        var sweep = Flag();
                        current = origin + Pair();
                        builder.ArcTo(rx, ry, rotation, largeArc, sweep, current);
                        break;
                    }
                default:
                    builder.Close();
                    current = start;
                    break;
            }
            lastCubic = cubic;
            lastQuad = quad;
        }
    }

    private static bool IsCommand(char c) => "MmLlHhVvCcSsQqTtAaZz".Contains(c);

    private static Point Reflect(Point control, Point about) => new((2 * about.X) - control.X, (2 * about.Y) - control.Y);

    private Point Pair()
    {
        var x = Number();
        var y = Number();
        return new Point(x, y);
    }

    /// <summary>A number, after the white space and comma that may come before it.</summary>
    private float Number()
    {
        SkipSeparator();
        var begin = _at;
        if (_at < _data.Length && _data[_at] is '+' or '-') _at++;
        var digits = Digits();
        if (_at < _data.Length && _data[_at] == '.')
        {
            _at++;
            digits += Digits();
        }
        if (digits == 0)
        {
            _at = begin;
            throw Error(_at == _data.Length ? "a number is missing at the end" : $"a number was expected, not '{_data[_at]}'");
        }
        if (_at < _data.Length && _data[_at] is 'e' or 'E')
        {
            var mark = _at;
            _at++;
            if (_at < _data.Length && _data[_at] is '+' or '-') _at++;
            // An "e" with no digits after it isn't an exponent.
            if (Digits() == 0) _at = mark;
        }
        var value = float.Parse(_data[begin.._at], NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!float.IsFinite(value)) throw Error("a number is out of range", begin);
        return value;
    }

    /// <summary>An arc's flag: a single 0 or 1, which needs nothing after it.</summary>
    private bool Flag()
    {
        SkipSeparator();
        if (_at < _data.Length && _data[_at] is '0' or '1') return _data[_at++] == '1';
        throw Error(_at == _data.Length ? "an arc flag is missing at the end" : $"an arc flag is 0 or 1, not '{_data[_at]}'");
    }

    private int Digits()
    {
        var begin = _at;
        while (_at < _data.Length && char.IsAsciiDigit(_data[_at])) _at++;
        return _at - begin;
    }

    private void SkipSpace()
    {
        while (_at < _data.Length && IsSpace(_data[_at])) _at++;
    }

    private void SkipSeparator()
    {
        SkipSpace();
        if (_at < _data.Length && _data[_at] == ',')
        {
            _at++;
            SkipSpace();
        }
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private readonly FormatException Error(string what) => Error(what, _at);

    private static FormatException Error(string what, int at) => new($"Path data is invalid at character {at}: {what}.");
}
