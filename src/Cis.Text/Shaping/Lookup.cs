namespace Cis.Text;

/// <summary>
/// A GSUB or GPOS lookup: its flags and subtables, read into the structures applying them uses. A subtable that is
/// malformed or of an unknown type is left out, as HarfBuzz drops what fails its checks.
/// </summary>
internal sealed class Lookup
{
    private const int SubstitutionExtension = 7;
    private const int PositioningExtension = 9;
    private const int ReverseChainSingle = 8;

    private readonly LookupSubtable[] _subtables;
    private readonly GlyphDigest[] _digests;

    private Lookup(int props, LookupSubtable[] subtables, bool isReverse)
    {
        Props = props;
        _subtables = subtables;
        IsReverse = isReverse;
        _digests = new GlyphDigest[subtables.Length];
        for (var i = 0; i < subtables.Length; i++)
        {
            subtables[i].AddCoverage(ref _digests[i]);
            Digest.Union(_digests[i]);
        }
    }

    /// <summary>The lookup flags, with the mark filtering set in the high 16 bits.</summary>
    public int Props { get; }

    /// <summary>A reverse chaining substitution, applied from the end of the text to the start, in place.</summary>
    public bool IsReverse { get; }

    /// <summary>The glyphs the lookup can start applying at, as a digest.</summary>
    public GlyphDigest Digest;

    public int SubtableCount => _subtables.Length;

    /// <summary>Applies the first subtable that applies at the current glyph.</summary>
    public bool ApplyOnce(ApplyContext c)
    {
        var glyph = c.Buffer.Current.Codepoint;
        for (var i = 0; i < _subtables.Length; i++)
        {
            if (_digests[i].MayHave(glyph) && _subtables[i].Apply(c)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a GSUB lookup would substitute <paramref name="glyphs"/> if they were all the input (HarfBuzz's
    /// <c>hb_ot_layout_lookup_would_substitute</c>): lookup flags, masks and glyph classes aside, some subtable takes
    /// exactly that sequence. A contextual rule counts on its input alone, ignoring what it would do; with
    /// <paramref name="zeroContext"/>, a chained rule that needs glyphs before or after it doesn't count. Asked only
    /// when the lookup's digest may have the first glyph, as HarfBuzz asks.
    /// </summary>
    public bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext)
    {
        if (glyphs.IsEmpty || !Digest.MayHave(glyphs[0])) return false;
        foreach (var subtable in _subtables)
        {
            if (subtable.WouldApply(glyphs, zeroContext)) return true;
        }
        return false;
    }

    public static Lookup? Read(LayoutReader reader, int offset, bool isPositioning)
    {
        var data = reader.Data;
        int type = data.U16(offset);
        int flag = data.U16(offset + 2);
        var count = data.U16(offset + 4);
        data.CheckArray(offset + 6, count, 2, "lookup");
        reader.Spend(count);
        var props = flag;
        if ((flag & LookupFlags.UseMarkFilteringSet) != 0) props |= data.U16(offset + 6 + (2 * count)) << 16;

        var extension = isPositioning ? PositioningExtension : SubstitutionExtension;
        var subtables = new List<LookupSubtable>(count);
        var extensionType = -1;
        for (var i = 0; i < count; i++)
        {
            var subtable = offset + data.U16(offset + 6 + (2 * i));
            var subtableType = type;
            if (type == extension)
            {
                // Every subtable of an extension lookup must extend the same type, which isn't the extension type.
                if (data.U16(subtable) != 1) return null;
                subtableType = data.U16(subtable + 2);
                if (subtableType == extension || (extensionType >= 0 && subtableType != extensionType)) return null;
                extensionType = subtableType;
                subtable = reader.Offset32(subtable, subtable + 4);
            }
            try
            {
                var read = isPositioning ? PositioningSubtables.Read(reader, subtableType, subtable) : SubstitutionSubtables.Read(reader, subtableType, subtable);
                if (read is not null) subtables.Add(read);
            }
            catch (InvalidFontException)
            {
                // Dropped; the lookup applies its other subtables.
            }
        }
        var isReverse = !isPositioning && (type == ReverseChainSingle || (type == extension && extensionType == ReverseChainSingle));
        return new Lookup(props, [.. subtables], isReverse);
    }
}

/// <summary>A subtable of a lookup, applied at the current glyph of the buffer.</summary>
internal abstract class LookupSubtable
{
    /// <summary>Applies the subtable at the current glyph; false when it doesn't apply there.</summary>
    public abstract bool Apply(ApplyContext c);

    /// <summary>Adds the glyphs the subtable can apply at to a digest.</summary>
    public abstract void AddCoverage(ref GlyphDigest digest);

    /// <summary>Whether the subtable would substitute exactly <paramref name="glyphs"/> (see <see cref="Lookup.WouldApply"/>); only GSUB's do.</summary>
    public virtual bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext) => false;

    /// <summary>Reads <paramref name="count"/> 16-bit values at <paramref name="at"/>.</summary>
    protected static ushort[] ReadArray(LayoutReader reader, int at, int count)
    {
        var data = reader.Data;
        data.CheckArray(at, count, 2, "lookup subtable");
        reader.Spend(count);
        var values = new ushort[count];
        for (var i = 0; i < count; i++) values[i] = data.U16(at + (2 * i));
        return values;
    }

    /// <summary>Reads the offsets of <paramref name="count"/> tables at <paramref name="at"/>, relative to <paramref name="baseOffset"/> (-1 for a null offset).</summary>
    protected static int[] ReadOffsets(LayoutReader reader, int baseOffset, int at, int count)
    {
        var data = reader.Data;
        data.CheckArray(at, count, 2, "lookup subtable");
        reader.Spend(count);
        var offsets = new int[count];
        for (var i = 0; i < count; i++)
        {
            var relative = data.U16(at + (2 * i));
            offsets[i] = relative == 0 ? -1 : baseOffset + relative;
        }
        return offsets;
    }
}
