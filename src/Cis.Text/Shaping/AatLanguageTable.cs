namespace Cis.Text;

/// <summary>
/// Apple's language tag table, <c>ltag</c>: the BCP 47 tags that <c>morx</c> feature records of the language tag
/// type name by index (a setting of n naming the tag at n - 1). Ported from HarfBuzz's <c>AAT::ltag</c>.
/// </summary>
/// <remarks>
/// The table is checked as HarfBuzz's sanitizer checks it (a version of at least 1, every string inside the table) and
/// treated as absent otherwise. Each tag is read as HarfBuzz reads it, at most 63 bytes, into its canonical language
/// (<see cref="LanguageTags.Canonical"/>); an index past the tags names the invalid language, which no run's matches.
/// </remarks>
internal sealed class AatLanguageTable
{
    private const int HeaderSize = 12, RangeSize = 4;

    /// <summary>HarfBuzz copies at most this many bytes of a tag before reading it.</summary>
    private const int MaxTagLength = 63;

    private readonly string?[] _languages;

    private AatLanguageTable(string?[] languages)
    {
        _languages = languages;
    }

    /// <summary>Reads the table; null when the face has none or it is malformed.</summary>
    public static AatLanguageTable? Read(FontBytes data)
    {
        if (data.Length < HeaderSize || data.U32(0) < 1) return null;
        var count = data.U32(8);
        var whole = new TableRange(0, data.Length);
        if (!whole.Contains(HeaderSize, count * (long)RangeSize)) return null;
        var languages = new string?[count];
        Span<char> tag = stackalloc char[MaxTagLength];
        for (var i = 0; i < count; i++)
        {
            var range = HeaderSize + (i * RangeSize);
            int offset = data.U16(range), length = data.U16(range + 2);
            if (!whole.Contains(offset, length)) return null;
            var read = Math.Min(length, MaxTagLength);
            for (var j = 0; j < read; j++) tag[j] = (char)data.U8(offset + j);
            languages[i] = LanguageTags.Canonical(tag[..read]);
        }
        return new AatLanguageTable(languages);
    }

    /// <summary>The language of the tag at <paramref name="index"/>; null (the invalid language) past the tags.</summary>
    public string? LanguageAt(int index) => (uint)index < (uint)_languages.Length ? _languages[index] : null;
}
