namespace Cis.Text;

/// <summary>
/// A text's language as OpenType shaping sees it: the language system tags to look for in a font's script, in order
/// of preference, up to <see cref="MaxTags"/> (HarfBuzz's <c>HB_OT_MAX_TAGS_PER_LANGUAGE</c>). A font's GSUB and GPOS
/// use the first of them their script has, else its <c>dflt</c> language system, else the script's default; none, as
/// <see cref="Default"/> has, goes straight to <c>dflt</c>.
/// </summary>
internal readonly struct OpenTypeLanguage : IEquatable<OpenTypeLanguage>
{
    public const int MaxTags = 3;

    private readonly uint _first, _second, _third;

    private OpenTypeLanguage(ReadOnlySpan<uint> tags)
    {
        Count = tags.Length;
        if (tags.Length > 0) _first = tags[0];
        if (tags.Length > 1) _second = tags[1];
        if (tags.Length > 2) _third = tags[2];
    }

    /// <summary>No language: the default language system.</summary>
    public static OpenTypeLanguage Default => default;

    public int Count { get; }

    public uint this[int index] => (uint)index < (uint)Count
        ? index switch { 0 => _first, 1 => _second, _ => _third }
        : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>One language system tag; <see cref="Default"/> for 0.</summary>
    public static OpenTypeLanguage FromTag(uint tag) => tag == 0 ? default : new OpenTypeLanguage([tag]);

    /// <summary>The language systems for a BCP 47 language tag (see <see cref="LanguageTags"/>); <see cref="Default"/> for an empty one.</summary>
    public static OpenTypeLanguage FromBcp47(ReadOnlySpan<char> language)
    {
        Span<uint> tags = stackalloc uint[MaxTags];
        return new OpenTypeLanguage(tags[..LanguageTags.FromBcp47(language, tags)]);
    }

    public bool Equals(OpenTypeLanguage other) =>
        Count == other.Count && _first == other._first && _second == other._second && _third == other._third;

    public override bool Equals(object? obj) => obj is OpenTypeLanguage other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Count, _first, _second, _third);

    public override string ToString()
    {
        var tags = new string[Count];
        for (var i = 0; i < Count; i++) tags[i] = Tags.ToString(this[i]).TrimEnd();
        return Count == 0 ? "dflt" : string.Join(",", tags);
    }
}
