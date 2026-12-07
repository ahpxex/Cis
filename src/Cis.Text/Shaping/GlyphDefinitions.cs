namespace Cis.Text;

/// <summary>
/// The GDEF table: each glyph's class (base, ligature, mark, component), the mark attachment classes and mark glyph
/// sets that lookups filter marks by, and the variation store for GPOS values.
/// </summary>
/// <remarks>
/// Each part is read on its own; a malformed part reads as absent, as HarfBuzz drops what fails its checks.
/// </remarks>
internal sealed class GlyphDefinitions
{
    public static readonly GlyphDefinitions Empty = new();

    private const int BaseGlyphClass = 1;
    private const int LigatureGlyphClass = 2;
    private const int MarkGlyphClass = 3;

    private readonly ClassDefinition _glyphClasses = ClassDefinition.Empty;
    private readonly ClassDefinition _markAttachClasses = ClassDefinition.Empty;
    private readonly Coverage[] _markSets = [];

    private GlyphDefinitions()
    {
    }

    public GlyphDefinitions(FontBytes data, int axisCount)
    {
        if (data.Length < 12 || data.U16(0) != 1) return;
        var minor = data.U16(2);
        var reader = new LayoutReader(data);
        // A class definition of an unknown format classifies nothing but still counts as present, as in HarfBuzz;
        // one that is malformed counts as absent.
        var classes = Try(() => reader.Classes(0, 4));
        _glyphClasses = classes ?? ClassDefinition.Empty;
        HasGlyphClasses = data.U16(4) != 0 && classes is not null;
        _markAttachClasses = Try(() => reader.Classes(0, 10)) ?? ClassDefinition.Empty;
        if (minor >= 2 && data.Length >= 14) _markSets = Try(() => ReadMarkSets(reader, data.U16(12))) ?? [];
        if (minor >= 3 && data.Length >= 18 && axisCount > 0)
        {
            var store = data.U32(14);
            if (store != 0 && store < (uint)data.Length) VariationStore = Try(() => new ItemVariationStore(data.Slice(store), axisCount));
        }
    }

    /// <summary>Whether the font classifies its glyphs; when not, shaping guesses classes from the characters.</summary>
    public bool HasGlyphClasses { get; }

    /// <summary>The store that VariationIndex device tables in GPOS refer to.</summary>
    public ItemVariationStore? VariationStore { get; }

    public int MarkSetCount => _markSets.Length;

    /// <summary>The glyph's <see cref="GlyphProps"/> class bits; a mark also carries its attachment class in the high byte.</summary>
    public ushort PropsOf(int glyph) => _glyphClasses.ClassOf(glyph) switch
    {
        BaseGlyphClass => GlyphProps.BaseGlyph,
        LigatureGlyphClass => GlyphProps.Ligature,
        MarkGlyphClass => (ushort)(GlyphProps.Mark | (_markAttachClasses.ClassOf(glyph) << 8)),
        _ => 0,
    };

    public bool MarkSetCovers(int set, int glyph) => _markSets[set].Covers(glyph);

    private static Coverage[] ReadMarkSets(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        if (offset == 0 || data.U16(offset) != 1) return [];
        var count = data.U16(offset + 2);
        data.CheckArray(offset + 4, count, 4, "mark glyph set list");
        var sets = new Coverage[count];
        for (var i = 0; i < count; i++)
        {
            var relative = data.U32(offset + 4 + (4 * i));
            sets[i] = relative == 0 ? Coverage.Empty : Try(() => reader.CoverageAt(reader.Offset32(offset, offset + 4 + (4 * i)))) ?? Coverage.Empty;
        }
        return sets;
    }

    private static T? Try<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }
}
