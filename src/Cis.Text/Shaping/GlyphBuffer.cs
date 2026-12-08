namespace Cis.Text;

/// <summary>Flags kept in the low bits of <see cref="GlyphInfo.Mask"/>, below the feature bits.</summary>
internal static class GlyphFlags
{
    /// <summary>Breaking the text before this glyph's cluster and shaping each side separately could give different glyphs.</summary>
    public const uint UnsafeToBreak = 0x1;

    /// <summary>Concatenating separately shaped text at this glyph's cluster could give different glyphs.</summary>
    public const uint UnsafeToConcat = 0x2;

    /// <summary>A tatweel may be inserted before this glyph's cluster (Arabic justification).</summary>
    public const uint SafeToInsertTatweel = 0x4;

    /// <summary>All the flags.</summary>
    public const uint Defined = 0x7;
}

/// <summary>Bits of <see cref="GlyphInfo.UnicodeProps"/>: the general category, flags, and a byte whose meaning depends on the category.</summary>
internal static class UnicodeProps
{
    public const ushort GeneralCategory = 0x001F;
    public const ushort Ignorable = 0x0020;
    /// <summary>A default ignorable that stays visible to substitutions (CGJ, Mongolian free variation selectors, tags).</summary>
    public const ushort Hidden = 0x0040;
    /// <summary>The character continues the grapheme before it.</summary>
    public const ushort Continuation = 0x0080;
    // For format characters (Cf), the high byte holds:
    public const ushort Zwj = 0x0100;
    public const ushort Zwnj = 0x0200;
    public const ushort VariationSelector = 0x0400;
    /// <summary>A glyph a <c>morx</c> subtable deleted (replaced with glyph 0xFFFF), removed once substitution is over.</summary>
    public const ushort AatDeleted = 0x0800;
    // For marks the high byte holds the modified combining class; for spaces (Zs), the space fallback type.
}

/// <summary>Glyph properties from GDEF (or guessed from Unicode), and what substitutions did to the glyph.</summary>
internal static class GlyphProps
{
    public const ushort BaseGlyph = 0x02;
    public const ushort Ligature = 0x04;
    public const ushort Mark = 0x08;
    /// <summary>The glyph came from a substitution.</summary>
    public const ushort Substituted = 0x10;
    /// <summary>The glyph came from a ligature substitution.</summary>
    public const ushort Ligated = 0x20;
    /// <summary>The glyph is one of several a multiple substitution produced.</summary>
    public const ushort Multiplied = 0x40;
    /// <summary>The bits a glyph keeps when its class is reassigned.</summary>
    public const ushort Preserve = Substituted | Ligated | Multiplied;
}

/// <summary>One entry of a <see cref="GlyphBuffer"/>: a character before glyph mapping, a glyph after it.</summary>
internal struct GlyphInfo
{
    /// <summary>The code point, or after mapping the glyph id.</summary>
    public int Codepoint;
    /// <summary>The features enabled for this glyph, and <see cref="GlyphFlags"/> in the low bits.</summary>
    public uint Mask;
    /// <summary>The UTF-16 offset in the text of the first character the glyph came from.</summary>
    public int Cluster;
    public ushort UnicodeProps;
    public ushort GlyphProps;
    /// <summary>The ligature id (high 3 bits) and the component index, or for a ligature its component count.</summary>
    public byte LigatureProps;
    /// <summary>The syllable a shaper put the glyph in; lookups don't match across syllables.</summary>
    public byte Syllable;
    /// <summary>
    /// Data the script's shaper keeps per glyph (the Arabic joining form, the Hangul jamo feature, the position of a
    /// character in an Indic syllable).
    /// </summary>
    public byte ShaperData;
    /// <summary>The category of the character in the script shaper's syllable machine (<see cref="SyllableMachine"/>).</summary>
    public byte ShaperCategory;
    /// <summary>The glyph for the character, while the text is normalized.</summary>
    public int NormalizedGlyph;

    public readonly GeneralCategory GeneralCategory => (GeneralCategory)(UnicodeProps & Text.UnicodeProps.GeneralCategory);

    /// <summary>Sets the general category, clearing the high byte, whose meaning depends on the category (as HarfBuzz does).</summary>
    public void SetGeneralCategory(GeneralCategory category) =>
        UnicodeProps = (ushort)((int)category | (UnicodeProps & (0xFF & ~Text.UnicodeProps.GeneralCategory)));

    public readonly bool IsUnicodeMark => GeneralCategory is GeneralCategory.SpacingMark or GeneralCategory.EnclosingMark or GeneralCategory.NonspacingMark;

    /// <summary>The combining class for ordering marks (<see cref="ShapingCharacters.ModifiedCombiningClass"/>), 0 for anything but a mark.</summary>
    public readonly int ModifiedCombiningClass => IsUnicodeMark ? UnicodeProps >> 8 : 0;

    public void SetModifiedCombiningClass(int value)
    {
        if (IsUnicodeMark) UnicodeProps = (ushort)((value << 8) | (UnicodeProps & 0xFF));
    }

    public readonly bool IsUnicodeSpace => GeneralCategory == GeneralCategory.SpaceSeparator;

    public readonly SpaceFallback SpaceFallback => IsUnicodeSpace ? (SpaceFallback)(UnicodeProps >> 8) : SpaceFallback.NotSpace;

    public void SetSpaceFallback(SpaceFallback type)
    {
        if (IsUnicodeSpace) UnicodeProps = (ushort)(((int)type << 8) | (UnicodeProps & 0xFF));
    }

    public readonly bool IsFormat => GeneralCategory == GeneralCategory.Format;

    public readonly bool IsZwnj => IsFormat && (UnicodeProps & Text.UnicodeProps.Zwnj) != 0;

    public readonly bool IsZwj => IsFormat && (UnicodeProps & Text.UnicodeProps.Zwj) != 0;

    public readonly bool IsVariationSelector => IsFormat && (UnicodeProps & Text.UnicodeProps.VariationSelector) != 0;

    /// <summary>Whether a <c>morx</c> subtable deleted the glyph.</summary>
    public readonly bool IsAatDeleted => IsFormat && (UnicodeProps & Text.UnicodeProps.AatDeleted) != 0;

    /// <summary>Marks the glyph deleted by a <c>morx</c> subtable: a hidden format character, no longer a joiner or variation selector.</summary>
    public void SetAatDeleted()
    {
        SetGeneralCategory(GeneralCategory.Format);
        UnicodeProps |= Text.UnicodeProps.AatDeleted | Text.UnicodeProps.Hidden;
    }

    /// <summary>
    /// Marks a variation selector the font has no glyph for, so that it can be replaced by an invisible glyph after
    /// substitutions; or returns it to what it was.
    /// </summary>
    public void SetVariationSelector(bool customize)
    {
        if (customize)
        {
            SetGeneralCategory(GeneralCategory.Format);
            UnicodeProps |= Text.UnicodeProps.VariationSelector;
        }
        else
        {
            SetGeneralCategory(GeneralCategory.NonspacingMark);
        }
    }

    /// <summary>A default ignorable character still standing for itself (not substituted).</summary>
    public readonly bool IsDefaultIgnorable => (UnicodeProps & Text.UnicodeProps.Ignorable) != 0 && !IsSubstituted;

    public void ClearDefaultIgnorable() => UnicodeProps &= unchecked((ushort)~Text.UnicodeProps.Ignorable);

    public readonly bool IsHidden => (UnicodeProps & Text.UnicodeProps.Hidden) != 0;

    public void Unhide() => UnicodeProps &= unchecked((ushort)~Text.UnicodeProps.Hidden);

    public readonly bool IsContinuation => (UnicodeProps & Text.UnicodeProps.Continuation) != 0;

    public void SetContinuation() => UnicodeProps |= Text.UnicodeProps.Continuation;

    public void ResetContinuation() => UnicodeProps &= unchecked((ushort)~Text.UnicodeProps.Continuation);

    public readonly bool IsBaseGlyph => (GlyphProps & Text.GlyphProps.BaseGlyph) != 0;

    public readonly bool IsLigature => (GlyphProps & Text.GlyphProps.Ligature) != 0;

    public readonly bool IsMark => (GlyphProps & Text.GlyphProps.Mark) != 0;

    public readonly bool IsSubstituted => (GlyphProps & Text.GlyphProps.Substituted) != 0;

    public readonly bool IsLigated => (GlyphProps & Text.GlyphProps.Ligated) != 0;

    public readonly bool IsMultiplied => (GlyphProps & Text.GlyphProps.Multiplied) != 0;

    public readonly bool IsLigatedAndDidntMultiply => IsLigated && !IsMultiplied;

    /// <summary>Forgets that a substitution replaced the glyph, so that a later step sees whether one does again.</summary>
    public void ClearSubstituted() => GlyphProps &= unchecked((ushort)~Text.GlyphProps.Substituted);

    /// <summary>Forgets that the glyph came from a ligature or a multiple substitution, as if it were the character's own.</summary>
    public void ClearLigatedAndMultiplied() => GlyphProps &= unchecked((ushort)~(Text.GlyphProps.Ligated | Text.GlyphProps.Multiplied));

    // Ligature properties. When a ligature forms, it and the marks between its components get a new ligature id; the
    // ligature keeps its component count, and each mark the component it follows (1-based). Marks after the last
    // component get the ligature id and the last component. A multiple substitution gives its glyphs ligature id 0
    // and components 0, 1, 2, ...; GPOS attaches marks to the first of them.
    private const int IsLigatureBase = 0x10;

    public void ClearLigatureProps() => LigatureProps = 0;

    public void SetLigaturePropsForLigature(int id, int components) => LigatureProps = (byte)((id << 5) | IsLigatureBase | (components & 0x0F));

    public void SetLigaturePropsForMark(int id, int component) => LigatureProps = (byte)((id << 5) | (component & 0x0F));

    public void SetLigaturePropsForComponent(int component) => SetLigaturePropsForMark(0, component);

    public readonly int LigatureId => LigatureProps >> 5;

    private readonly bool IsLigatedInternal => (LigatureProps & IsLigatureBase) != 0;

    public readonly int LigatureComponent => IsLigatedInternal ? 0 : LigatureProps & 0x0F;

    public readonly int LigatureComponentCount => IsLigature && IsLigatedInternal ? LigatureProps & 0x0F : 1;

    /// <summary>
    /// The components this glyph adds to a ligature it joins: the pieces of a multiple substitution after the first
    /// belong to the first's component.
    /// </summary>
    public readonly int LigatureComponentCountInLigation => IsMultiplied && LigatureComponent != 0 ? 0 : LigatureComponentCount;
}

/// <summary>Where a glyph goes, in font units with y up, and what it is attached to.</summary>
internal struct GlyphPosition
{
    public int XAdvance;
    public int YAdvance;
    public int XOffset;
    public int YOffset;
    /// <summary>The distance in the buffer to the glyph this one is attached to, or 0.</summary>
    public short AttachChain;
    public byte AttachType;
}

/// <summary>How a space character the font lacks is drawn: with the font's space glyph, and this width.</summary>
internal enum SpaceFallback : byte
{
    NotSpace = 0,
    Em = 1,
    Em2 = 2,
    Em3 = 3,
    Em4 = 4,
    Em5 = 5,
    Em6 = 6,
    Em16 = 16,
    Em4Of18 = 17,
    Space = 18,
    Figure = 19,
    Punctuation = 20,
    Narrow = 21,
}

/// <summary>
/// The text being shaped, as it turns from characters into positioned glyphs. A substitution reads the input array at
/// <see cref="Index"/> and writes to an output array, which <see cref="Sync"/> then makes the input; positioning works
/// in place. Ported from HarfBuzz's <c>hb_buffer_t</c>, whose behavior (cluster merging, unsafe-to-break flags,
/// limits) it keeps so that shaping matches HarfBuzz glyph for glyph.
/// </summary>
/// <remarks>
/// The arrays are reused from one shaping to the next. Growth is bounded by <see cref="MaxLength"/>, and the work of
/// one shaping by an operation budget, both proportional to the text; a font that would exceed them stops changing
/// the buffer (<see cref="Successful"/> turns false) but leaves it consistent.
/// </remarks>
internal sealed class GlyphBuffer
{
    private const int MaxLengthFactor = 256;
    private const int MaxLengthMinimum = 65536;
    private const int MaxOperationsFactor = 4096;
    private const int MaxOperationsMinimum = 65536;

    private GlyphInfo[] _info = new GlyphInfo[64];
    private GlyphInfo[] _outInfo = new GlyphInfo[64];
    private GlyphPosition[] _pos = new GlyphPosition[64];
    private bool _separateOutput;
    private byte _serial;
    private int[] _scratchIndices = [];

    /// <summary>The glyphs (the input array while a substitution runs).</summary>
    public GlyphInfo[] Info => _info;

    /// <summary>The output array while a substitution runs (the same array as <see cref="Info"/> until the output diverges).</summary>
    public GlyphInfo[] OutInfo => _separateOutput ? _outInfo : _info;

    public GlyphPosition[] Positions => _pos;

    /// <summary>The number of glyphs in the input.</summary>
    public int Length { get; private set; }

    /// <summary>The input position a substitution is at.</summary>
    public int Index;

    /// <summary>The number of glyphs in the output.</summary>
    public int OutLength { get; private set; }

    /// <summary>Whether a substitution is writing to the output.</summary>
    public bool HaveOutput { get; private set; }

    /// <summary>Whether the positions are in use (otherwise their array is free).</summary>
    public bool HavePositions { get; private set; }

    /// <summary>False once a limit was hit; the buffer then stops changing.</summary>
    public bool Successful { get; private set; } = true;

    public int MaxLength { get; private set; } = int.MaxValue;

    /// <summary>The remaining operation budget.</summary>
    public int MaxOperations;

    /// <summary>Facts about the text found while shaping, which let later steps skip work.</summary>
    public ScratchFlags Scratch;

    /// <summary>
    /// A digest of the glyphs in the buffer, or more: substitution adds each glyph it writes, so a lookup none of whose
    /// glyphs the digest may have is skipped whole.
    /// </summary>
    public GlyphDigest Digest;

    /// <summary>The state of the random feature's generator; every shaping starts from the same state, so it's repeatable.</summary>
    public uint RandomState = 1;

    /// <summary>The direction glyphs are laid out in (changed while shaping a run against its script's native direction).</summary>
    public TextDirection Direction;

    public Script Script;

    /// <summary>The paragraph starts at the beginning of the text.</summary>
    public bool BeginningOfText;

    /// <summary>The paragraph ends at the end of the text.</summary>
    public bool EndOfText;

    /// <summary>Characters before and after the text, for lookups that look across it (Arabic joining).</summary>
    public int PreContextLength;

    public int PostContextLength;

    private readonly int[] _preContext = new int[ContextLength];
    private readonly int[] _postContext = new int[ContextLength];

    /// <summary>How many characters of context the buffer keeps on each side.</summary>
    public const int ContextLength = 5;

    /// <summary>The most glyphs <see cref="SyllableEnd"/> takes as one syllable (HarfBuzz's <c>HB_MAX_SYLLABLE_LENGTH</c>).</summary>
    public const int MaxSyllableLength = 64;

    /// <summary>The character <paramref name="i"/> places before the text (0 is the nearest).</summary>
    public int PreContext(int i) => _preContext[i];

    /// <summary>The character <paramref name="i"/> places after the text (0 is the nearest).</summary>
    public int PostContext(int i) => _postContext[i];

    public ref GlyphInfo Current => ref _info[Index];

    public ref GlyphPosition CurrentPosition => ref _pos[Index];

    /// <summary>The last glyph of the output.</summary>
    public ref GlyphInfo Previous => ref OutInfo[OutLength > 0 ? OutLength - 1 : 0];

    public int BacktrackLength => HaveOutput ? OutLength : Index;

    public int LookaheadLength => Length - Index;

    /// <summary>Empties the buffer for new text and resets its state.</summary>
    public void Clear()
    {
        Length = 0;
        Index = 0;
        OutLength = 0;
        HaveOutput = false;
        HavePositions = false;
        _separateOutput = false;
        Successful = true;
        Scratch = ScratchFlags.None;
        PreContextLength = 0;
        PostContextLength = 0;
        BeginningOfText = false;
        EndOfText = false;
        _serial = 0;
        MaxLength = int.MaxValue;
        MaxOperations = int.MaxValue;
        RandomState = 1;
    }

    /// <summary>Adds a character at the end of the text.</summary>
    public void Add(int codepoint, int cluster)
    {
        EnsureCapacity(Length + 1);
        _info[Length] = new GlyphInfo { Codepoint = codepoint, Cluster = cluster };
        Length++;
    }

    public void AddPreContext(int codepoint) => _preContext[PreContextLength++] = codepoint;

    public void AddPostContext(int codepoint) => _postContext[PostContextLength++] = codepoint;

    /// <summary>How many glyphs shaping <paramref name="length"/> characters may make (HarfBuzz's limit).</summary>
    public static int MaxLengthFor(int length) => (int)Math.Min(int.MaxValue / 2, Math.Max((long)length * MaxLengthFactor, MaxLengthMinimum));

    /// <summary>Sets the limits for shaping the text now in the buffer.</summary>
    public void Enter()
    {
        _serial = 0;
        Scratch = ScratchFlags.None;
        MaxLength = MaxLengthFor(Length);
        MaxOperations = (int)Math.Min(int.MaxValue / 2, Math.Max((long)Length * MaxOperationsFactor, MaxOperationsMinimum));
    }

    /// <summary>A new ligature id, 1 to 7.</summary>
    public int AllocateLigatureId()
    {
        while (true)
        {
            _serial++;
            if (_serial == 0) _serial++;
            var id = _serial & 0x07;
            if (id != 0) return id;
        }
    }

    // --- Substitution: input to output ---

    public void ClearOutput()
    {
        HaveOutput = true;
        HavePositions = false;
        Index = 0;
        OutLength = 0;
        _separateOutput = false;
    }

    public void ClearPositions()
    {
        HaveOutput = false;
        HavePositions = true;
        OutLength = 0;
        _separateOutput = false;
        Array.Clear(_pos, 0, Length);
    }

    /// <summary>Copies the rest of the input to the output and makes the output the input.</summary>
    public bool Sync()
    {
        var result = false;
        if (Successful && NextGlyphs(Length - Index))
        {
            if (_separateOutput) (_info, _outInfo) = (_outInfo, _info);
            Length = OutLength;
            result = true;
        }
        HaveOutput = false;
        OutLength = 0;
        _separateOutput = false;
        Index = 0;
        return result;
    }

    /// <summary>Copies the current glyph to the output and moves on.</summary>
    public bool NextGlyph()
    {
        if (HaveOutput)
        {
            if (_separateOutput || OutLength != Index)
            {
                if (!EnsureOutput(OutLength + 1)) return false;
                OutInfo[OutLength] = _info[Index];
            }
            OutLength++;
        }
        Index++;
        return true;
    }

    /// <summary>Copies <paramref name="count"/> glyphs to the output and moves past them.</summary>
    public bool NextGlyphs(int count)
    {
        if (HaveOutput)
        {
            if (_separateOutput || OutLength != Index)
            {
                if (!EnsureOutput(OutLength + count)) return false;
                Array.Copy(_info, Index, OutInfo, OutLength, count);
            }
            OutLength += count;
        }
        Index += count;
        return true;
    }

    /// <summary>Moves past the current glyph without copying it.</summary>
    public void SkipGlyph() => Index++;

    /// <summary>Takes back the last glyph written to the output.</summary>
    public void RemoveLastOutput() => OutLength--;

    /// <summary>Replaces <paramref name="countIn"/> input glyphs with the glyphs given, which take the first one's properties.</summary>
    public bool ReplaceGlyphs(int countIn, ReadOnlySpan<int> glyphs)
    {
        if (!MakeRoomFor(countIn, glyphs.Length)) return false;
        MergeClusters(Index, Index + countIn);
        var original = Index < Length ? Current : Previous;
        var output = OutInfo;
        for (var i = 0; i < glyphs.Length; i++)
        {
            output[OutLength + i] = original;
            output[OutLength + i].Codepoint = glyphs[i];
        }
        Index += countIn;
        OutLength += glyphs.Length;
        return true;
    }

    public bool ReplaceGlyph(int glyph) => ReplaceGlyphs(1, [glyph]);

    /// <summary>Writes a glyph to the output with the current glyph's properties, without consuming input.</summary>
    public bool OutputGlyph(int glyph) => ReplaceGlyphs(0, [glyph]);

    public bool OutputInfo(GlyphInfo info)
    {
        if (!MakeRoomFor(0, 1)) return false;
        OutInfo[OutLength] = info;
        OutLength++;
        return true;
    }

    public bool CopyGlyph() => OutputInfo(Current);

    /// <summary>
    /// Moves the current position to output position <paramref name="i"/>: forward by copying input to the output,
    /// backward by returning output to the input.
    /// </summary>
    public bool MoveTo(int i)
    {
        if (!HaveOutput)
        {
            if ((uint)i > (uint)Length)
            {
                Fail();
                return false;
            }
            Index = i;
            return true;
        }
        if (!Successful) return false;
        // There are only so many glyphs to move over (HarfBuzz asserts this); asking for more is a bug that stops shaping.
        if ((uint)i > (uint)(OutLength + (Length - Index)))
        {
            Fail();
            return false;
        }

        if (OutLength < i)
        {
            var count = i - OutLength;
            if (!MakeRoomFor(count, count)) return false;
            if (!Spend(count)) return false;
            Array.Copy(_info, Index, OutInfo, OutLength, count);
            Index += count;
            OutLength += count;
        }
        else if (OutLength > i)
        {
            var count = OutLength - i;
            if (Index < count && !ShiftForward(count - Index)) return false;
            if (!Spend(count)) return false;
            Index -= count;
            OutLength -= count;
            Array.Copy(OutInfo, OutLength, _info, Index, count);
        }
        return true;
    }

    /// <summary>Deletes the current glyph, merging its cluster into a neighbor's so that no text is left without a glyph.</summary>
    public void DeleteGlyph()
    {
        var cluster = _info[Index].Cluster;
        var output = OutInfo;
        if ((Index + 1 < Length && cluster == _info[Index + 1].Cluster) || (OutLength > 0 && cluster == output[OutLength - 1].Cluster))
        {
            // The cluster survives.
        }
        else if (OutLength > 0)
        {
            // Merge the cluster backward.
            if (cluster < output[OutLength - 1].Cluster)
            {
                var mask = _info[Index].Mask;
                var oldCluster = output[OutLength - 1].Cluster;
                for (var i = OutLength; i > 0 && output[i - 1].Cluster == oldCluster; i--) SetCluster(ref output[i - 1], cluster, mask);
            }
        }
        else if (Index + 1 < Length)
        {
            // Merge the cluster forward.
            MergeClusters(Index, Index + 2);
        }
        SkipGlyph();
    }

    /// <summary>Deletes the glyphs <paramref name="filter"/> picks, in place (keeping positions), merging clusters as <see cref="DeleteGlyph"/> does.</summary>
    public void DeleteGlyphsInPlace(Func<GlyphInfo, bool> filter)
    {
        var j = 0;
        var count = Length;
        for (var i = 0; i < count; i++)
        {
            if (filter(_info[i]))
            {
                var cluster = _info[i].Cluster;
                if (i + 1 < count && cluster == _info[i + 1].Cluster) continue; // the cluster survives
                if (j > 0)
                {
                    if (cluster < _info[j - 1].Cluster)
                    {
                        var mask = _info[i].Mask;
                        var oldCluster = _info[j - 1].Cluster;
                        for (var k = j; k > 0 && _info[k - 1].Cluster == oldCluster; k--) SetCluster(ref _info[k - 1], cluster, mask);
                    }
                    continue;
                }
                if (i + 1 < count) MergeClusters(i, i + 2);
                continue;
            }
            if (j != i)
            {
                _info[j] = _info[i];
                _pos[j] = _pos[i];
            }
            j++;
        }
        Length = j;
    }

    // --- Clusters ---

    /// <summary>Gives the glyphs from <paramref name="start"/> to <paramref name="end"/> one cluster, the lowest of theirs, extended to whole clusters.</summary>
    public void MergeClusters(int start, int end)
    {
        if (end - start < 2) return;
        Spend(end - start);

        var cluster = _info[start].Cluster;
        for (var i = start + 1; i < end; i++) cluster = Math.Min(cluster, _info[i].Cluster);

        // Extend to the whole clusters at the ends.
        if (cluster != _info[end - 1].Cluster)
        {
            while (end < Length && _info[end - 1].Cluster == _info[end].Cluster) end++;
        }
        if (cluster != _info[start].Cluster)
        {
            while (Index < start && _info[start - 1].Cluster == _info[start].Cluster) start--;
        }

        // At the start of the input, the cluster continues in the output.
        if (Index == start && _info[start].Cluster != cluster)
        {
            var output = OutInfo;
            for (var i = OutLength; i > 0 && output[i - 1].Cluster == _info[start].Cluster; i--) SetCluster(ref output[i - 1], cluster);
        }
        for (var i = start; i < end; i++) SetCluster(ref _info[i], cluster);
    }

    /// <summary>As <see cref="MergeClusters"/>, for a range of the output.</summary>
    public void MergeOutClusters(int start, int end)
    {
        if (end - start < 2) return;
        Spend(end - start);
        var output = OutInfo;

        var cluster = output[start].Cluster;
        for (var i = start + 1; i < end; i++) cluster = Math.Min(cluster, output[i].Cluster);

        while (start > 0 && output[start - 1].Cluster == output[start].Cluster) start--;
        while (end < OutLength && output[end - 1].Cluster == output[end].Cluster) end++;

        // At the end of the output, the cluster continues in the input.
        if (end == OutLength)
        {
            for (var i = Index; i < Length && _info[i].Cluster == output[end - 1].Cluster; i++) SetCluster(ref _info[i], cluster);
        }
        for (var i = start; i < end; i++) SetCluster(ref output[i], cluster);
    }

    /// <summary>
    /// Merges the clusters into order where they aren't in it: rising from the first glyph to the last, or falling if
    /// <paramref name="falling"/>. The glyphs are cut only where every cluster before the cut lies wholly on one side
    /// of every cluster after it, so that no character's glyphs end up in two clusters; the glyphs between two cuts that
    /// have more than one cluster take one, the lowest, and are unsafe to break before if any of them was. Clusters
    /// already in order stay as they are, and nothing is allocated then.
    /// </summary>
    public void OrderClusters(bool falling)
    {
        var info = _info;
        var count = Length;
        var ordered = true;
        for (var i = 1; i < count && ordered; i++) ordered = falling ? info[i].Cluster <= info[i - 1].Cluster : info[i].Cluster >= info[i - 1].Cluster;
        if (ordered) return;

        // From each glyph to the last, the cluster nearest the start of the order: the lowest rising, the highest falling.
        var bounds = ScratchIndices(count);
        bounds[count - 1] = info[count - 1].Cluster;
        for (var i = count - 2; i >= 0; i--) bounds[i] = falling ? Math.Max(bounds[i + 1], info[i].Cluster) : Math.Min(bounds[i + 1], info[i].Cluster);

        // Everything before a block lies wholly on one side of it, so the block's own lowest and highest clusters
        // decide whether a cut after a glyph holds.
        var start = 0;
        int low = info[0].Cluster, high = low;
        for (var i = 0; i < count; i++)
        {
            low = Math.Min(low, info[i].Cluster);
            high = Math.Max(high, info[i].Cluster);
            if (i + 1 < count && !(falling ? low > bounds[i + 1] : high < bounds[i + 1])) continue;
            if (low != high)
            {
                uint flags = 0;
                for (var j = start; j <= i; j++) flags |= info[j].Mask & GlyphFlags.UnsafeToBreak;
                for (var j = start; j <= i; j++)
                {
                    info[j].Cluster = low;
                    info[j].Mask |= flags;
                }
            }
            start = i + 1;
            if (start < count) low = high = info[start].Cluster;
        }
    }

    /// <summary>
    /// Room for <paramref name="count"/> indices, kept by the buffer for reuse so that steady-state shaping allocates
    /// nothing: each caller uses it only until it returns, and none of the steps that use it call another.
    /// </summary>
    public Span<int> ScratchIndices(int count)
    {
        if (_scratchIndices.Length < count) _scratchIndices = new int[Math.Max(count, 2 * _scratchIndices.Length)];
        return _scratchIndices.AsSpan(0, count);
    }

    /// <summary>Merges the clusters of graphemes (the clusters are always graphemes here).</summary>
    public void MergeGraphemeClusters(int start, int end) => MergeClusters(start, end);

    private static void SetCluster(ref GlyphInfo info, int cluster, uint mask = 0)
    {
        if (info.Cluster != cluster) info.Mask = (info.Mask & ~GlyphFlags.Defined) | (mask & GlyphFlags.Defined);
        info.Cluster = cluster;
    }

    // --- Glyph flags ---

    /// <summary>Marks the clusters between <paramref name="start"/> and <paramref name="end"/> as unsafe to break between.</summary>
    public void UnsafeToBreak(int start, int end) => SetGlyphFlags(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, start, end, interior: true, fromOutBuffer: false);

    public void UnsafeToBreak() => SetGlyphFlags(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, 0, int.MaxValue, interior: true, fromOutBuffer: false);

    /// <summary>As <see cref="UnsafeToBreak(int, int)"/>, from output position <paramref name="start"/> to input position <paramref name="end"/>.</summary>
    public void UnsafeToBreakFromOutBuffer(int start, int end) => SetGlyphFlags(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, start, end, interior: true, fromOutBuffer: true);

    /// <summary>Unsafe-to-concat flags aren't produced: only unsafe-to-break is used, for reshaping at line breaks.</summary>
    public static void UnsafeToConcat(int start, int end)
    {
        _ = start;
        _ = end;
    }

    public static void UnsafeToConcatFromOutBuffer(int start, int end)
    {
        _ = start;
        _ = end;
    }

    /// <summary>Tatweel insertion points aren't produced; the places are only unsafe to break.</summary>
    public void SafeToInsertTatweel(int start, int end) => UnsafeToBreak(start, end);

    /// <remarks>
    /// The span's length is taken as HarfBuzz takes it, unsigned: from the output, whose end can be past the input's
    /// position once glyphs were added, a start past the end makes a span too long to flag.
    /// </remarks>
    private void SetGlyphFlags(uint mask, int start, int end, bool interior, bool fromOutBuffer)
    {
        if (end != int.MaxValue && (uint)(end - start) > 255) return;
        end = Math.Min(end, Length);
        if (interior && !fromOutBuffer && (uint)(end - start) < 2) return;

        if (!fromOutBuffer || !HaveOutput)
        {
            if (!interior)
            {
                for (var i = start; i < end; i++) _info[i].Mask |= mask;
            }
            else
            {
                var cluster = FindMinCluster(_info, start, end, int.MaxValue);
                SetGlyphFlags(_info, start, end, cluster, mask);
            }
        }
        else
        {
            var output = OutInfo;
            if (!interior)
            {
                for (var i = start; i < OutLength; i++) output[i].Mask |= mask;
                for (var i = Index; i < end; i++) _info[i].Mask |= mask;
            }
            else
            {
                var cluster = FindMinCluster(_info, Index, end, int.MaxValue);
                cluster = FindMinCluster(output, start, OutLength, cluster);
                SetGlyphFlags(output, start, OutLength, cluster, mask);
                SetGlyphFlags(_info, Index, end, cluster, mask);
            }
        }
    }

    private void SetGlyphFlags(GlyphInfo[] infos, int start, int end, int cluster, uint mask)
    {
        if (start == end) return;
        Spend(end - start);
        var first = infos[start].Cluster;
        var last = infos[end - 1].Cluster;
        if (cluster != first && cluster != last)
        {
            for (var i = start; i < end; i++)
            {
                if (cluster != infos[i].Cluster) infos[i].Mask |= mask;
            }
        }
        else if (cluster == first)
        {
            for (var i = end; start < i && infos[i - 1].Cluster != first; i--) infos[i - 1].Mask |= mask;
        }
        else
        {
            for (var i = start; i < end && infos[i].Cluster != last; i++) infos[i].Mask |= mask;
        }
    }

    private static int FindMinCluster(GlyphInfo[] infos, int start, int end, int cluster)
    {
        if (start == end) return cluster;
        // Clusters are monotone, so the minimum is at one end.
        return Math.Min(cluster, Math.Min(infos[start].Cluster, infos[end - 1].Cluster));
    }

    // --- Masks ---

    /// <summary>Recomputes <see cref="Digest"/> from the glyphs.</summary>
    public void UpdateDigest()
    {
        Digest = default;
        for (var i = 0; i < Length; i++) Digest.Add(_info[i].Codepoint);
    }

    /// <summary>Sets the bits of <paramref name="mask"/> to <paramref name="value"/> for glyphs whose cluster is in the range.</summary>
    public void SetMasks(uint value, uint mask, int clusterStart, int clusterEnd)
    {
        if (mask == 0) return;
        var notMask = ~mask;
        value &= mask;
        Spend(Length);
        if (clusterStart == 0 && clusterEnd == int.MaxValue)
        {
            for (var i = 0; i < Length; i++) _info[i].Mask = (_info[i].Mask & notMask) | value;
            return;
        }
        for (var i = 0; i < Length; i++)
        {
            if (clusterStart <= _info[i].Cluster && _info[i].Cluster < clusterEnd) _info[i].Mask = (_info[i].Mask & notMask) | value;
        }
    }

    public void AddMasks(uint mask)
    {
        for (var i = 0; i < Length; i++) _info[i].Mask |= mask;
    }

    // --- Order ---

    public void ReverseRange(int start, int end)
    {
        _info.AsSpan(start, end - start).Reverse();
        if (HavePositions) _pos.AsSpan(start, end - start).Reverse();
    }

    public void Reverse() => ReverseRange(0, Length);

    /// <summary>Reverses the order of the graphemes, keeping each one's characters in order.</summary>
    public void ReverseGraphemes()
    {
        if (Length == 0) return;
        var start = 0;
        int i;
        for (i = 1; i < Length; i++)
        {
            if (!_info[i].IsContinuation)
            {
                ReverseRange(start, i);
                start = i;
            }
        }
        ReverseRange(start, i);
        Reverse();
    }

    /// <summary>Reverses the order of the clusters, keeping each one's glyphs in order.</summary>
    public void ReverseClusters()
    {
        if (Length == 0) return;
        var start = 0;
        int i;
        for (i = 1; i < Length; i++)
        {
            if (_info[i - 1].Cluster != _info[i].Cluster)
            {
                ReverseRange(start, i);
                start = i;
            }
        }
        ReverseRange(start, i);
        Reverse();
    }

    /// <summary>The end of the cluster that starts at <paramref name="start"/>.</summary>
    public int ClusterEnd(int start)
    {
        var cluster = _info[start].Cluster;
        while (++start < Length && cluster == _info[start].Cluster)
        {
        }
        return start;
    }

    /// <summary>The end of the grapheme that starts at <paramref name="start"/>.</summary>
    public int GraphemeEnd(int start)
    {
        while (++start < Length && _info[start].IsContinuation)
        {
        }
        return start;
    }

    /// <summary>
    /// The end of the syllable that starts at <paramref name="start"/>: where the next glyph is in another, or at most
    /// <see cref="MaxSyllableLength"/> glyphs on, as HarfBuzz's <c>foreach_syllable</c> takes a longer one (a run of
    /// glyphs whose syllable is the same, say 0) as several.
    /// </summary>
    public int SyllableEnd(int start)
    {
        var syllable = _info[start].Syllable;
        var end = start + Math.Min(Length - start, MaxSyllableLength);
        while (++start < end && syllable == _info[start].Syllable)
        {
        }
        return start;
    }

    /// <summary>A stable insertion sort of a short range, merging the clusters of glyphs that move.</summary>
    public void Sort(int start, int end, Comparison<GlyphInfo> compare)
    {
        for (var i = start + 1; i < end; i++)
        {
            var j = i;
            while (j > start && compare(_info[j - 1], _info[i]) > 0) j--;
            if (i == j) continue;
            // Move item i to j, shifting those between.
            MergeClusters(j, i + 1);
            var t = _info[i];
            Array.Copy(_info, j, _info, j + 1, i - j);
            _info[j] = t;
        }
    }

    // --- Storage ---

    /// <summary>Stops the buffer from changing further, as when a limit is hit.</summary>
    public void Fail() => Successful = false;

    /// <summary>Charges <paramref name="operations"/> against the operation budget; false once it has run out.</summary>
    public bool Spend(int operations)
    {
        MaxOperations -= operations;
        if (MaxOperations < 0) Successful = false;
        return Successful;
    }

    /// <summary>Makes sure the output can take <paramref name="countOut"/> glyphs for <paramref name="countIn"/> input ones, splitting it from the input if it would overtake it.</summary>
    private bool MakeRoomFor(int countIn, int countOut)
    {
        if (!EnsureOutput(OutLength + countOut)) return false;
        if (!_separateOutput && OutLength + countOut > Index + countIn)
        {
            Array.Copy(_info, _outInfo, OutLength);
            _separateOutput = true;
        }
        return true;
    }

    /// <summary>Opens a gap of <paramref name="count"/> glyphs at the current position of the input.</summary>
    private bool ShiftForward(int count)
    {
        if (!EnsureCapacity(Length + count)) return false;
        if (!Spend(Length - Index)) return false;
        Array.Copy(_info, Index, _info, Index + count, Length - Index);
        if (Index + count > Length) Array.Clear(_info, Length, Index + count - Length);
        Length += count;
        Index += count;
        return true;
    }

    private bool EnsureOutput(int size) => EnsureCapacity(size);

    /// <summary>
    /// Sets the number of glyphs after the caller wrote them into <see cref="Info"/> and <see cref="Positions"/> directly,
    /// within the room <see cref="EnsureCapacity"/> made.
    /// </summary>
    public void SetLength(int length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)length, (uint)_info.Length, nameof(length));
        Length = length;
    }

    /// <summary>
    /// Gives up arrays a much longer text grew (see <see cref="TextBuffers"/>) before <paramref name="length"/> units of
    /// text are added, keeping them at least as long as they start.
    /// </summary>
    public void FitTo(int length)
    {
        if (!TextBuffers.Oversized<GlyphInfo>(_info.Length, length)) return;
        var capacity = Math.Max(64, length + (length >> 1) + 32);
        _info = new GlyphInfo[capacity];
        _outInfo = new GlyphInfo[capacity];
        _pos = new GlyphPosition[capacity];
    }

    /// <summary>Grows all three arrays to hold <paramref name="size"/> glyphs, within <see cref="MaxLength"/>.</summary>
    /// <remarks>
    /// The limit holds whether or not the arrays must grow. HarfBuzz checks it only when growing, so a buffer that an
    /// earlier, longer text grew lets a later one past it, and how far a font that multiplies glyphs without end gets
    /// depends on what was shaped before; here it never does.
    /// </remarks>
    public bool EnsureCapacity(int size)
    {
        if (size > MaxLength)
        {
            Successful = false;
            return false;
        }
        if (size < _info.Length) return true;
        if (!Successful) return false;
        var capacity = _info.Length;
        while (size >= capacity) capacity += (capacity >> 1) + 32;
        Array.Resize(ref _info, capacity);
        Array.Resize(ref _outInfo, capacity);
        Array.Resize(ref _pos, capacity);
        return true;
    }
}

/// <summary>Facts about the text in a <see cref="GlyphBuffer"/> that let shaping skip steps.</summary>
[Flags]
internal enum ScratchFlags
{
    None = 0,
    HasNonAscii = 1 << 0,
    HasDefaultIgnorables = 1 << 1,
    HasSpaceFallback = 1 << 2,
    HasGposAttachment = 1 << 3,
    HasCgj = 1 << 4,
    HasContinuations = 1 << 5,
    HasFractionSlash = 1 << 6,
    HasVariationSelectorFallback = 1 << 7,
    HasBrokenSyllable = 1 << 8,
    /// <summary>The Arabic shaper recorded glyphs that <c>stch</c> stretches.</summary>
    ArabicHasStretch = 1 << 9,
    /// <summary>A <c>morx</c> subtable deleted glyphs.</summary>
    AatHasDeleted = 1 << 10,
}
