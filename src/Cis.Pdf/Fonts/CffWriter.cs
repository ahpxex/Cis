using System.Buffers.Binary;
using System.Text;
using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// Writes a CID-keyed CFF font program (Adobe Technical Note #5176, with Type 2 charstrings from #5177) from glyph
/// outlines: the font a PDF embeds as <c>/FontFile3</c> of subtype <c>/CIDFontType0C</c>.
/// </summary>
/// <remarks>
/// <para>
/// Glyphs are numbered as they are added; glyph 0 is the empty <c>.notdef</c>, and each glyph's CID is its number
/// (registry Adobe, ordering Identity), so a PDF's Identity-H codes are the glyph numbers. The font is at 1000 units
/// per em with the default font matrix: outlines are scaled to that as they are added, which spares every reader the
/// question of how a CID font's top and per-dictionary font matrices combine.
/// </para>
/// <para>
/// Charstrings hold the outline and nothing else: no hints (a PDF is drawn at any size and resolution, where hints
/// for a pixel grid don't help), no widths (the PDF gives them), no subroutines. Coordinates are 16.16 fixed-point
/// numbers, rounded absolute positions whose differences are written, so the rounding never accumulates along a
/// contour; quadratic curves become the cubics that trace them exactly.
/// </para>
/// </remarks>
internal sealed class CffWriter : IPathSink
{
    private const int Units = 1000;

    private readonly List<byte[]> _charStrings = [[14]];
    private readonly PdfBytes _glyph = new();
    private float _scale;
    private int _x;
    private int _y;
    private Point _current;
    private Point _start;
    private bool _open;
    private int _left = int.MaxValue;
    private int _bottom = int.MaxValue;
    private int _right = int.MinValue;
    private int _top = int.MinValue;

    /// <summary>The number of glyphs, <c>.notdef</c> included.</summary>
    public int Count => _charStrings.Count;

    /// <summary>
    /// The bounding box of every outline added, in 1000 units per em (y up): left, bottom, right, top; zeros when no
    /// glyph has an outline.
    /// </summary>
    public (int Left, int Bottom, int Right, int Top) Bounds => _left > _right ? (0, 0, 0, 0) : (_left, _bottom, _right, _top);

    /// <summary>
    /// Adds the next glyph: the outline <paramref name="outline"/> writes in font units of <paramref name="unitsPerEm"/>
    /// (y up), or nothing for a glyph with no outline (a space, or a glyph drawn some other way). Returns its number.
    /// </summary>
    public int Add(float unitsPerEm, Func<IPathSink, bool>? outline)
    {
        _glyph.Clear();
        _scale = Units / unitsPerEm;
        _x = _y = 0;
        _current = _start = default;
        _open = false;
        if (outline is not null && !outline(this)) _glyph.Clear();
        _glyph.Byte(14); // endchar
        _charStrings.Add(_glyph.Span.ToArray());
        return _charStrings.Count - 1;
    }

    // ---- IPathSink -----------------------------------------------------------------------------------------

    public void MoveTo(Point p)
    {
        _current = _start = p;
        _open = true;
        Emit(p, 21); // rmoveto
    }

    public void LineTo(Point p)
    {
        if (!_open) MoveTo(_current);
        _current = p;
        Emit(p, 5); // rlineto
    }

    public void QuadTo(Point control, Point end)
    {
        // The cubic through the same points: its controls two thirds of the way from each end to the quadratic's.
        var start = _current;
        CubicTo(start + ((control - start) * (2f / 3)), end + ((control - end) * (2f / 3)), end);
    }

    public void CubicTo(Point control1, Point control2, Point end)
    {
        if (!_open) MoveTo(_current);
        _current = end;
        Operand(control1);
        Operand(control2);
        Operand(end);
        _glyph.Byte(8); // rrcurveto
    }

    /// <summary>
    /// Type 2 charstrings close every contour at the next moveto or at endchar, so there is nothing to write; a
    /// segment after it starts a contour from where this one started.
    /// </summary>
    public void Close()
    {
        _open = false;
        _current = _start;
    }

    private void Emit(Point p, byte op)
    {
        Operand(p);
        _glyph.Byte(op);
    }

    /// <summary>Writes the move from the last point to <paramref name="p"/> (font units) as two operands.</summary>
    private void Operand(Point p)
    {
        var x = Fixed(p.X * _scale);
        var y = Fixed(p.Y * _scale);
        Number(x - _x);
        Number(y - _y);
        _x = x;
        _y = y;
        // The box of the points, control points included: conservative, as a font's box may be.
        int left = x >> 16, bottom = y >> 16, right = (x + 0xFFFF) >> 16, top = (y + 0xFFFF) >> 16;
        _left = Math.Min(_left, left);
        _bottom = Math.Min(_bottom, bottom);
        _right = Math.Max(_right, right);
        _top = Math.Max(_top, top);
    }

    /// <summary>A value as 16.16 fixed point, clamped to what a charstring operand can hold.</summary>
    private static int Fixed(float value)
    {
        if (!float.IsFinite(value)) return 0;
        return (int)Math.Clamp(Math.Round(value * 65536.0), -32000.0 * 65536, 32000.0 * 65536);
    }

    /// <summary>A charstring operand: a small integer in its short forms, anything else as a 16.16 fixed number.</summary>
    private void Number(int value)
    {
        if ((value & 0xFFFF) != 0 || value >> 16 is < -1131 or > 1131)
        {
            _glyph.Byte(255);
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            _glyph.Bytes(bytes);
            return;
        }
        var v = value >> 16;
        if (v is >= -107 and <= 107)
        {
            _glyph.Byte((byte)(v + 139));
        }
        else if (v is >= 108 and <= 1131)
        {
            v -= 108;
            _glyph.Byte((byte)((v >> 8) + 247));
            _glyph.Byte((byte)v);
        }
        else
        {
            v = -v - 108;
            _glyph.Byte((byte)((v >> 8) + 251));
            _glyph.Byte((byte)v);
        }
    }

    // ---- the font program ----------------------------------------------------------------------------------

    /// <summary>The font program named <paramref name="name"/> (a PostScript name) holding the glyphs added.</summary>
    public byte[] Build(string name)
    {
        // Strings past the standard ones have SIDs from 391 on.
        var strings = new List<string> { "Adobe", "Identity", name + "-0" };
        const int AdobeSid = 391, IdentitySid = 392, FdNameSid = 393;
        var count = _charStrings.Count;

        var charset = new List<byte> { 2 };
        if (count > 1)
        {
            // Format 2: one range of CIDs 1 to count - 1 for glyphs 1 on (glyph 0, .notdef, is CID 0 implicitly).
            Add16(charset, 1);
            Add16(charset, count - 2);
        }
        // Format 3: one range, every glyph in font dictionary 0, then the sentinel.
        var fdSelect = new List<byte> { 3 };
        Add16(fdSelect, 1);
        Add16(fdSelect, 0);
        fdSelect.Add(0);
        Add16(fdSelect, count);
        var charStrings = Index(_charStrings);
        // An empty private dictionary: no hints, default widths (the PDF has the widths).
        var privateDict = Array.Empty<byte>();

        // The top dictionary's offsets depend on where things land after it, and its length on nothing else: offsets
        // are written as five-byte integers, so laying it out once with zeros gives its length.
        var header = new byte[] { 1, 0, 4, 4 };
        var nameIndex = Index([Encoding.ASCII.GetBytes(name)]);
        var stringIndex = Index(strings.ConvertAll(Encoding.ASCII.GetBytes));
        var globalSubrs = Index([]);
        var bounds = Bounds;
        byte[] TopDict(int charsetAt, int fdSelectAt, int charStringsAt, int fdArrayAt)
        {
            var d = new List<byte>();
            Operands(d, AdobeSid, IdentitySid, 0);
            Operator(d, 12, 30); // ROS
            Operands(d, count);
            Operator(d, 12, 34); // CIDCount
            Operands(d, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top);
            Operator(d, 5); // FontBBox
            Offset(d, charsetAt);
            Operator(d, 15); // charset
            Offset(d, charStringsAt);
            Operator(d, 17); // CharStrings
            Offset(d, fdArrayAt);
            Operator(d, 12, 36); // FDArray
            Offset(d, fdSelectAt);
            Operator(d, 12, 37); // FDSelect
            return [.. d];
        }
        var topLength = Index([TopDict(0, 0, 0, 0)]).Length;
        var charsetAt = header.Length + nameIndex.Length + topLength + stringIndex.Length + globalSubrs.Length;
        var fdSelectAt = charsetAt + charset.Count;
        var charStringsAt = fdSelectAt + fdSelect.Count;
        var privateAt = charStringsAt + charStrings.Length;
        var fdArrayAt = privateAt + privateDict.Length;
        var fontDict = new List<byte>();
        Operands(fontDict, FdNameSid);
        Operator(fontDict, 12, 38); // FontName
        Offset(fontDict, privateDict.Length);
        Offset(fontDict, privateAt);
        Operator(fontDict, 18); // Private
        var topIndex = Index([TopDict(charsetAt, fdSelectAt, charStringsAt, fdArrayAt)]);

        var font = new MemoryStream();
        font.Write(header);
        font.Write(nameIndex);
        font.Write(topIndex);
        font.Write(stringIndex);
        font.Write(globalSubrs);
        font.Write(charset.ToArray());
        font.Write(fdSelect.ToArray());
        font.Write(charStrings);
        font.Write(privateDict);
        font.Write(Index([[.. fontDict]]));
        return font.ToArray();
    }

    private static void Add16(List<byte> bytes, int value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }

    /// <summary>An INDEX of <paramref name="items"/>: count, offset size, offsets from 1, data.</summary>
    private static byte[] Index(List<byte[]> items)
    {
        if (items.Count == 0) return [0, 0];
        var total = 1;
        foreach (var item in items) total += item.Length;
        var offSize = total <= 0xFF ? 1 : total <= 0xFFFF ? 2 : total <= 0xFFFFFF ? 3 : 4;
        var bytes = new MemoryStream();
        bytes.WriteByte((byte)(items.Count >> 8));
        bytes.WriteByte((byte)items.Count);
        bytes.WriteByte((byte)offSize);
        var offset = 1;
        WriteOffset(bytes, offset, offSize);
        foreach (var item in items)
        {
            offset += item.Length;
            WriteOffset(bytes, offset, offSize);
        }
        foreach (var item in items) bytes.Write(item);
        return bytes.ToArray();
    }

    private static void WriteOffset(MemoryStream bytes, int offset, int size)
    {
        for (var i = size - 1; i >= 0; i--) bytes.WriteByte((byte)(offset >> (8 * i)));
    }

    /// <summary>Dictionary integer operands in their shortest forms.</summary>
    private static void Operands(List<byte> d, params ReadOnlySpan<int> values)
    {
        foreach (var v in values)
        {
            if (v is >= -107 and <= 107)
            {
                d.Add((byte)(v + 139));
            }
            else if (v is >= 108 and <= 1131)
            {
                d.Add((byte)(((v - 108) >> 8) + 247));
                d.Add((byte)(v - 108));
            }
            else if (v is >= -1131 and <= -108)
            {
                d.Add((byte)(((-v - 108) >> 8) + 251));
                d.Add((byte)(-v - 108));
            }
            else if (v is >= -32768 and <= 32767)
            {
                d.Add(28);
                Add16(d, v);
            }
            else
            {
                Offset(d, v);
            }
        }
    }

    /// <summary>An integer operand in the five-byte form, whose length doesn't depend on its value.</summary>
    private static void Offset(List<byte> d, int value)
    {
        d.Add(29);
        d.Add((byte)(value >> 24));
        d.Add((byte)(value >> 16));
        d.Add((byte)(value >> 8));
        d.Add((byte)value);
    }

    private static void Operator(List<byte> d, byte op) => d.Add(op);

    private static void Operator(List<byte> d, byte escape, byte op)
    {
        d.Add(escape);
        d.Add(op);
    }
}
