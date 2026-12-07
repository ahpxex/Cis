using System.Globalization;

namespace Cis.Text;

/// <summary>
/// The <c>CFF </c> and <c>CFF2</c> tables: PostScript (Type 2 charstring) outlines, name-keyed or CID-keyed, with
/// CFF2 blending for variable fonts.
/// </summary>
internal sealed class CffOutlines
{
    /// <summary>Subroutine nesting the specification allows.</summary>
    internal const int MaxSubroutineDepth = 10;

    /// <summary>
    /// Operators one glyph may execute. Real glyphs use a few hundred; the budget stops charstrings that loop
    /// through subroutines from taking unbounded time.
    /// </summary>
    private const int MaxOperations = 100_000;

    private readonly bool _cff2;
    private readonly CffIndex _charStrings;
    private readonly CffIndex _globalSubrs;
    private readonly CffIndex[] _localSubrs;
    private readonly int[] _defaultVsIndex;
    private readonly FontBytes _fdSelect;
    private readonly int _fdSelectFormat;
    private readonly ItemVariationStore? _store;
    private readonly FontBytes _charset;
    private readonly int _charsetFormat;
    private readonly int _glyphCount;
    /// <summary>The font matrix scaled to font units, or null for the usual 1/unitsPerEm scale.</summary>
    private readonly float[]? _matrix;

    private CffOutlines(bool cff2, CffIndex charStrings, CffIndex globalSubrs, CffIndex[] localSubrs, int[] defaultVsIndex, FontBytes fdSelect, int fdSelectFormat,
        ItemVariationStore? store, FontBytes charset, int charsetFormat, int glyphCount, float[]? matrix)
    {
        _cff2 = cff2;
        _charStrings = charStrings;
        _globalSubrs = globalSubrs;
        _localSubrs = localSubrs;
        _defaultVsIndex = defaultVsIndex;
        _fdSelect = fdSelect;
        _fdSelectFormat = fdSelectFormat;
        _store = store;
        _charset = charset;
        _charsetFormat = charsetFormat;
        _glyphCount = glyphCount;
        _matrix = matrix;
    }

    public static CffOutlines ReadCff(FontBytes cff, int glyphCount, int unitsPerEm)
    {
        if (cff.U8(0) != 1) InvalidFontException.Throw("The CFF table has an unknown version.");
        var names = CffIndex.Read(cff, cff.U8(2), cff2: false);
        var topDicts = CffIndex.Read(cff, names.End, cff2: false);
        var strings = CffIndex.Read(cff, topDicts.End, cff2: false);
        var globalSubrs = CffIndex.Read(cff, strings.End, cff2: false);
        if (topDicts.Count < 1) InvalidFontException.Throw("The CFF table has no font.");
        var top = Dict.Parse(topDicts[0], cff2: false);

        if (top.Number(Op.CharstringType, 2) != 2) InvalidFontException.Throw("The CFF font uses Type 1 charstrings.");
        var charStrings = CffIndex.Read(cff, top.Offset(Op.CharStrings), cff2: false);
        if (charStrings.Count < glyphCount) InvalidFontException.Throw("The CFF font has fewer charstrings than glyphs.");

        CffIndex[] localSubrs;
        FontBytes fdSelect = default;
        var fdSelectFormat = -1;
        if (top.Has(Op.Ros))
        {
            var fdArray = CffIndex.Read(cff, top.Offset(Op.FdArray), cff2: false);
            if (fdArray.Count == 0) InvalidFontException.Throw("The CID-keyed CFF font has no font dicts.");
            localSubrs = new CffIndex[fdArray.Count];
            var privates = new Dictionary<(double, double), (CffIndex, int)>();
            for (var i = 0; i < fdArray.Count; i++) localSubrs[i] = ReadPrivate(cff, Dict.Parse(fdArray[i], cff2: false), cff2: false, null, privates, out _);
            (fdSelect, fdSelectFormat) = ReadFdSelect(cff, top.Offset(Op.FdSelect), glyphCount, fdArray.Count, cff2: false);
        }
        else
        {
            localSubrs = [ReadPrivate(cff, top, cff2: false, null, new(), out _)];
        }

        // seac accents name their glyphs by standard-encoding code, which the charset maps back to glyphs.
        FontBytes charset = default;
        int charsetFormat;
        var charsetOffset = top.Number(Op.Charset, 0);
        if (charsetOffset > 2)
        {
            charset = cff.Slice((long)charsetOffset);
            charsetFormat = charset.U8(0);
        }
        else
        {
            charsetFormat = -(int)charsetOffset - 1;
        }

        return new CffOutlines(false, charStrings, globalSubrs, localSubrs, new int[localSubrs.Length], fdSelect, fdSelectFormat, null, charset, charsetFormat,
            glyphCount, ReadMatrix(top, unitsPerEm));
    }

    public static CffOutlines ReadCff2(FontBytes cff2, int glyphCount, int axisCount, int unitsPerEm)
    {
        if (cff2.U8(0) != 2) InvalidFontException.Throw("The CFF2 table has an unknown version.");
        long headerSize = cff2.U8(2);
        var topLength = cff2.U16(3);
        var top = Dict.Parse(cff2.Slice(headerSize, topLength), cff2: true);
        var globalSubrs = CffIndex.Read(cff2, headerSize + topLength, cff2: true);
        var charStrings = CffIndex.Read(cff2, top.Offset(Op.CharStrings), cff2: true);
        if (charStrings.Count < glyphCount) InvalidFontException.Throw("The CFF2 font has fewer charstrings than glyphs.");

        ItemVariationStore? store = null;
        if (top.Has(Op.VariationStore))
        {
            if (axisCount == 0) InvalidFontException.Throw("The CFF2 font has variation data but no axes.");
            var at = top.Offset(Op.VariationStore);
            var length = cff2.U16(at);
            store = new ItemVariationStore(cff2.Slice(at + 2, length), axisCount);
        }

        var fdArray = CffIndex.Read(cff2, top.Offset(Op.FdArray), cff2: true);
        if (fdArray.Count == 0) InvalidFontException.Throw("The CFF2 font has no font dicts.");
        var localSubrs = new CffIndex[fdArray.Count];
        var vsIndex = new int[fdArray.Count];
        var privates = new Dictionary<(double, double), (CffIndex, int)>();
        for (var i = 0; i < fdArray.Count; i++) localSubrs[i] = ReadPrivate(cff2, Dict.Parse(fdArray[i], cff2: true), cff2: true, store, privates, out vsIndex[i]);
        FontBytes fdSelect = default;
        var fdSelectFormat = -1;
        if (top.Has(Op.FdSelect)) (fdSelect, fdSelectFormat) = ReadFdSelect(cff2, top.Offset(Op.FdSelect), glyphCount, fdArray.Count, cff2: true);
        else if (fdArray.Count > 1) InvalidFontException.Throw("The CFF2 font has several font dicts but no FDSelect.");

        return new CffOutlines(true, charStrings, globalSubrs, localSubrs, vsIndex, fdSelect, fdSelectFormat, store, default, -1, glyphCount,
            ReadMatrix(top, unitsPerEm));
    }

    /// <param name="parsed">
    /// Private DICTs already read, by (size, offset): font dicts may all share one, which is then parsed once, so the
    /// work stays proportional to the table's size.
    /// </param>
    private static CffIndex ReadPrivate(FontBytes table, Dict fontDict, bool cff2, ItemVariationStore? store, Dictionary<(double, double), (CffIndex, int)> parsed, out int vsIndex)
    {
        vsIndex = 0;
        if (!fontDict.TryGetOperands(Op.Private, out var size, out var offset)) return default;
        if (parsed.TryGetValue((size, offset), out var known))
        {
            vsIndex = known.Item2;
            return known.Item1;
        }
        var privateDict = Dict.Parse(table.Slice((long)offset, (long)size), cff2, store);
        vsIndex = (int)privateDict.Number(Op.VsIndex, 0);
        // Subrs are relative to the private dict.
        var subrs = privateDict.Has(Op.Subrs) ? CffIndex.Read(table, (long)offset + privateDict.Offset(Op.Subrs), cff2) : default;
        parsed[(size, offset)] = (subrs, vsIndex);
        return subrs;
    }

    private static (FontBytes Data, int Format) ReadFdSelect(FontBytes table, long offset, int glyphCount, int fdCount, bool cff2)
    {
        var format = table.U8(offset);
        var data = table.Slice(offset);
        switch (format)
        {
            case 0:
                data.CheckArray(1, glyphCount, 1, "FDSelect");
                for (var g = 0; g < glyphCount; g++)
                {
                    if (data.U8(1 + g) >= fdCount) InvalidFontException.Throw("FDSelect refers to a font dict that does not exist.");
                }
                break;
            case 3 or 4 when format == 3 || cff2:
                var wide = format == 4;
                var ranges = wide ? data.U32(1) : data.U16(1);
                long header = wide ? 5 : 3, size = wide ? 6 : 3;
                if (ranges == 0) InvalidFontException.Throw("FDSelect has no ranges.");
                data.CheckArray(header, ranges, size, "FDSelect ranges");
                var sentinel = header + (ranges * size);
                _ = wide ? data.U32(sentinel) : data.U16(sentinel);
                long previous = -1;
                for (long r = 0; r < ranges; r++)
                {
                    var at = header + (r * size);
                    long first = wide ? data.U32(at) : data.U16(at);
                    var fd = wide ? data.U16(at + 4) : data.U8(at + 2);
                    if (first <= previous || (r == 0 && first != 0)) InvalidFontException.Throw("FDSelect ranges are out of order.");
                    if (fd >= fdCount) InvalidFontException.Throw("FDSelect refers to a font dict that does not exist.");
                    previous = first;
                }
                break;
            default:
                InvalidFontException.Throw($"FDSelect has an unknown format {format}.");
                break;
        }
        return (data, format);
    }

    private static float[]? ReadMatrix(Dict top, int unitsPerEm)
    {
        if (!top.TryGetMatrix(out var m)) return null;
        // Charstrings are in units of 1/unitsPerEm em when the matrix is the usual scale; otherwise map them.
        var scale = (double)unitsPerEm;
        var matrix = new float[6];
        for (var i = 0; i < 6; i++) matrix[i] = (float)(m[i] * scale);
        var identity = matrix[0] == 1 && matrix[1] == 0 && matrix[2] == 0 && matrix[3] == 1 && matrix[4] == 0 && matrix[5] == 0;
        if (identity || !Array.TrueForAll(matrix, float.IsFinite)) return null;
        return matrix;
    }

    private int FontDictOf(int glyph)
    {
        switch (_fdSelectFormat)
        {
            case 0:
                return _fdSelect.U8(1 + glyph);
            case 3 or 4:
                var wide = _fdSelectFormat == 4;
                var ranges = wide ? _fdSelect.U32(1) : _fdSelect.U16(1);
                long header = wide ? 5 : 3, size = wide ? 6 : 3;
                var (lo, hi) = (0L, (long)ranges - 1);
                // The last range whose first glyph is at or before the glyph.
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) >> 1;
                    var first = wide ? _fdSelect.U32(header + (mid * size)) : _fdSelect.U16(header + (mid * size));
                    if (first <= glyph) lo = mid;
                    else hi = mid - 1;
                }
                var at = header + (lo * size);
                return wide ? _fdSelect.U16(at + 4) : _fdSelect.U8(at + 2);
            default:
                return 0;
        }
    }

    /// <summary>The CFF2 variation store, or null.</summary>
    public ItemVariationStore? Store => _store;

    /// <summary>
    /// Decodes a glyph's charstring into path commands; a CFF2 glyph blends with <paramref name="scalars"/> (the
    /// store's region scalars at the instance; empty at the default instance).
    /// </summary>
    public void Decode(int glyph, GlyphPoints points, ReadOnlySpan<float> scalars)
    {
        if (glyph >= _glyphCount) InvalidFontException.Throw($"Glyph {glyph} does not exist.");
        Span<float> stack = stackalloc float[Interpreter.Cff2StackLimit];
        Span<float> transient = stackalloc float[Interpreter.TransientSize];
        var interpreter = new Interpreter(this, points, scalars, stack, transient);
        interpreter.Run(glyph, 0, 0, allowSeac: true);
        if (_matrix is { } m)
        {
            var xs = points.X;
            var ys = points.Y;
            for (var i = 0; i < xs.Length; i++) (xs[i], ys[i]) = ((m[0] * xs[i]) + (m[2] * ys[i]) + m[4], (m[1] * xs[i]) + (m[3] * ys[i]) + m[5]);
        }
    }

    /// <summary>The glyph with standard-encoding code <paramref name="code"/>, for seac accents.</summary>
    private int GlyphOfStandardCode(int code)
    {
        var sid = code is >= 0 and < 256 ? StandardEncoding[code] : 0;
        if (sid == 0) InvalidFontException.Throw("A seac accent names a character outside the standard encoding.");
        if (_charsetFormat == -1)
        {
            // Predefined ISOAdobe charset: glyph i has SID i.
            if (sid < _glyphCount) return sid;
        }
        else if (_charsetFormat is 0 or 1 or 2)
        {
            if (_charsetFormat == 0)
            {
                for (var g = 1; g < _glyphCount; g++)
                {
                    if (_charset.U16(1 + (2L * (g - 1))) == sid) return g;
                }
            }
            else
            {
                long at = 1;
                var glyph = 1;
                while (glyph < _glyphCount)
                {
                    int first = _charset.U16(at);
                    var left = _charsetFormat == 1 ? _charset.U8(at + 2) : _charset.U16(at + 2);
                    at += _charsetFormat == 1 ? 3 : 4;
                    if (sid >= first && sid <= first + left) return glyph + (sid - first);
                    glyph += left + 1;
                }
            }
        }
        InvalidFontException.Throw("A seac accent names a glyph the font does not have.");
        return 0;
    }

    /// <summary>The SID of each standard-encoding code (0 where the code is unassigned).</summary>
    private static ReadOnlySpan<byte> StandardEncoding =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
        33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64,
        65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 96, 97, 98, 99, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 0, 111, 112, 113, 114, 0, 115, 116, 117, 118, 119, 120, 121, 122, 0, 123,
        0, 124, 125, 126, 127, 128, 129, 130, 131, 0, 132, 133, 0, 134, 135, 136, 137, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 138, 0, 139, 0, 0, 0, 0, 140, 141, 142, 143, 0, 0, 0, 0, 0, 144, 0, 0, 0, 145, 0, 0, 146, 147, 148, 149, 0, 0, 0, 0,
    ];

    /// <summary>A Type 2 charstring interpreter writing path commands into <see cref="GlyphPoints"/>.</summary>
    private ref struct Interpreter
    {
        public const int Cff2StackLimit = 513;
        public const int TransientSize = 32;
        private const int Cff1StackLimit = 48;

        private readonly CffOutlines _font;
        private readonly GlyphPoints _points;
        private readonly ReadOnlySpan<float> _scalars;
        private readonly int _stackLimit;
        private readonly Span<float> _stack;
        private readonly Span<float> _transient;
        private int _top;
        private int _stems;
        private int _operations;
        private int _vsIndex;
        private bool _widthDone;
        private bool _open;
        private bool _ended;
        private float _x;
        private float _y;
        private CffIndex _localSubrs;

        public Interpreter(CffOutlines font, GlyphPoints points, ReadOnlySpan<float> scalars, Span<float> stack, Span<float> transient)
        {
            _font = font;
            _points = points;
            _scalars = scalars;
            _stackLimit = font._cff2 ? Cff2StackLimit : Cff1StackLimit;
            _stack = stack;
            _transient = transient;
        }

        public void Run(int glyph, float offsetX, float offsetY, bool allowSeac)
        {
            var fd = _font.FontDictOf(glyph);
            _localSubrs = _font._localSubrs[fd];
            _vsIndex = _font._defaultVsIndex[fd];
            (_x, _y) = (offsetX, offsetY);
            (_top, _stems, _widthDone, _open, _ended) = (0, 0, false, false, false);
            Execute(_font._charStrings[glyph], 0, allowSeac, offsetX, offsetY);
            // CFF2 charstrings have no endchar: the data simply ends.
            if (!_ended) EndPath();
        }

        private void Execute(FontBytes code, int depth, bool allowSeac, float offsetX, float offsetY)
        {
            long at = 0;
            while (at < code.Length && !_ended)
            {
                if (++_operations > MaxOperations) InvalidFontException.Throw("A charstring runs too long.");
                int b0 = code.U8(at++);
                if (b0 >= 32 || b0 == 28 || b0 == 255)
                {
                    Push(ReadNumber(code, b0, ref at));
                    continue;
                }
                switch (b0)
                {
                    case 1 or 3 or 18 or 23: // hstem, vstem, hstemhm, vstemhm
                        TakeWidth(_top % 2 != 0);
                        _stems += _top / 2;
                        _top = 0;
                        break;
                    case 19 or 20: // hintmask, cntrmask: a pending vstem list may precede them.
                        TakeWidth(_top % 2 != 0);
                        _stems += _top / 2;
                        _top = 0;
                        at += (_stems + 7) / 8;
                        break;
                    case 21: // rmoveto
                        TakeWidth(_top > 2);
                        Need(2);
                        MoveTo(_x + Arg(0), _y + Arg(1));
                        _top = 0;
                        break;
                    case 22: // hmoveto
                        TakeWidth(_top > 1);
                        Need(1);
                        MoveTo(_x + Arg(0), _y);
                        _top = 0;
                        break;
                    case 4: // vmoveto
                        TakeWidth(_top > 1);
                        Need(1);
                        MoveTo(_x, _y + Arg(0));
                        _top = 0;
                        break;
                    case 5: // rlineto
                        for (var i = 0; i + 1 < _top; i += 2) LineTo(_x + Arg(i), _y + Arg(i + 1));
                        _top = 0;
                        break;
                    case 6 or 7: // hlineto, vlineto: alternating directions
                        {
                            var horizontal = b0 == 6;
                            for (var i = 0; i < _top; i++, horizontal = !horizontal)
                            {
                                if (horizontal) LineTo(_x + Arg(i), _y);
                                else LineTo(_x, _y + Arg(i));
                            }
                            _top = 0;
                            break;
                        }
                    case 8: // rrcurveto
                        for (var i = 0; i + 5 < _top; i += 6) CurveRelative(Arg(i), Arg(i + 1), Arg(i + 2), Arg(i + 3), Arg(i + 4), Arg(i + 5));
                        _top = 0;
                        break;
                    case 24: // rcurveline
                        {
                            var i = 0;
                            for (; i + 7 < _top; i += 6) CurveRelative(Arg(i), Arg(i + 1), Arg(i + 2), Arg(i + 3), Arg(i + 4), Arg(i + 5));
                            if (i + 1 < _top) LineTo(_x + Arg(i), _y + Arg(i + 1));
                            _top = 0;
                            break;
                        }
                    case 25: // rlinecurve
                        {
                            var i = 0;
                            for (; i + 7 < _top; i += 2) LineTo(_x + Arg(i), _y + Arg(i + 1));
                            if (i + 5 < _top) CurveRelative(Arg(i), Arg(i + 1), Arg(i + 2), Arg(i + 3), Arg(i + 4), Arg(i + 5));
                            _top = 0;
                            break;
                        }
                    case 26: // vvcurveto: dx1? {dya dxb dyb dyc}+
                        {
                            var i = 0;
                            var dx1 = 0f;
                            if (_top % 4 == 1) dx1 = Arg(i++);
                            for (; i + 3 < _top; i += 4, dx1 = 0) CurveRelative(dx1, Arg(i), Arg(i + 1), Arg(i + 2), 0, Arg(i + 3));
                            _top = 0;
                            break;
                        }
                    case 27: // hhcurveto: dy1? {dxa dxb dyb dxc}+
                        {
                            var i = 0;
                            var dy1 = 0f;
                            if (_top % 4 == 1) dy1 = Arg(i++);
                            for (; i + 3 < _top; i += 4, dy1 = 0) CurveRelative(Arg(i), dy1, Arg(i + 1), Arg(i + 2), Arg(i + 3), 0);
                            _top = 0;
                            break;
                        }
                    case 30 or 31: // vhcurveto, hvcurveto: alternating, with an optional last delta
                        AlternatingCurves(horizontal: b0 == 31);
                        _top = 0;
                        break;
                    case 10: // callsubr
                        CallSubroutine(_localSubrs, depth, allowSeac, offsetX, offsetY);
                        break;
                    case 29: // callgsubr
                        CallSubroutine(_font._globalSubrs, depth, allowSeac, offsetX, offsetY);
                        break;
                    case 11: // return
                        if (_font._cff2) InvalidFontException.Throw("A CFF2 charstring uses return.");
                        return;
                    case 14: // endchar
                        if (_font._cff2) InvalidFontException.Throw("A CFF2 charstring uses endchar.");
                        EndChar(allowSeac, offsetX, offsetY);
                        return;
                    case 15: // vsindex (CFF2)
                        if (!_font._cff2) InvalidFontException.Throw("A CFF charstring uses vsindex.");
                        Need(1);
                        _vsIndex = (int)Arg(_top - 1);
                        _top = 0;
                        break;
                    case 16: // blend (CFF2)
                        if (!_font._cff2) InvalidFontException.Throw("A CFF charstring uses blend.");
                        Blend();
                        break;
                    case 12:
                        Escape(code.U8(at++));
                        break;
                    default:
                        InvalidFontException.Throw($"A charstring uses the reserved operator {b0}.");
                        break;
                }
            }
        }

        private void CallSubroutine(CffIndex subrs, int depth, bool allowSeac, float offsetX, float offsetY)
        {
            Need(1);
            var bias = subrs.Count < 1240 ? 107 : subrs.Count < 33900 ? 1131 : 32768;
            var index = (int)_stack[--_top] + bias;
            if (index < 0 || index >= subrs.Count) InvalidFontException.Throw("A charstring calls a subroutine that does not exist.");
            if (depth + 1 > MaxSubroutineDepth) InvalidFontException.Throw("Charstring subroutines nest too deep.");
            Execute(subrs[index], depth + 1, allowSeac, offsetX, offsetY);
        }

        private void EndChar(bool allowSeac, float offsetX, float offsetY)
        {
            TakeWidth(_top is 1 or 5);
            if (_top >= 4)
            {
                // seac: a base character with an accent at (adx, ady), both named by standard-encoding codes.
                if (!allowSeac) InvalidFontException.Throw("A seac accent is itself a seac composite.");
                var (adx, ady, baseCode, accentCode) = (Arg(_top - 4), Arg(_top - 3), (int)Arg(_top - 2), (int)Arg(_top - 1));
                EndPath();
                var baseGlyph = _font.GlyphOfStandardCode(baseCode);
                var accentGlyph = _font.GlyphOfStandardCode(accentCode);
                var operations = _operations;
                var nested = new Interpreter(_font, _points, _scalars, _stack, _transient) { _operations = operations };
                nested.Run(baseGlyph, offsetX, offsetY, allowSeac: false);
                nested.Run(accentGlyph, offsetX + adx, offsetY + ady, allowSeac: false);
                _operations = nested._operations;
            }
            else
            {
                EndPath();
            }
            _top = 0;
            _ended = true;
        }

        private void Escape(int op)
        {
            switch (op)
            {
                case 34: // hflex: dx1 dx2 dy2 dx3 dx4 dx5 dx6
                    {
                        Need(7);
                        var y0 = _y;
                        CurveRelative(Arg(0), 0, Arg(1), Arg(2), Arg(3), 0);
                        CurveRelative(Arg(4), 0, Arg(5), y0 - _y, Arg(6), 0);
                        break;
                    }
                case 35: // flex: two full curves, then a flex depth
                    Need(13);
                    CurveRelative(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                    CurveRelative(Arg(6), Arg(7), Arg(8), Arg(9), Arg(10), Arg(11));
                    break;
                case 36: // hflex1: dx1 dy1 dx2 dy2 dx3 dx4 dx5 dy5 dx6
                    {
                        Need(9);
                        var y0 = _y;
                        CurveRelative(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), 0);
                        CurveRelative(Arg(5), 0, Arg(6), Arg(7), Arg(8), y0 - (_y + Arg(7)));
                        break;
                    }
                case 37: // flex1: five deltas, then the last coordinate along the dominant axis
                    {
                        Need(11);
                        var (x0, y0) = (_x, _y);
                        float dx = 0, dy = 0;
                        for (var i = 0; i < 10; i += 2)
                        {
                            dx += Arg(i);
                            dy += Arg(i + 1);
                        }
                        CurveRelative(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                        var (c1x, c1y) = (_x + Arg(6), _y + Arg(7));
                        var (c2x, c2y) = (c1x + Arg(8), c1y + Arg(9));
                        var (ex, ey) = MathF.Abs(dx) > MathF.Abs(dy) ? (c2x + Arg(10), y0) : (x0, c2y + Arg(10));
                        CurveTo(c1x, c1y, c2x, c2y, ex, ey);
                        break;
                    }
                default:
                    Arithmetic(op);
                    return;
            }
            _top = 0;
        }

        /// <summary>The deprecated Type 2 arithmetic and storage operators (CFF only).</summary>
        private void Arithmetic(int op)
        {
            if (_font._cff2) InvalidFontException.Throw($"A CFF2 charstring uses the escaped operator {op}.");
            switch (op)
            {
                case 3: // and
                    Need(2);
                    Replace2(Arg(_top - 2) != 0 && Arg(_top - 1) != 0 ? 1 : 0);
                    break;
                case 4: // or
                    Need(2);
                    Replace2(Arg(_top - 2) != 0 || Arg(_top - 1) != 0 ? 1 : 0);
                    break;
                case 5: // not
                    Need(1);
                    _stack[_top - 1] = _stack[_top - 1] == 0 ? 1 : 0;
                    break;
                case 9: // abs
                    Need(1);
                    _stack[_top - 1] = MathF.Abs(_stack[_top - 1]);
                    break;
                case 10: // add
                    Need(2);
                    Replace2(Arg(_top - 2) + Arg(_top - 1));
                    break;
                case 11: // sub
                    Need(2);
                    Replace2(Arg(_top - 2) - Arg(_top - 1));
                    break;
                case 12: // div
                    Need(2);
                    Replace2(Arg(_top - 1) == 0 ? 0 : Arg(_top - 2) / Arg(_top - 1));
                    break;
                case 14: // neg
                    Need(1);
                    _stack[_top - 1] = -_stack[_top - 1];
                    break;
                case 15: // eq
                    Need(2);
                    Replace2(Arg(_top - 2) == Arg(_top - 1) ? 1 : 0);
                    break;
                case 18: // drop
                    Need(1);
                    _top--;
                    break;
                case 20: // put: value index
                    {
                        Need(2);
                        var index = (int)Arg(_top - 1);
                        if (index is < 0 or >= 32) InvalidFontException.Throw("A charstring stores outside the transient array.");
                        _transient[index] = Arg(_top - 2);
                        _top -= 2;
                        break;
                    }
                case 21: // get: index
                    {
                        Need(1);
                        var index = (int)Arg(_top - 1);
                        if (index is < 0 or >= 32) InvalidFontException.Throw("A charstring reads outside the transient array.");
                        _stack[_top - 1] = _transient[index];
                        break;
                    }
                case 22: // ifelse: s1 s2 v1 v2 → v1 <= v2 ? s1 : s2
                    Need(4);
                    _stack[_top - 4] = Arg(_top - 2) <= Arg(_top - 1) ? Arg(_top - 4) : Arg(_top - 3);
                    _top -= 3;
                    break;
                case 23: // random: deterministic, so a glyph always draws the same
                    Push(0.5f);
                    break;
                case 24: // mul
                    Need(2);
                    Replace2(Arg(_top - 2) * Arg(_top - 1));
                    break;
                case 26: // sqrt
                    Need(1);
                    _stack[_top - 1] = MathF.Sqrt(MathF.Max(0, _stack[_top - 1]));
                    break;
                case 27: // dup
                    Need(1);
                    Push(Arg(_top - 1));
                    break;
                case 28: // exch
                    Need(2);
                    (_stack[_top - 1], _stack[_top - 2]) = (_stack[_top - 2], _stack[_top - 1]);
                    break;
                case 29: // index
                    {
                        Need(1);
                        var i = (int)Arg(_top - 1);
                        if (i < 0) i = 0;
                        if (i >= _top - 1) InvalidFontException.Throw("A charstring indexes past the bottom of its stack.");
                        _stack[_top - 1] = _stack[_top - 2 - i];
                        break;
                    }
                case 30: // roll: n values by j positions
                    {
                        Need(2);
                        var j = (int)Arg(_top - 1);
                        var n = (int)Arg(_top - 2);
                        _top -= 2;
                        if (n < 0 || n > _top) InvalidFontException.Throw("A charstring rolls more values than its stack holds.");
                        if (n > 0)
                        {
                            var values = _stack.Slice(_top - n, n);
                            j %= n;
                            if (j < 0) j += n;
                            values.Reverse();
                            values[..j].Reverse();
                            values[j..].Reverse();
                        }
                        break;
                    }
                default:
                    InvalidFontException.Throw($"A charstring uses the reserved escaped operator {op}.");
                    break;
            }
        }

        private void Replace2(float value)
        {
            _stack[_top - 2] = value;
            _top--;
        }

        private void Blend()
        {
            Need(1);
            var n = (int)_stack[--_top];
            var store = _font._store ?? throw new InvalidFontException("A CFF2 charstring blends without variation data.");
            if (_vsIndex < 0 || _vsIndex >= store.DataCount) InvalidFontException.Throw("A CFF2 charstring selects variation data that does not exist.");
            var regions = store.RegionIndices(_vsIndex);
            if (n < 0 || (long)n * (regions.Length + 1) > _top) InvalidFontException.Throw("A blend takes more values than the stack holds.");
            var first = _top - (n * (regions.Length + 1));
            var deltas = first + n;
            if (_scalars.Length > 0)
            {
                for (var i = 0; i < n; i++)
                {
                    var value = _stack[first + i];
                    for (var r = 0; r < regions.Length; r++) value += _stack[deltas + (i * regions.Length) + r] * _scalars[regions[r]];
                    _stack[first + i] = value;
                }
            }
            _top = first + n;
        }

        private void AlternatingCurves(bool horizontal)
        {
            var i = 0;
            while (i + 3 < _top)
            {
                // The last curve may take one more value, its final delta along the other axis.
                var last = _top - i is 5;
                var extra = last ? Arg(i + 4) : 0;
                if (horizontal) CurveRelative(Arg(i), 0, Arg(i + 1), Arg(i + 2), extra, Arg(i + 3));
                else CurveRelative(0, Arg(i), Arg(i + 1), Arg(i + 2), Arg(i + 3), extra);
                i += last ? 5 : 4;
                horizontal = !horizontal;
            }
        }

        private void TakeWidth(bool present)
        {
            // CFF (not CFF2) puts an optional advance width before the first stack-clearing operator's arguments.
            if (_widthDone) return;
            _widthDone = true;
            if (!present || _font._cff2) return;
            _stack[1.._top].CopyTo(_stack);
            _top--;
        }

        private void Need(int count)
        {
            if (_top < count) InvalidFontException.Throw("A charstring operator has too few arguments.");
        }

        private readonly float Arg(int i) => i < _top ? _stack[i] : throw new InvalidFontException("A charstring operator has too few arguments.");

        private void Push(float value)
        {
            if (_top == _stackLimit) InvalidFontException.Throw("A charstring overflows its stack.");
            _stack[_top++] = value;
        }

        private static float ReadNumber(FontBytes code, int b0, ref long at)
        {
            if (b0 == 28)
            {
                var value = code.I16(at);
                at += 2;
                return value;
            }
            if (b0 == 255)
            {
                var value = code.Fixed(at);
                at += 4;
                return value;
            }
            if (b0 <= 246) return b0 - 139;
            var b1 = code.U8(at++);
            return b0 <= 250 ? ((b0 - 247) * 256) + b1 + 108 : -((b0 - 251) * 256) - b1 - 108;
        }

        private void MoveTo(float x, float y)
        {
            EndPath();
            (_x, _y) = (x, y);
            _points.Add(x, y, (byte)GlyphPoints.Command.MoveTo);
            _open = true;
        }

        private void LineTo(float x, float y)
        {
            if (!_open) MoveTo(_x, _y);
            (_x, _y) = (x, y);
            _points.Add(x, y, (byte)GlyphPoints.Command.LineTo);
        }

        private void CurveRelative(float dx1, float dy1, float dx2, float dy2, float dx3, float dy3)
        {
            var (c1x, c1y) = (_x + dx1, _y + dy1);
            var (c2x, c2y) = (c1x + dx2, c1y + dy2);
            CurveTo(c1x, c1y, c2x, c2y, c2x + dx3, c2y + dy3);
        }

        private void CurveTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            if (!_open) MoveTo(_x, _y);
            _points.Add(c1x, c1y, (byte)GlyphPoints.Command.CubicControl);
            _points.Add(c2x, c2y, (byte)GlyphPoints.Command.CubicControl);
            _points.Add(x, y, (byte)GlyphPoints.Command.CubicTo);
            (_x, _y) = (x, y);
        }

        private void EndPath()
        {
            if (!_open) return;
            _points.Add(_x, _y, (byte)GlyphPoints.Command.Close);
            _open = false;
        }
    }
}

/// <summary>A CFF INDEX: a counted list of byte strings (16-bit count in CFF, 32-bit in CFF2).</summary>
internal readonly struct CffIndex
{
    private readonly FontBytes _table;
    private readonly long _offsets;
    private readonly int _offSize;
    private readonly long _dataBase;

    private CffIndex(FontBytes table, int count, long offsets, int offSize, long dataBase, long end)
    {
        _table = table;
        Count = count;
        _offsets = offsets;
        _offSize = offSize;
        _dataBase = dataBase;
        End = end;
    }

    public int Count { get; }

    /// <summary>The offset just past the INDEX, where the next structure starts.</summary>
    public long End { get; }

    public static CffIndex Read(FontBytes table, long at, bool cff2)
    {
        var count = cff2 ? table.U32(at) : table.U16(at);
        var header = cff2 ? 4 : 2;
        if (count == 0) return new CffIndex(table, 0, 0, 0, 0, at + header);
        if (count > 0xFFFFFF) InvalidFontException.Throw("A CFF INDEX has too many entries.");
        var offSize = table.U8(at + header);
        if (offSize is < 1 or > 4) InvalidFontException.Throw("A CFF INDEX has an invalid offset size.");
        var offsets = at + header + 1;
        table.CheckArray(offsets, count + 1L, offSize, "CFF INDEX offsets");
        // Offsets are 1-based from the byte before the data.
        var dataBase = offsets + ((count + 1L) * offSize) - 1;
        var index = new CffIndex(table, (int)count, offsets, offSize, dataBase, 0);
        var last = index.Offset((int)count);
        if (index.Offset(0) != 1 || !table.Contains(dataBase, last)) InvalidFontException.Throw("A CFF INDEX's data runs past the end of its table.");
        return new CffIndex(table, (int)count, offsets, offSize, dataBase, dataBase + last);
    }

    public FontBytes this[int i]
    {
        get
        {
            if ((uint)i >= (uint)Count) InvalidFontException.Throw("A CFF INDEX entry does not exist.");
            var start = Offset(i);
            var end = Offset(i + 1);
            if (end < start) InvalidFontException.Throw("A CFF INDEX entry ends before it starts.");
            return _table.Slice(_dataBase + start, end - start);
        }
    }

    private long Offset(int i)
    {
        var at = _offsets + ((long)i * _offSize);
        long value = 0;
        for (var b = 0; b < _offSize; b++) value = (value << 8) | _table.U8(at + b);
        return value;
    }
}

/// <summary>The DICT operators this reader uses (escaped operators are 1200 + their second byte).</summary>
internal static class Op
{
    public const int Charset = 15;
    public const int CharStrings = 17;
    public const int Private = 18;
    public const int Subrs = 19;
    public const int VsIndex = 22;
    public const int Blend = 23;
    public const int VariationStore = 24;
    public const int CharstringType = 1206;
    public const int FontMatrix = 1207;
    public const int Ros = 1230;
    public const int FdArray = 1236;
    public const int FdSelect = 1237;
}

/// <summary>A parsed CFF DICT: operators with their operands.</summary>
internal sealed class Dict
{
    private const int MaxOperands = 513;

    private readonly Dictionary<int, double[]> _entries = new();

    /// <param name="store">The CFF2 variation store, which sizes the blends in a private DICT.</param>
    public static Dict Parse(FontBytes data, bool cff2, ItemVariationStore? store = null)
    {
        var dict = new Dict();
        var operands = new List<double>();
        var vsIndex = 0;
        long at = 0;
        while (at < data.Length)
        {
            int b0 = data.U8(at++);
            if (b0 <= 21 || (cff2 && b0 is 22 or 23 or 24))
            {
                var op = b0 == 12 ? 1200 + data.U8(at++) : b0;
                if (op == Op.Blend)
                {
                    // n defaults, then n deltas per region of the current vsindex, then n. Blended values are
                    // hints, which this reader does not use: keep the defaults in place of the blend.
                    if (operands.Count == 0) InvalidFontException.Throw("A DICT blend has no count.");
                    var n = operands[^1];
                    operands.RemoveAt(operands.Count - 1);
                    var regions = store?.RegionIndices(vsIndex).Length ?? 0;
                    var total = n * (regions + 1);
                    if (n < 0 || n != Math.Floor(n) || total > operands.Count) InvalidFontException.Throw("A DICT blend takes more values than it has.");
                    operands.RemoveRange(operands.Count - (int)total + (int)n, (int)total - (int)n);
                    continue;
                }
                if (op == Op.VsIndex && operands.Count > 0)
                {
                    var value = operands[^1];
                    if (value < 0 || value != Math.Floor(value) || (value > 0 && (store is null || value >= store.DataCount)))
                    {
                        InvalidFontException.Throw("A DICT selects variation data that does not exist.");
                    }
                    vsIndex = (int)value;
                }
                dict._entries[op] = [.. operands];
                operands.Clear();
                continue;
            }
            if (operands.Count == MaxOperands) InvalidFontException.Throw("A DICT has too many operands.");
            operands.Add(ReadOperand(data, b0, ref at));
        }
        return dict;
    }

    private static double ReadOperand(FontBytes data, int b0, ref long at)
    {
        switch (b0)
        {
            case 28:
                at += 2;
                return data.I16(at - 2);
            case 29:
                at += 4;
                return data.I32(at - 4);
            case 30:
                return ReadReal(data, ref at);
            case >= 32 and <= 246:
                return b0 - 139;
            case >= 247 and <= 250:
                return ((b0 - 247) * 256) + data.U8(at++) + 108;
            case >= 251 and <= 254:
                return -((b0 - 251) * 256) - data.U8(at++) - 108;
            default:
                InvalidFontException.Throw($"A DICT uses the reserved byte {b0}.");
                return 0;
        }
    }

    private static double ReadReal(FontBytes data, ref long at)
    {
        Span<char> text = stackalloc char[64];
        var length = 0;
        while (true)
        {
            var b = data.U8(at++);
            for (var shift = 4; shift >= 0; shift -= 4)
            {
                var nibble = (b >> shift) & 0xF;
                if (nibble == 0xF) return double.TryParse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
                ReadOnlySpan<char> piece = nibble switch
                {
                    <= 9 => [(char)('0' + nibble)],
                    0xA => ".",
                    0xB => "E",
                    0xC => "E-",
                    0xE => "-",
                    _ => throw new InvalidFontException("A DICT real number uses a reserved nibble."),
                };
                if (length + piece.Length > text.Length) InvalidFontException.Throw("A DICT real number is too long.");
                piece.CopyTo(text[length..]);
                length += piece.Length;
            }
        }
    }

    public bool Has(int op) => _entries.ContainsKey(op);

    public double Number(int op, double fallback) => _entries.TryGetValue(op, out var values) && values.Length > 0 ? values[^1] : fallback;

    /// <summary>An offset operand, checked to be a non-negative integer.</summary>
    public long Offset(int op)
    {
        if (!_entries.TryGetValue(op, out var values) || values.Length == 0) InvalidFontException.Throw($"A CFF DICT lacks operator {op}.");
        var value = values[^1];
        if (value < 0 || value > int.MaxValue || value != Math.Floor(value)) InvalidFontException.Throw($"A CFF DICT has an invalid offset for operator {op}.");
        return (long)value;
    }

    public bool TryGetOperands(int op, out double first, out double second)
    {
        (first, second) = (0, 0);
        if (!_entries.TryGetValue(op, out var values) || values.Length < 2) return false;
        (first, second) = (values[0], values[1]);
        var valid = first >= 0 && second >= 0 && first <= int.MaxValue && second <= int.MaxValue && first == Math.Floor(first) && second == Math.Floor(second);
        if (!valid) InvalidFontException.Throw("A CFF DICT has an invalid Private entry.");
        return true;
    }

    public bool TryGetMatrix(out double[] matrix)
    {
        matrix = [];
        if (!_entries.TryGetValue(Op.FontMatrix, out var values)) return false;
        if (values.Length != 6) InvalidFontException.Throw("A CFF font matrix does not have six values.");
        matrix = values;
        return true;
    }
}
