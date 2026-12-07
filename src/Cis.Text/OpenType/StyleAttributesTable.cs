namespace Cis.Text;

/// <summary>
/// The style attributes table, <c>STAT</c>. Shaping only asks whether a face has one, the mark of a modern font that
/// decides whether Apple's tracking applies (<see cref="TrackingTable"/>).
/// </summary>
internal static class StyleAttributesTable
{
    private const int HeaderSize = 20, AxisRecordSize = 8;

    /// <summary>
    /// Whether <paramref name="stat"/> holds a table that HarfBuzz's sanitizer accepts, as its <c>has_data</c> asks:
    /// version 1.1 or later in 1.x, with its design axes and each of its axis values (by format) in the table. The
    /// work is bounded by the number of axis values, at most 65535.
    /// </summary>
    public static bool HasData(FontBytes stat)
    {
        if (stat.Length < HeaderSize || stat.U16(0) != 1 || stat.U16(2) == 0) return false;
        int axisCount = stat.U16(6), valueCount = stat.U16(12);
        if (!stat.Contains(stat.U32(8), (long)axisCount * AxisRecordSize)) return false;
        long values = stat.U32(14);
        if (!stat.Contains(values, 2L * valueCount)) return false;
        for (var i = 0; i < valueCount; i++)
        {
            var offset = stat.U16(values + (2L * i));
            if (offset != 0 && !IsSoundValue(stat, values + offset)) return false;
        }
        return true;
    }

    /// <summary>An axis value table: formats 1 to 3 have a fixed size, 4 a list of axis values; others are accepted unread.</summary>
    private static bool IsSoundValue(FontBytes stat, long at)
    {
        if (!stat.Contains(at, 2)) return false;
        return stat.U16(at) switch
        {
            1 => stat.Contains(at, 12),
            2 => stat.Contains(at, 20),
            3 => stat.Contains(at, 16),
            4 => stat.Contains(at, 8) && stat.Contains(at + 8, 6L * stat.U16(at + 2)),
            _ => true,
        };
    }
}
