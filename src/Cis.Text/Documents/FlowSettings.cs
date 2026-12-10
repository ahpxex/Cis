namespace Cis.Text;

/// <summary>
/// How a <see cref="FlowDocument"/> is set: the fonts of its body text, headings and code, the body text's size, the
/// line height, and whether paragraphs are justified and hyphenated. The reader's choices, which the document leaves open.
/// </summary>
public sealed record FlowSettings
{
    private readonly float _size = 18;
    private readonly float _lineHeight = 1.5f;

    /// <summary>The families body text is set in, in order of preference; empty for the font source's default.</summary>
    public IReadOnlyList<string> BodyFamilies { get; init; } = [];

    /// <summary>The families headings are set in; empty for the body text's.</summary>
    public IReadOnlyList<string> HeadingFamilies { get; init; } = [];

    /// <summary>The families code and preformatted text are set in; empty for the body text's.</summary>
    public IReadOnlyList<string> MonospaceFamilies { get; init; } = [];

    /// <summary>The size of the body text, in logical units; the document's lengths are in ems of it.</summary>
    public float Size
    {
        get => _size;
        init => _size = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A size is positive and finite.");
    }

    /// <summary>The height of lines, as a multiple of their text's size, for blocks that don't set their own.</summary>
    public float LineHeight
    {
        get => _lineHeight;
        init => _lineHeight = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A line height is positive and finite.");
    }

    /// <summary>Whether paragraphs aligned to their start are justified instead (headings, captions and the rest stay as they are).</summary>
    public bool Justify { get; init; }

    /// <summary>
    /// Whether words in paragraphs and list items may break across lines with a hyphen where their language allows (see
    /// <see cref="TextLayout.Hyphenation"/>); headings, captions, code and tables' cells keep their words whole.
    /// </summary>
    public bool Hyphenate { get; init; }

    /// <summary>The families text in the <paramref name="role"/> font is set in.</summary>
    public IReadOnlyList<string> FamiliesOf(FontRole role) => role switch
    {
        FontRole.Heading when HeadingFamilies.Count > 0 => HeadingFamilies,
        FontRole.Monospace when MonospaceFamilies.Count > 0 => MonospaceFamilies,
        _ => BodyFamilies,
    };
}
