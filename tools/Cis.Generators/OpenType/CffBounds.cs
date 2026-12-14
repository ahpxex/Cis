namespace Cis.Generators.OpenType;

/// <summary>
/// A glyph's bounds as fontTools 4.63 measures a charstring (<c>T2CharString.calcBounds</c>): its program run by
/// <c>T2OutlineExtractor</c> into a <c>BoundsPen</c>, which takes the start of each contour, the ends of lines and
/// curves, and a curve's extremes where its control points stick out; a seac accent draws its base and accent glyphs
/// (named through the Standard Encoding) moved by its offset.
/// </summary>
/// <remarks>
/// Only programs are measured; a charstring given as bytecode, or one using the arithmetic operators fontTools does not
/// run, can only be in a font whose bounds aren't recalculated.
/// </remarks>
internal sealed class CffBounds
{
    private readonly CffTable _table;
    private (double XMin, double YMin, double XMax, double YMax)? _bounds;
    private (double X, double Y)? _start;
    private (double X, double Y)? _penPoint;

    private CffBounds(CffTable table) => _table = table;

    public static (double XMin, double YMin, double XMax, double YMax)? Of(CffTable table, string glyph)
    {
        var bounds = new CffBounds(table);
        bounds.Draw(glyph, 0, 0);
        return bounds._bounds;
    }

    private void Draw(string glyph, double dx, double dy)
    {
        var id = _table.GlyphOrder.ToList().IndexOf(glyph);
        if (id < 0) throw new GeneratorException($"no glyph '{glyph}' to draw");
        new Extractor(this, _table, _table.PrivateOf(id), dx, dy).Run(_table.CharStrings[id]);
    }

    private void MoveTo((double X, double Y) point)
    {
        _start = point;
        AddStart();
        _penPoint = point;
    }

    private void AddStart()
    {
        if (_start is not { } start) return;
        _bounds = Update(_bounds, start);
        _start = null;
    }

    private void LineTo((double X, double Y) point)
    {
        AddStart();
        _bounds = Update(_bounds, point);
        _penPoint = point;
    }

    private void CurveTo((double X, double Y) c1, (double X, double Y) c2, (double X, double Y) point)
    {
        AddStart();
        var bounds = Update(_bounds, point);
        if (!Inside(c1, bounds) || !Inside(c2, bounds))
            bounds = Union(bounds, CubicBounds(_penPoint!.Value, c1, c2, point));
        _bounds = bounds;
        _penPoint = point;
    }

    private void ClosePath() => _penPoint = null;

    private static (double, double, double, double) Update((double XMin, double YMin, double XMax, double YMax)? bounds, (double X, double Y) p) =>
        bounds is { } b ? (Math.Min(b.XMin, p.X), Math.Min(b.YMin, p.Y), Math.Max(b.XMax, p.X), Math.Max(b.YMax, p.Y)) : (p.X, p.Y, p.X, p.Y);

    private static bool Inside((double X, double Y) p, (double XMin, double YMin, double XMax, double YMax) b) =>
        b.XMin <= p.X && p.X <= b.XMax && b.YMin <= p.Y && p.Y <= b.YMax;

    private static (double, double, double, double) Union((double XMin, double YMin, double XMax, double YMax) a, (double XMin, double YMin, double XMax, double YMax) b) =>
        (Math.Min(a.XMin, b.XMin), Math.Min(a.YMin, b.YMin), Math.Max(a.XMax, b.XMax), Math.Max(a.YMax, b.YMax));

    /// <summary>A cubic's bounds through its ends and the points where its derivative is zero (<c>calcCubicBounds</c>).</summary>
    private static (double, double, double, double) CubicBounds((double X, double Y) p1, (double X, double Y) p2, (double X, double Y) p3, (double X, double Y) p4)
    {
        var cx = (p2.X - p1.X) * 3.0;
        var cy = (p2.Y - p1.Y) * 3.0;
        var bx = (p3.X - p2.X) * 3.0 - cx;
        var by = (p3.Y - p2.Y) * 3.0 - cy;
        var ax = p4.X - p1.X - cx - bx;
        var ay = p4.Y - p1.Y - cy - by;
        var roots = SolveQuadratic(ax * 3.0, bx * 2.0, cx).Where(t => t is >= 0 and < 1)
            .Concat(SolveQuadratic(ay * 3.0, by * 2.0, cy).Where(t => t is >= 0 and < 1));
        var points = roots.Select(t => (X: ax * t * t * t + bx * t * t + cx * t + p1.X, Y: ay * t * t * t + by * t * t + cy * t + p1.Y))
            .Append(p1).Append(p4).ToList();
        return (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    private static List<double> SolveQuadratic(double a, double b, double c)
    {
        const double Epsilon = 1e-10;
        if (Math.Abs(a) < Epsilon) return Math.Abs(b) < Epsilon ? [] : [-c / b];
        var discriminant = b * b - 4.0 * a * c;
        if (discriminant < 0) return [];
        var root = Math.Sqrt(discriminant);
        return [(-b + root) / 2.0 / a, (-b - root) / 2.0 / a];
    }

    /// <summary>fontTools' <c>T2OutlineExtractor</c>, for the operators that draw.</summary>
    private sealed class Extractor(CffBounds pen, CffTable table, CffPrivate privateDict, double dx, double dy)
    {
        private readonly List<double> _stack = [];
        private int _hintCount;
        private int _hintMaskBytes;
        private bool _gotWidth;
        private (double X, double Y) _current;
        private bool _sawMoveTo;
        private int _level;

        public void Run(CffCharString charString)
        {
            _level++;
            Execute(charString);
            _level--;
            if (_level == 0) EndPath();
        }

        private void Execute(CffCharString charString)
        {
            var program = charString.Program ?? throw new GeneratorException("a charstring given as bytecode can't be measured");
            for (var i = 0; i < program.Count; i++)
            {
                switch (program[i])
                {
                    case int value:
                        _stack.Add(value);
                        break;
                    case double value:
                        _stack.Add(value);
                        break;
                    case string op:
                        if (op is "hintmask" or "cntrmask")
                        {
                            if (_hintMaskBytes == 0)
                            {
                                CountHints();
                                _hintMaskBytes = (_hintCount + 7) / 8;
                            }
                            if (((byte[])program[++i]).Length != _hintMaskBytes) throw new GeneratorException("a hint mask of the wrong length");
                        }
                        else
                        {
                            Operator(op);
                        }
                        break;
                    default:
                        throw new GeneratorException($"unsupported charstring token: {program[i]}");
                }
            }
        }

        private List<double> PopAll()
        {
            var all = _stack.ToList();
            _stack.Clear();
            return all;
        }

        private List<double> PopAllWidth(int evenOdd = 0)
        {
            var args = PopAll();
            if (!_gotWidth)
            {
                if ((evenOdd ^ (args.Count % 2)) != 0) args.RemoveAt(0);
                _gotWidth = true;
            }
            return args;
        }

        private void CountHints() => _hintCount += PopAllWidth().Count / 2;

        private (double X, double Y) Next(double x, double y)
        {
            _current = (_current.X + x, _current.Y + y);
            return (_current.X + dx, _current.Y + dy);
        }

        private void RMoveTo(double x, double y)
        {
            pen.MoveTo(Next(x, y));
            _sawMoveTo = true;
        }

        private void RLineTo(double x, double y)
        {
            if (!_sawMoveTo) RMoveTo(0, 0);
            pen.LineTo(Next(x, y));
        }

        private void RCurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            if (!_sawMoveTo) RMoveTo(0, 0);
            pen.CurveTo(Next(x1, y1), Next(x2, y2), Next(x3, y3));
        }

        private void EndPath()
        {
            if (!_sawMoveTo) return;
            pen.ClosePath();
            _sawMoveTo = false;
        }

        private void Operator(string op)
        {
            switch (op)
            {
                case "hstem" or "vstem" or "hstemhm" or "vstemhm":
                    CountHints();
                    break;
                case "rmoveto":
                    {
                        EndPath();
                        var a = PopAllWidth();
                        RMoveTo(a[0], a[1]);
                        break;
                    }
                case "hmoveto":
                    EndPath();
                    RMoveTo(PopAllWidth(1)[0], 0);
                    break;
                case "vmoveto":
                    EndPath();
                    RMoveTo(0, PopAllWidth(1)[0]);
                    break;
                case "endchar":
                    {
                        EndPath();
                        var a = PopAllWidth();
                        if (a.Count > 0)
                        {
                            var (adx, ady) = (a[0], a[1]);
                            var baseGlyph = CffStandard.Strings[CffStandard.StandardEncoding[(int)a[2]]];
                            var accent = CffStandard.Strings[CffStandard.StandardEncoding[(int)a[3]]];
                            pen.Draw(baseGlyph, dx, dy);
                            pen.Draw(accent, dx + adx, dy + ady);
                        }
                        break;
                    }
                case "rlineto":
                    {
                        var a = PopAll();
                        for (var i = 0; i < a.Count; i += 2) RLineTo(a[i], a[i + 1]);
                        break;
                    }
                case "hlineto" or "vlineto":
                    {
                        var horizontal = op == "hlineto";
                        foreach (var v in PopAll())
                        {
                            if (horizontal) RLineTo(v, 0);
                            else RLineTo(0, v);
                            horizontal = !horizontal;
                        }
                        break;
                    }
                case "rrcurveto":
                    {
                        var a = PopAll();
                        for (var i = 0; i < a.Count; i += 6) RCurveTo(a[i], a[i + 1], a[i + 2], a[i + 3], a[i + 4], a[i + 5]);
                        break;
                    }
                case "rcurveline":
                    {
                        var a = PopAll();
                        for (var i = 0; i < a.Count - 2; i += 6) RCurveTo(a[i], a[i + 1], a[i + 2], a[i + 3], a[i + 4], a[i + 5]);
                        RLineTo(a[^2], a[^1]);
                        break;
                    }
                case "rlinecurve":
                    {
                        var a = PopAll();
                        for (var i = 0; i < a.Count - 6; i += 2) RLineTo(a[i], a[i + 1]);
                        RCurveTo(a[^6], a[^5], a[^4], a[^3], a[^2], a[^1]);
                        break;
                    }
                case "vvcurveto":
                    {
                        var a = PopAll();
                        var dx1 = 0.0;
                        if (a.Count % 2 == 1)
                        {
                            dx1 = a[0];
                            a.RemoveAt(0);
                        }
                        for (var i = 0; i < a.Count; i += 4)
                        {
                            RCurveTo(dx1, a[i], a[i + 1], a[i + 2], 0, a[i + 3]);
                            dx1 = 0;
                        }
                        break;
                    }
                case "hhcurveto":
                    {
                        var a = PopAll();
                        var dy1 = 0.0;
                        if (a.Count % 2 == 1)
                        {
                            dy1 = a[0];
                            a.RemoveAt(0);
                        }
                        for (var i = 0; i < a.Count; i += 4)
                        {
                            RCurveTo(a[i], dy1, a[i + 1], a[i + 2], a[i + 3], 0);
                            dy1 = 0;
                        }
                        break;
                    }
                case "vhcurveto" or "hvcurveto":
                    {
                        var a = PopAll();
                        var vertical = op == "vhcurveto";
                        while (a.Count > 0)
                        {
                            a = vertical ? VCurveTo(a) : HCurveTo(a);
                            vertical = !vertical;
                        }
                        break;
                    }
                case "hflex":
                    {
                        var a = PopAll();
                        RCurveTo(a[0], 0, a[1], a[2], a[3], 0);
                        RCurveTo(a[4], 0, a[5], -a[2], a[6], 0);
                        break;
                    }
                case "flex":
                    {
                        var a = PopAll();
                        RCurveTo(a[0], a[1], a[2], a[3], a[4], a[5]);
                        RCurveTo(a[6], a[7], a[8], a[9], a[10], a[11]);
                        break;
                    }
                case "hflex1":
                    {
                        var a = PopAll();
                        var dy6 = -(a[1] + a[3] + 0 + 0 + a[7]);
                        RCurveTo(a[0], a[1], a[2], a[3], a[4], 0);
                        RCurveTo(a[5], 0, a[6], a[7], a[8], dy6);
                        break;
                    }
                case "flex1":
                    {
                        var a = PopAll();
                        var sx = a[0] + a[2] + a[4] + a[6] + a[8];
                        var sy = a[1] + a[3] + a[5] + a[7] + a[9];
                        var (dx6, dy6) = Math.Abs(sx) > Math.Abs(sy) ? (a[10], -sy) : (-sx, a[10]);
                        RCurveTo(a[0], a[1], a[2], a[3], a[4], a[5]);
                        RCurveTo(a[6], a[7], a[8], a[9], dx6, dy6);
                        break;
                    }
                case "div":
                    {
                        var b = _stack[^1];
                        var a = _stack[^2];
                        _stack.RemoveRange(_stack.Count - 2, 2);
                        _stack.Add(a / b);
                        break;
                    }
                case "callsubr" or "callgsubr":
                    {
                        var subrs = op == "callsubr" ? privateDict.Subrs ?? [] : table.GlobalSubrs;
                        var bias = subrs.Count < 1240 ? 107 : subrs.Count < 33900 ? 1131 : 32768;
                        var index = (int)_stack[^1] + bias;
                        _stack.RemoveAt(_stack.Count - 1);
                        _level++;
                        Execute(subrs[index]);
                        _level--;
                        break;
                    }
                case "return" or "ignore":
                    break;
                default:
                    throw new GeneratorException($"fontTools does not draw through '{op}', so the font's bounds can't be measured");
            }
        }

        private List<double> VCurveTo(List<double> a)
        {
            var dyc = a.Count == 5 ? a[4] : 0;
            RCurveTo(0, a[0], a[1], a[2], a[3], dyc);
            return a.Count == 5 ? [] : a[4..];
        }

        private List<double> HCurveTo(List<double> a)
        {
            var dxc = a.Count == 5 ? a[4] : 0;
            RCurveTo(a[0], 0, a[1], a[2], dxc, a[3]);
            return a.Count == 5 ? [] : a[4..];
        }
    }
}
