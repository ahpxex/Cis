using System.Text;

namespace Cis.Text;

/// <summary>
/// The <c>name</c> table: decodes the English names of a face, preferring Windows (UTF-16) records, then Unicode
/// ones, then Macintosh Roman ones.
/// </summary>
internal readonly struct NameTable(FontBytes table)
{
    public const int Family = 1;
    public const int Subfamily = 2;
    public const int FullName = 4;
    public const int PostScriptName = 6;
    public const int TypographicFamily = 16;
    public const int TypographicSubfamily = 17;

    private const string MacRomanHigh =
        "ÄÅÇÉÑÖÜáàâäãåçéèêëíìîïñóòôöõúùûü†°¢£§•¶ß®©™´¨≠ÆØ∞±≤≥¥µ∂∑∏π∫ªºΩæø¿¡¬√ƒ≈∆«»… ÀÃÕŒœ–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";

    private readonly FontBytes _table = table;

    /// <summary>The name with ID <paramref name="nameId"/>, or null when the face has none that this can decode.</summary>
    public string? Get(int nameId)
    {
        if (_table.Length < 6) return null;
        var count = _table.U16(2);
        long storage = _table.U16(4);
        if (!_table.Contains(6, count * 12L)) return null;
        var bestRank = 0;
        long bestAt = 0, bestLength = 0;
        var bestMac = false;
        for (var i = 0; i < count; i++)
        {
            var record = 6 + (12L * i);
            if (_table.U16(record + 6) != nameId) continue;
            var platform = _table.U16(record);
            var encoding = _table.U16(record + 2);
            var language = _table.U16(record + 4);
            var rank = (platform, encoding) switch
            {
                (3, 1 or 10) => language == 0x409 ? 5 : (language & 0x3FF) == 0x09 ? 4 : 2,
                (0, _) => 3,
                (1, 0) when language == 0 => 1,
                _ => 0,
            };
            if (rank <= bestRank) continue;
            var at = storage + _table.U16(record + 10);
            var length = _table.U16(record + 8);
            if (!_table.Contains(at, length)) continue;
            (bestRank, bestAt, bestLength, bestMac) = (rank, at, length, platform == 1);
        }
        if (bestRank == 0) return null;
        var bytes = _table.Slice(bestAt, bestLength).Span;
        return bestMac ? DecodeMacRoman(bytes) : Encoding.BigEndianUnicode.GetString(bytes[..(bytes.Length & ~1)]);
    }

    private static string DecodeMacRoman(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++) chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : MacRomanHigh[bytes[i] - 0x80];
        return new string(chars);
    }
}
