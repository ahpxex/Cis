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
        Span<string?> names = [null];
        Get([nameId], names);
        return names[0];
    }

    /// <summary>
    /// Looks up several names in one pass over the records (so a long list of names costs no more than reading the
    /// table once): <paramref name="names"/>[i] gets the name with ID <paramref name="nameIds"/>[i], or null.
    /// </summary>
    public void Get(ReadOnlySpan<int> nameIds, Span<string?> names)
    {
        names.Clear();
        if (_table.Length < 6 || nameIds.IsEmpty) return;
        var count = _table.U16(2);
        long storage = _table.U16(4);
        if (!_table.Contains(6, count * 12L)) return;
        var wanted = new Dictionary<int, Best>();
        foreach (var id in nameIds) wanted.TryAdd(id, default);
        for (var i = 0; i < count; i++)
        {
            var record = 6 + (12L * i);
            int nameId = _table.U16(record + 6);
            if (!wanted.TryGetValue(nameId, out var best)) continue;
            var platform = _table.U16(record);
            var rank = Rank(platform, _table.U16(record + 2), _table.U16(record + 4));
            if (rank <= best.Rank) continue;
            var at = storage + _table.U16(record + 10);
            var length = _table.U16(record + 8);
            if (!_table.Contains(at, length)) continue;
            wanted[nameId] = new Best(rank, at, length, platform == 1);
        }
        var decoded = new Dictionary<int, string?>(wanted.Count);
        for (var i = 0; i < nameIds.Length; i++)
        {
            var id = nameIds[i];
            if (!decoded.TryGetValue(id, out var name))
            {
                var best = wanted[id];
                if (best.Rank > 0)
                {
                    var bytes = _table.Slice(best.At, best.Length).Span;
                    name = best.Mac ? DecodeMacRoman(bytes) : Encoding.BigEndianUnicode.GetString(bytes[..(bytes.Length & ~1)]);
                }
                decoded[id] = name;
            }
            names[i] = name;
        }
    }

    /// <summary>How much a record's encoding is preferred: 0 for one this cannot decode.</summary>
    private static int Rank(int platform, int encoding, int language) => (platform, encoding) switch
    {
        (3, 1 or 10) => language == 0x409 ? 5 : (language & 0x3FF) == 0x09 ? 4 : 2,
        (0, _) => 3,
        (1, 0) when language == 0 => 1,
        _ => 0,
    };

    private readonly record struct Best(int Rank, long At, long Length, bool Mac);

    private static string DecodeMacRoman(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++) chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : MacRomanHigh[bytes[i] - 0x80];
        return new string(chars);
    }
}
