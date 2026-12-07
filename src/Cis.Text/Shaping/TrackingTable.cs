namespace Cis.Text;

/// <summary>
/// Apple's tracking table, <c>trak</c>: how much to loosen or tighten the spacing of text at each point size. As in
/// HarfBuzz, it applies to the default track (0), and only in faces that also have a style attributes table
/// (<c>STAT</c>), the mark of a modern font (<see cref="FontLayout.Tracking"/>). The first glyph of each grapheme
/// advances by the tracking for the size the text is set at, interpolated between the sizes and tracks the table
/// lists. Ported from HarfBuzz's <c>AAT::trak</c>.
/// </summary>
/// <remarks>
/// The table is checked whole, as HarfBuzz's sanitizer checks it: one of a major version other than 1, or with
/// horizontal or vertical data that doesn't fit, isn't applied at all. Only the horizontal data is used, since text
/// is laid out horizontally.
/// </remarks>
internal sealed class TrackingTable
{
    /// <summary>The size text is set at when none is given, in points: CoreText's default, which HarfBuzz takes too.</summary>
    public const float DefaultPointSize = 12f;

    private const int HeaderSize = 12, DataSize = 8, EntrySize = 8;

    private readonly FontBytes _data;
    private readonly int _horizontal;

    private TrackingTable(FontBytes data, int horizontal)
    {
        _data = data;
        _horizontal = horizontal;
    }

    /// <summary>Reads the table; null when the face has none or it is malformed.</summary>
    public static TrackingTable? Read(FontBytes data)
    {
        if (data.Length < HeaderSize || data.U16(0) != 1) return null;
        int horizontal = data.U16(6), vertical = data.U16(8);
        if (!IsSound(data, horizontal) || !IsSound(data, vertical)) return null;
        return new TrackingTable(data, horizontal);
    }

    /// <summary>
    /// Whether the track data at <paramref name="at"/> (none when 0) fits in the table: its header, its sizes, its
    /// tracks and each track's values. The work is bounded by the table's size, as the tracks must fit in it.
    /// </summary>
    private static bool IsSound(FontBytes data, int at)
    {
        if (at == 0) return true;
        if (!data.Contains(at, DataSize)) return false;
        int tracks = data.U16(at), sizes = data.U16(at + 2);
        if (!data.Contains(data.U32(at + 4), 4L * sizes) || !data.Contains(at + DataSize, (long)tracks * EntrySize)) return false;
        for (var i = 0; i < tracks; i++)
        {
            if (!data.Contains(data.U16(at + DataSize + (i * EntrySize) + 6), 2L * sizes)) return false;
        }
        return true;
    }

    /// <summary>
    /// The tracking of the default track at <paramref name="pointSize"/> (<see cref="DefaultPointSize"/> when it isn't
    /// positive), in font units, rounded as HarfBuzz rounds it.
    /// </summary>
    public int GetTracking(float pointSize)
    {
        if (_horizontal == 0) return 0;
        var ptem = pointSize > 0f ? pointSize : DefaultPointSize;
        return Saturating.Round(Tracking(ptem, 0f));
    }

    /// <summary>
    /// HarfBuzz's <c>TrackData::get_tracking</c>: the value of the track equal to <paramref name="track"/>, or one
    /// interpolated between the two around it, in single precision as HarfBuzz computes it.
    /// </summary>
    private float Tracking(float ptem, float track)
    {
        int count = _data.U16(_horizontal);
        if (count == 0) return 0f;
        if (count == 1) return Value(0, ptem);
        int i = 0, j = count - 1;
        while (i + 1 < count && TrackOf(i + 1) <= track) i++;
        while (j > 0 && TrackOf(j - 1) >= track) j--;
        if (i == j) return Value(i, ptem);
        float t0 = TrackOf(i), t1 = TrackOf(j);
        var t = (track - t0) / (t1 - t0);
        float a = Value(i, ptem), b = Value(j, ptem);
        return a + (t * (b - a));
    }

    private int Entry(int track) => _horizontal + DataSize + (track * EntrySize);

    private float TrackOf(int track) => _data.Fixed(Entry(track));

    private float SizeAt(int index) => _data.Fixed(_data.U32(_horizontal + 4) + (4L * index));

    private int ValueAt(int track, int index) => _data.I16(_data.U16(Entry(track) + 6) + (2L * index));

    /// <summary>HarfBuzz's <c>TrackTableEntry::get_value</c>: the track's value at the size, interpolated between the two sizes around it.</summary>
    private float Value(int track, float ptem)
    {
        int sizes = _data.U16(_horizontal + 2);
        if (sizes == 0) return 0f;
        if (sizes == 1) return ValueAt(track, 0);
        var i = 0;
        while (i < sizes && SizeAt(i) < ptem) i++;
        if (i == 0) return ValueAt(track, 0);
        if (i == sizes) return ValueAt(track, sizes - 1);
        if (SizeAt(i) == ptem) return ValueAt(track, i);

        // Between sizes i - 1 and i; the font may list them out of order.
        float s0 = SizeAt(i - 1), s1 = SizeAt(i);
        int v0 = ValueAt(track, i - 1), v1 = ValueAt(track, i);
        if (s1 < s0)
        {
            (s0, s1) = (s1, s0);
            (v0, v1) = (v1, v0);
        }
        if (ptem < s0) return v0;
        if (ptem > s1) return v1;
        if (s0 == s1) return (v0 + v1) * 0.5f;
        var t = (ptem - s0) / (s1 - s0);
        return v0 + (t * (v1 - v0));
    }
}
