using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Text;

/// <summary>
/// The <c>CBLC</c> and <c>CBDT</c> tables: Google's color bitmap glyphs, PNG images in strikes designed for particular
/// sizes, as Noto Color Emoji has them on Linux and Android (where it has no outlines at all).
/// </summary>
/// <remarks>
/// <para>
/// <c>CBLC</c> lists the strikes, each with its size in pixels per em and index subtables that locate glyphs' images
/// in <c>CBDT</c>, in any of the five index formats: offsets for a range of glyphs, 4 or 2 bytes each (formats 1 and
/// 3); images of one size and one set of metrics for a range (2); offsets for a sorted list of glyphs (4); and images
/// of one size and metrics for a sorted list (5). As FreeType and HarfBuzz look glyphs up, the first index subtable
/// whose range holds a glyph is the one for it in its strike, also when a sparse one (formats 4 and 5) then has no
/// image for it.
/// </para>
/// <para>
/// Of the image formats, the three that hold PNG data are read: 17 (small metrics and the PNG), 18 (big metrics and
/// the PNG) and 19 (the PNG alone, its metrics in an index subtable of format 2 or 5). The monochrome and grayscale
/// formats <c>EBDT</c> defines, which <c>CBDT</c> may also hold, are not: a glyph with only those has no bitmap here
/// and draws its outline, if it has one. The strike's bit depth, flags and line metrics are not read, as PNG data
/// says its own depth.
/// </para>
/// <para>
/// The tables' structure is checked when the face loads: everything an index subtable points to must lie inside the
/// tables, offsets must run in order and sparse glyph lists be sorted, and no two index subtable arrays, nor two index
/// subtables, may overlap, so that the work of reading them is bounded by their size where aliased offsets could
/// repeat one without limit. The records themselves are read, and their images decoded, only when drawn; one that does
/// not hold a well-formed image of some size gives way to the next suitable strike, and when none does the glyph falls
/// back to its outline, as for sbix.
/// </para>
/// <para>
/// Which strikes have a record of a PNG format that is not empty for each glyph is found from the index subtables
/// when the face loads and kept, so that drawing a glyph looks only in strikes that have it and bounding it only in
/// those. Every such record costs the tables bytes of its own: an entry in its index subtable (formats 1, 3, 4 and 5),
/// or, for a range of images of one size (format 2), which names every glyph of its range in 20 bytes, its image
/// data, as these ranges may not share image data with one another. So the records number no more than the tables'
/// bytes, and finding them costs that and the glyph count, where 20-byte subtables over one shared run of images
/// could otherwise name the images of every glyph in thousands of strikes.
/// </para>
/// <para>
/// Of strikes of one vertical size, only the first in the table is read: <see cref="StrikeOrder"/> tells strikes apart
/// by that size alone, so a later one could only stand in for the first's missing or broken images (HarfBuzz, too,
/// draws from the first of strikes of equal size, and from no other). That keeps the strikes to at most 255, one for
/// each size a byte can give, so a glyph is in at most 255 and its bounds cost no more than that, however large the
/// table.
/// </para>
/// <para>
/// Placement follows the glyph's metrics, in the strike's pixels: the image's top-left corner lies its bearings
/// (horizontal bearing x, and bearing y above the baseline) from the glyph's origin, and the image is stretched over
/// the metrics' width and height, as HarfBuzz paints it (they are the PNG's own size in a well-made font). Pixels
/// scale to font units by the strike's horizontal and vertical sizes. The metrics' advance is not used: text advances
/// by the glyph's <c>hmtx</c> advance, as shaping in HarfBuzz does.
/// </para>
/// </remarks>
internal sealed class CbdtBitmaps : IBitmapGlyphs
{
    private const int MajorVersion = 3;
    private const int BitmapSizeLength = 48;
    private const int SubtableRecordLength = 8;
    private const int SubtableHeaderLength = 8;

    private readonly FontBytes _cblc;
    private readonly FontBytes _cbdt;
    private readonly int _glyphCount;
    private readonly Subtable[] _subtables;

    /// <summary>The strikes with a size, the first in the table of each vertical size, ordered by that size: at most 255.</summary>
    private readonly Strike[] _strikes;
    private readonly ushort[] _ppems;

    /// <summary>
    /// For each glyph, where its strikes begin in <see cref="_located"/>: glyph g's are those from <c>_starts[g]</c>
    /// up to <c>_starts[g + 1]</c>.
    /// </summary>
    private readonly int[] _starts;

    /// <summary>For each glyph in turn, the strikes (indices in <see cref="_strikes"/>, increasing) that locate a PNG record for it.</summary>
    private readonly byte[] _located;

    /// <summary>
    /// Reads the tables, or returns null when either's major version is not 3, the one this reads. Throws
    /// <see cref="InvalidFontException"/> when their structure is malformed (see the remarks).
    /// </summary>
    public static CbdtBitmaps? Read(FontBytes cblc, FontBytes cbdt, int glyphCount)
    {
        if (cblc.Length < 8) InvalidFontException.Throw("The CBLC table is too short.");
        if (cbdt.Length < 4) InvalidFontException.Throw("The CBDT table is too short.");
        return cblc.U16(0) == MajorVersion && cbdt.U16(0) == MajorVersion ? new CbdtBitmaps(cblc, cbdt, glyphCount) : null;
    }

    private CbdtBitmaps(FontBytes cblc, FontBytes cbdt, int glyphCount)
    {
        _cblc = cblc;
        _cbdt = cbdt;
        _glyphCount = glyphCount;

        var sizeCount = cblc.U32(4);
        cblc.CheckArray(8, sizeCount, BitmapSizeLength, "CBLC bitmap size array");
        var arrays = new (long Start, long Length)[sizeCount];
        for (var i = 0; i < sizeCount; i++)
        {
            var size = 8 + (BitmapSizeLength * (long)i);
            var array = cblc.U32(size);
            var count = cblc.U32(size + 8);
            cblc.CheckArray(array, count, SubtableRecordLength, "CBLC index subtable array");
            arrays[i] = (array, count * SubtableRecordLength);
        }
        CheckDisjoint(arrays, "The CBLC index subtable arrays overlap.");

        // Read every index subtable's header and extent first, and check that none overlap, before the work of
        // checking their entries, which would otherwise repeat for every record aliasing one.
        var subtables = new Subtable[arrays.Sum(a => a.Length / SubtableRecordLength)];
        var extents = new (long Start, long Length)[subtables.Length];
        var next = 0;
        foreach (var (array, length) in arrays)
        {
            for (var record = array; record < array + length; record += SubtableRecordLength)
            {
                var first = cblc.U16(record);
                var last = cblc.U16(record + 2);
                if (first > last) InvalidFontException.Throw("The CBLC index subtable's glyph range is reversed.");
                var subtable = ReadHeader(first, last, array + cblc.U32(record + 4));
                subtables[next] = subtable;
                extents[next++] = (subtable.At, subtable.Length);
            }
        }
        CheckDisjoint(extents, "The CBLC index subtables overlap.");
        foreach (var subtable in subtables) CheckEntries(subtable);
        _subtables = subtables;

        // A strike for 0 pixels per em, either way, gives its images no size: it has none to draw. Of strikes of one
        // vertical size the first in the table is kept (see the remarks), before any work on its glyphs.
        var firstOfSize = new (int PpemX, int Start, int Count)?[256];
        var start = 0;
        for (var i = 0; i < arrays.Length; i++)
        {
            var size = 8 + (BitmapSizeLength * (long)i);
            var count = (int)(arrays[i].Length / SubtableRecordLength);
            int ppemX = cblc.U8(size + 44), ppemY = cblc.U8(size + 45);
            if (ppemX > 0 && ppemY > 0) firstOfSize[ppemY] ??= (ppemX, start, count);
            start += count;
        }
        var strikes = new List<Strike>();
        for (var ppemY = 1; ppemY < firstOfSize.Length; ppemY++)
        {
            if (firstOfSize[ppemY] is { } strike) strikes.Add(new Strike(strike.PpemX, ppemY, Claim(strike.Start, strike.Count)));
        }
        _strikes = [.. strikes];
        _ppems = [.. _strikes.Select(s => (ushort)s.PpemY)];

        // Each glyph's strikes, counted and then listed, in strike order.
        CheckFixedSizeImagesDisjoint();
        var counts = new int[glyphCount + 1];
        for (var i = 0; i < _strikes.Length; i++) Visit(i, counts, null);
        for (var g = 0; g < glyphCount; g++) counts[g + 1] += counts[g];
        _starts = counts;
        _located = new byte[counts[glyphCount]];
        var cursor = (int[])_starts.Clone();
        for (var i = 0; i < _strikes.Length; i++) Visit(i, cursor, _located);
    }

    /// <summary>CBDT has no flag for it: the outline is drawn only in place of an image that cannot be.</summary>
    public bool DrawsOutlines => false;

    /// <summary>Images are placed from the glyph's origin by their metrics.</summary>
    public bool PlacesFromOutline => false;

    public bool HasBitmap(ushort glyphId) => glyphId < _glyphCount && _starts[glyphId + 1] > _starts[glyphId];

    /// <summary>
    /// Draws the glyph's image from the strike that suits <paramref name="pixelsPerEm"/>. Strikes whose record holds
    /// no image that decodes give way to the next suitable one, up to <see cref="StrikeOrder.MaxAttempts"/>. Returns
    /// false, writing nothing, when no image was drawn.
    /// </summary>
    /// <param name="origin">The glyph's origin, from which images are placed (CBDT places none from an outline).</param>
    public bool Emit(ushort glyphId, float pixelsPerEm, float unitsPerEm, Point origin, IColorGlyphSink sink)
    {
        if (!HasBitmap(glyphId)) return false;
        // The strikes in order of preference, skipping those without a record for the glyph.
        var located = Located(glyphId);
        var first = StrikeOrder.Start(located, StrikeOrder.Preferred(_ppems, pixelsPerEm));
        for (var n = 0; n < located.Length && n < StrikeOrder.MaxAttempts; n++)
        {
            var strike = _strikes[located[StrikeOrder.Candidate(first, n, located.Length)]];
            if (!Locate(strike, glyphId, out var record)) continue;
            if (!TryReadImage(record, out var metrics, out var png)) continue;
            if (!PngDecoder.TryDecode(png, out var image, ColorGlyphRasterizer.MaxPixels, applyOrientation: false)) continue;
            sink.DrawImage(image, Place(metrics, strike, unitsPerEm, origin));
            return true;
        }
        return false;
    }

    /// <summary>
    /// The union of where the glyph's images lie in every strike read (at most 255, see the remarks), by their metrics,
    /// in font units with y up: wherever drawing it at any size can place an image. Empty when no strike has a record
    /// for it that holds an image.
    /// </summary>
    public Rect Bounds(ushort glyphId, float unitsPerEm, Point origin)
    {
        var bounds = Rect.Empty;
        if (!HasBitmap(glyphId)) return bounds;
        foreach (var index in Located(glyphId))
        {
            var strike = _strikes[index];
            if (!Locate(strike, glyphId, out var record) || !TryReadImage(record, out var metrics, out _)) continue;
            var placed = Place(metrics, strike, unitsPerEm, origin);
            bounds = bounds.IsEmpty ? placed : bounds.Union(placed);
        }
        return bounds;
    }

    /// <summary>The strikes, as indices in <see cref="_strikes"/>, that locate a PNG record for the glyph.</summary>
    private ReadOnlySpan<byte> Located(ushort glyphId) => _located.AsSpan(_starts[glyphId], _starts[glyphId + 1] - _starts[glyphId]);

    /// <summary>
    /// Where an image with <paramref name="metrics"/> lies: its top-left corner at its bearings from
    /// <paramref name="origin"/>, as many font units to each of the strike's pixels as its size gives.
    /// </summary>
    private static Rect Place(Metrics metrics, Strike strike, float unitsPerEm, Point origin)
    {
        var (unitsPerX, unitsPerY) = (unitsPerEm / strike.PpemX, unitsPerEm / strike.PpemY);
        var height = metrics.Height * unitsPerY;
        var top = origin.Y + (metrics.BearingY * unitsPerY);
        return new Rect(origin.X + (metrics.BearingX * unitsPerX), top - height, metrics.Width * unitsPerX, height);
    }

    /// <summary>
    /// The index subtable at <paramref name="at"/> in CBLC, for glyphs <paramref name="first"/> to
    /// <paramref name="last"/>: its header, and how far it extends.
    /// </summary>
    private Subtable ReadHeader(int first, int last, long at)
    {
        _cblc.CheckArray(at, 1, SubtableHeaderLength, "CBLC index subtable");
        int indexFormat = _cblc.U16(at), imageFormat = _cblc.U16(at + 2);
        long imageData = _cblc.U32(at + 4), glyphs = last - first + 1, imageSize = 0, count = 0, length;
        switch (indexFormat)
        {
            case 1 or 3:
                length = SubtableHeaderLength + (OffsetSize(indexFormat) * (glyphs + 1));
                break;
            case 2:
                length = SubtableHeaderLength + 12;
                _cblc.CheckArray(at, 1, length, "CBLC index subtable");
                imageSize = _cblc.U32(at + 8);
                break;
            case 4:
                _cblc.CheckArray(at, 1, SubtableHeaderLength + 4, "CBLC index subtable");
                count = _cblc.U32(at + 8);
                length = SubtableHeaderLength + 4 + (4 * (count + 1));
                break;
            case 5:
                _cblc.CheckArray(at, 1, SubtableHeaderLength + 16, "CBLC index subtable");
                imageSize = _cblc.U32(at + 8);
                count = _cblc.U32(at + 20);
                length = SubtableHeaderLength + 16 + (2 * count);
                break;
            default:
                // A format this does not know: it locates nothing, but still holds its glyphs' range.
                length = SubtableHeaderLength;
                break;
        }
        _cblc.CheckArray(at, 1, length, "CBLC index subtable");
        return new Subtable(first, last, indexFormat, imageFormat, at, length, imageData, imageSize, (int)count);
    }

    /// <summary>
    /// Checks that the subtable's offsets run in order and its glyph lists are sorted, and that everything it locates
    /// lies inside CBDT.
    /// </summary>
    private void CheckEntries(Subtable subtable)
    {
        long glyphs = subtable.Last - subtable.First + 1;
        switch (subtable.IndexFormat)
        {
            case 1 or 3:
                CheckOffsets(subtable, glyphs + 1, OffsetSize(subtable.IndexFormat), 0);
                break;
            case 2:
                CheckImageData(subtable.ImageData, subtable.ImageSize * glyphs);
                break;
            case 4:
                CheckSorted(subtable.At + 12, subtable.Count, 4);
                CheckOffsets(subtable, subtable.Count + 1L, 4, 2);
                break;
            case 5:
                CheckSorted(subtable.At + 24, subtable.Count, 2);
                CheckImageData(subtable.ImageData, subtable.ImageSize * subtable.Count);
                break;
        }
    }

    /// <summary>Checks that <paramref name="count"/> offsets, <paramref name="stride"/> bytes apart, never decrease and end inside CBDT.</summary>
    private void CheckOffsets(Subtable subtable, long count, int stride, int field)
    {
        var at = subtable.At + (subtable.IndexFormat == 4 ? 12 : SubtableHeaderLength) + field;
        var size = subtable.IndexFormat == 3 || subtable.IndexFormat == 4 ? 2 : 4;
        var previous = ReadOffset(at, size);
        for (var i = 1L; i < count; i++)
        {
            var offset = ReadOffset(at + (stride * i), size);
            if (offset < previous) InvalidFontException.Throw("The CBLC image offsets are out of order.");
            previous = offset;
        }
        CheckImageData(subtable.ImageData, previous);
    }

    /// <summary>Checks that <paramref name="count"/> glyph ids, <paramref name="stride"/> bytes apart, increase.</summary>
    private void CheckSorted(long at, int count, int stride)
    {
        for (var i = 1; i < count; i++)
        {
            if (_cblc.U16(at + (stride * (long)i)) <= _cblc.U16(at + (stride * (long)(i - 1)))) InvalidFontException.Throw("The CBLC glyph ids are out of order.");
        }
    }

    private void CheckImageData(long start, long length)
    {
        if (!_cbdt.Contains(start, length)) InvalidFontException.Throw("The CBDT image data runs past the end of the table.");
    }

    private long ReadOffset(long at, int size) => size == 2 ? _cblc.U16(at) : _cblc.U32(at);

    private static int OffsetSize(int indexFormat) => indexFormat == 3 ? 2 : 4;

    /// <summary>Throws <paramref name="message"/> when any two of the ranges (empty ones aside) overlap.</summary>
    private static void CheckDisjoint((long Start, long Length)[] ranges, string message)
    {
        var sorted = Array.FindAll(ranges, r => r.Length > 0);
        Array.Sort(sorted);
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].Start < sorted[i - 1].Start + sorted[i - 1].Length) InvalidFontException.Throw(message);
        }
    }

    /// <summary>
    /// Which index subtable each glyph of a strike belongs to: the first, of the strike's <paramref name="count"/> from
    /// <paramref name="start"/>, whose range holds it. Ranges of index subtables may overlap (a sparse one's range can
    /// span another's), so this sweeps them in order of their first glyphs, the one owning each stretch being the
    /// earliest in the table among those whose ranges hold it: O(n log n) for n subtables, whatever their ranges.
    /// </summary>
    private Range[] Claim(int start, int count)
    {
        var order = new int[count];
        for (var i = 0; i < count; i++) order[i] = start + i;
        Array.Sort(order, (a, b) => _subtables[a].First != _subtables[b].First ? _subtables[a].First.CompareTo(_subtables[b].First) : a.CompareTo(b));
        var active = new PriorityQueue<int, int>();
        var ranges = new List<Range>();
        var next = 0;
        var position = 0;
        while (true)
        {
            while (next < count && _subtables[order[next]].First <= position)
            {
                active.Enqueue(order[next], order[next]);
                next++;
            }
            while (active.TryPeek(out var top, out _) && _subtables[top].Last < position) active.Dequeue();
            if (active.Count == 0)
            {
                if (next == count) break;
                position = _subtables[order[next]].First;
                continue;
            }
            // The owner holds until its range ends or another subtable's begins, which may come before it.
            var owner = active.Peek();
            var end = _subtables[owner].Last;
            if (next < count) end = Math.Min(end, _subtables[order[next]].First - 1);
            if (ranges.Count > 0 && ranges[^1].Subtable == owner && ranges[^1].Last == position - 1) ranges[^1] = ranges[^1] with { Last = end };
            else ranges.Add(new Range(position, end, owner));
            position = end + 1;
        }
        return [.. ranges];
    }

    /// <summary>
    /// Throws when two ranges of images of one size (format 2) of the strikes read share image data: each glyph of
    /// such a range has a record, which costs the tables nothing but its image data (see the remarks).
    /// </summary>
    private void CheckFixedSizeImagesDisjoint()
    {
        // A subtable split among stretches of its strike is in more than one: each counts once.
        var fixedSize = new HashSet<int>();
        foreach (var strike in _strikes)
        {
            foreach (var range in strike.Ranges)
            {
                var subtable = _subtables[range.Subtable];
                if (subtable.IndexFormat == 2 && subtable.HoldsPng && subtable.ImageSize > 0) fixedSize.Add(range.Subtable);
            }
        }
        var images = fixedSize.Select(i => (_subtables[i].ImageData, _subtables[i].ImageSize * (_subtables[i].Last - _subtables[i].First + 1L))).ToArray();
        CheckDisjoint(images, "The CBDT images of the CBLC's ranges of images of one size overlap.");
    }

    /// <summary>
    /// Visits each glyph strike <paramref name="index"/> locates a PNG record for (as <see cref="Locate"/> finds them),
    /// counting it at <c>cursor[g + 1]</c> or, given <paramref name="located"/>, listing the strike there at
    /// <c>cursor[g]</c> and moving that on. The work is the records, which cost the tables bytes of their own (see
    /// the remarks), plus the stretches of the strike.
    /// </summary>
    private void Visit(int index, int[] cursor, byte[]? located)
    {
        void Add(int glyph)
        {
            if (located is null) cursor[glyph + 1]++;
            else located[cursor[glyph]++] = (byte)index;
        }

        foreach (var range in _strikes[index].Ranges)
        {
            var subtable = _subtables[range.Subtable];
            var (first, last) = (range.First, Math.Min(range.Last, _glyphCount - 1));
            if (!subtable.HoldsPng || first > last) continue;
            switch (subtable.IndexFormat)
            {
                case 1 or 3:
                    var size = OffsetSize(subtable.IndexFormat);
                    for (var g = first; g <= last; g++)
                    {
                        var at = OffsetAt(subtable, g - subtable.First);
                        if (ReadOffset(at + size, size) > ReadOffset(at, size)) Add(g);
                    }
                    break;
                case 2:
                    if (subtable.ImageSize == 0) break;
                    for (var g = first; g <= last; g++) Add(g);
                    break;
                case 4 or 5:
                    if (subtable.IndexFormat == 5 && subtable.ImageSize == 0) break;
                    for (var i = LowerBound(subtable, first); i < subtable.Count; i++)
                    {
                        var g = GlyphIdAt(subtable, i);
                        if (g > last) break;
                        if (subtable.IndexFormat == 5 || _cblc.U16(subtable.At + 12 + (4L * i) + 6) > _cblc.U16(subtable.At + 12 + (4L * i) + 2)) Add(g);
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Finds the glyph's record in the strike: where it lies in CBDT and which index subtable located it. False when
    /// the strike has none, or none in a PNG format, or an empty one.
    /// </summary>
    private bool Locate(Strike strike, ushort glyphId, out Record record)
    {
        record = default;
        // The first stretch that ends at or after the glyph: the one that holds it, if any does.
        var ranges = strike.Ranges;
        int low = 0, high = ranges.Length;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (ranges[mid].Last < glyphId) low = mid + 1;
            else high = mid;
        }
        if (low == ranges.Length || ranges[low].First > glyphId) return false;
        var index = ranges[low].Subtable;
        var subtable = _subtables[index];
        if (!subtable.HoldsPng) return false;
        long start, end;
        switch (subtable.IndexFormat)
        {
            case 1 or 3:
                var size = OffsetSize(subtable.IndexFormat);
                var at = OffsetAt(subtable, glyphId - subtable.First);
                (start, end) = (ReadOffset(at, size), ReadOffset(at + size, size));
                break;
            case 2:
                start = subtable.ImageSize * (glyphId - subtable.First);
                end = start + subtable.ImageSize;
                break;
            case 4 or 5:
                var i = LowerBound(subtable, glyphId);
                if (i >= subtable.Count || GlyphIdAt(subtable, i) != glyphId) return false;
                if (subtable.IndexFormat == 5)
                {
                    start = subtable.ImageSize * i;
                    end = start + subtable.ImageSize;
                }
                else
                {
                    var pair = subtable.At + 12 + (4L * i);
                    (start, end) = (_cblc.U16(pair + 2), _cblc.U16(pair + 6));
                }
                break;
            default:
                return false;
        }
        if (end <= start) return false;
        record = new Record(subtable.ImageData + start, end - start, index);
        return true;
    }

    /// <summary>
    /// Reads a record's metrics and PNG data. False when it does not hold them: too short for its header, data longer
    /// than the record or empty, or metrics with no area.
    /// </summary>
    private bool TryReadImage(Record record, out Metrics metrics, out ReadOnlySpan<byte> png)
    {
        metrics = default;
        png = default;
        var subtable = _subtables[record.Subtable];
        var (at, length) = (record.Start, record.Length);
        int header;
        switch (subtable.ImageFormat)
        {
            case 17:
                header = 5 + 4;
                if (length < header) return false;
                metrics = new Metrics(_cbdt.U8(at + 1), _cbdt.U8(at), _cbdt.I8(at + 2), _cbdt.I8(at + 3));
                break;
            case 18:
                header = 8 + 4;
                if (length < header) return false;
                metrics = new Metrics(_cbdt.U8(at + 1), _cbdt.U8(at), _cbdt.I8(at + 2), _cbdt.I8(at + 3));
                break;
            default:
                // Format 19, whose index subtable (format 2 or 5) holds the big metrics after the image size.
                header = 4;
                if (length < header) return false;
                var big = subtable.At + 12;
                metrics = new Metrics(_cblc.U8(big + 1), _cblc.U8(big), _cblc.I8(big + 2), _cblc.I8(big + 3));
                break;
        }
        var dataLength = _cbdt.U32(at + header - 4);
        if (dataLength == 0 || dataLength > length - header || metrics.Width == 0 || metrics.Height == 0) return false;
        png = _cbdt.Span.Slice((int)(at + header), (int)dataLength);
        return true;
    }

    /// <summary>Where the offset of the <paramref name="index"/>th glyph of a format 1 or 3 subtable is.</summary>
    private static long OffsetAt(Subtable subtable, int index) => subtable.At + SubtableHeaderLength + ((long)OffsetSize(subtable.IndexFormat) * index);

    /// <summary>The <paramref name="index"/>th glyph id of a format 4 or 5 subtable's sorted list.</summary>
    private int GlyphIdAt(Subtable subtable, int index) =>
        subtable.IndexFormat == 4 ? _cblc.U16(subtable.At + 12 + (4L * index)) : _cblc.U16(subtable.At + 24 + (2L * index));

    /// <summary>The index of the first glyph in a format 4 or 5 subtable's sorted list that is at least <paramref name="glyphId"/>.</summary>
    private int LowerBound(Subtable subtable, int glyphId)
    {
        int low = 0, high = subtable.Count;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (GlyphIdAt(subtable, mid) < glyphId) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    /// <summary>
    /// An index subtable: the glyphs its range holds, its formats, where it starts in CBLC and how long it is, where
    /// its images start in CBDT, and for the formats that have them, the size of each image and how many glyphs its
    /// sparse list holds.
    /// </summary>
    private readonly record struct Subtable(int First, int Last, int IndexFormat, int ImageFormat, long At, long Length, long ImageData, long ImageSize, int Count)
    {
        /// <summary>Whether its images are PNG data: format 17 or 18, or 19 where the subtable holds the metrics.</summary>
        public bool HoldsPng => ImageFormat is 17 or 18 || (ImageFormat == 19 && IndexFormat is 2 or 5);
    }

    /// <summary>A strike with a size: its pixels per em each way, and which index subtable each stretch of glyphs belongs to.</summary>
    private sealed record Strike(int PpemX, int PpemY, Range[] Ranges);

    /// <summary>Glyphs <see cref="First"/> to <see cref="Last"/>, which belong to index subtable <see cref="Subtable"/>.</summary>
    private readonly record struct Range(int First, int Last, int Subtable);

    /// <summary>A glyph's record in CBDT, and the index subtable that located it.</summary>
    private readonly record struct Record(long Start, long Length, int Subtable);

    /// <summary>An image's size and its bearings, in the strike's pixels: the top-left corner's distance right of the origin and above the baseline.</summary>
    private readonly record struct Metrics(int Width, int Height, int BearingX, int BearingY);
}
