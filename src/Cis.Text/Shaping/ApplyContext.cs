namespace Cis.Text;

/// <summary>Lookup flags (the low byte; the high byte is the mark attachment type).</summary>
internal static class LookupFlags
{
    public const int RightToLeft = 0x0001;
    public const int IgnoreBaseGlyphs = 0x0002;
    public const int IgnoreLigatures = 0x0004;
    public const int IgnoreMarks = 0x0008;
    public const int IgnoreFlags = 0x000E;
    public const int UseMarkFilteringSet = 0x0010;
    public const int MarkAttachmentType = 0xFF00;
}

/// <summary>What the values a rule matches glyphs against are: glyph ids, classes, or coverage tables.</summary>
internal enum MatchKind : byte
{
    None,
    Glyph,
    Class,
    Coverage,
}

/// <summary>The values a sequence of glyphs is matched against: <c>Values[Start..]</c> (or <c>Coverages[Start..]</c>).</summary>
internal readonly record struct MatchData(MatchKind Kind, ushort[]? Values, int Start, ClassDefinition? Classes, Coverage[]? Coverages)
{
    public static MatchData Glyphs(ushort[] values, int start) => new(MatchKind.Glyph, values, start, null, null);

    public static MatchData ClassesOf(ClassDefinition classes, ushort[] values, int start) => new(MatchKind.Class, values, start, classes, null);

    public static MatchData CoveragesOf(Coverage[] coverages, int start) => new(MatchKind.Coverage, null, start, null, coverages);

    /// <summary>Whether <paramref name="glyph"/> matches value <paramref name="index"/> (counted from the start of the arrays, not from <see cref="Start"/>).</summary>
    public bool Matches(int glyph, int index) => Kind switch
    {
        MatchKind.Glyph => glyph == Values![index],
        MatchKind.Class => Classes!.ClassOf(glyph) == Values![index],
        MatchKind.Coverage => Coverages![index].Covers(glyph),
        _ => false,
    };
}

/// <summary>A nested lookup of a contextual rule: the lookup to apply at the matched glyph <see cref="SequenceIndex"/>.</summary>
internal readonly record struct LookupRecord(ushort SequenceIndex, ushort LookupIndex);

/// <summary>
/// Walks the buffer from a position to the next (or previous) glyph a lookup can see: glyphs the lookup flags
/// ignore are skipped, and so are default ignorables the rule doesn't mention. Ported from HarfBuzz's
/// <c>skipping_iterator_t</c>.
/// </summary>
internal sealed class SkippingIterator(ApplyContext context)
{
    private const int MatchYes = 0;
    private const int MatchNo = 1;
    private const int MatchMaybe = 2;
    private const int SkipNo = 0;
    private const int SkipYes = 1;
    private const int SkipMaybe = 2;

    /// <summary>The position found (input positions forward, output positions backward).</summary>
    public int Index;

    private int _end;
    private int _lookupProps;
    private uint _mask;
    private bool _ignoreZwnj;
    private bool _ignoreZwj;
    private bool _ignoreHidden;
    private bool _perSyllable;
    private byte _syllable;
    private MatchData _data;
    private int _dataIndex;

    /// <summary>Sets the iterator up for the current lookup: <paramref name="contextMatch"/> for backtrack and lookahead.</summary>
    public void Init(bool contextMatch)
    {
        var c = context;
        _end = c.Buffer.Length;
        _data = default;
        _dataIndex = 0;
        _lookupProps = c.LookupProps;
        // GPOS ignores ZWNJ; GSUB context does if the lookup asks.
        _ignoreZwnj = c.IsPositioning || (contextMatch && c.AutoZwnj);
        _ignoreZwj = contextMatch || c.AutoZwj;
        _ignoreHidden = c.IsPositioning;
        _mask = contextMatch ? uint.MaxValue : c.LookupMask;
        _perSyllable = !c.IsPositioning && c.PerSyllable;
        _syllable = 0;
    }

    public void SetLookupProps(int lookupProps) => _lookupProps = lookupProps;

    /// <summary>Matches each glyph found against the next of <paramref name="data"/>'s values.</summary>
    public void SetMatch(in MatchData data)
    {
        _data = data;
        _dataIndex = data.Start;
    }

    /// <summary>Starts at input position <paramref name="start"/>, for <see cref="Next"/>.</summary>
    public void Reset(int start)
    {
        Index = start;
        _end = context.Buffer.Length;
        _syllable = context.Buffer.Current.Syllable;
    }

    /// <summary>Starts at output position <paramref name="start"/>, for <see cref="Previous"/>.</summary>
    public void ResetBack(int start)
    {
        Index = start;
        _syllable = context.Buffer.Current.Syllable;
    }

    /// <summary>Starts at <paramref name="start"/> keeping the match state.</summary>
    public void ResetFast(int start) => Index = start;

    /// <summary>Whether the glyph is skipped regardless of what it's matched against.</summary>
    public bool MaySkipYes(in GlyphInfo info) => MaySkip(info) == SkipYes;

    /// <summary>Whether the glyph could be skipped: yes, no, or only if it doesn't match.</summary>
    public bool MaySkipAtAll(in GlyphInfo info) => MaySkip(info) != SkipNo;

    /// <summary>How the glyph matches: <see cref="IteratorMatch"/>.</summary>
    public IteratorMatch Match(in GlyphInfo info)
    {
        var skip = MaySkip(info);
        if (skip == SkipYes) return IteratorMatch.Skip;
        var match = MayMatch(info);
        if (match == MatchYes || (match == MatchMaybe && skip == SkipNo)) return IteratorMatch.Match;
        if (skip == SkipNo) return IteratorMatch.NotMatch;
        return IteratorMatch.Skip;
    }

    /// <summary>Moves to the next glyph that matches; on failure <paramref name="unsafeTo"/> is where the search stopped.</summary>
    public bool Next(out int unsafeTo)
    {
        var info = context.Buffer.Info;
        var stop = _end - 1;
        while (Index < stop)
        {
            Index++;
            switch (Match(info[Index]))
            {
                case IteratorMatch.Match:
                    _dataIndex++;
                    unsafeTo = 0;
                    return true;
                case IteratorMatch.NotMatch:
                    unsafeTo = Index + 1;
                    return false;
            }
        }
        unsafeTo = _end;
        return false;
    }

    /// <summary>Moves to the previous glyph of the output that matches; on failure <paramref name="unsafeFrom"/> is where the search stopped.</summary>
    public bool Previous(out int unsafeFrom)
    {
        var info = context.Buffer.OutInfo;
        while (Index > 0)
        {
            Index--;
            switch (Match(info[Index]))
            {
                case IteratorMatch.Match:
                    _dataIndex++;
                    unsafeFrom = 0;
                    return true;
                case IteratorMatch.NotMatch:
                    unsafeFrom = Math.Max(1, Index) - 1;
                    return false;
            }
        }
        unsafeFrom = 0;
        return false;
    }

    private int MayMatch(in GlyphInfo info)
    {
        if ((info.Mask & _mask) == 0 || (_perSyllable && _syllable != 0 && _syllable != info.Syllable)) return MatchNo;
        if (_data.Kind == MatchKind.None) return MatchMaybe;
        return _data.Matches(info.Codepoint, _dataIndex) ? MatchYes : MatchNo;
    }

    private int MaySkip(in GlyphInfo info)
    {
        if (!context.CheckGlyphProperty(info, _lookupProps)) return SkipYes;
        if (info.IsDefaultIgnorable && (_ignoreZwnj || !info.IsZwnj) && (_ignoreZwj || !info.IsZwj) && (_ignoreHidden || !info.IsHidden))
            return SkipMaybe;
        return SkipNo;
    }
}

internal enum IteratorMatch : byte
{
    Match,
    NotMatch,
    Skip,
}

/// <summary>
/// The state of applying GSUB or GPOS lookups to a buffer, and the matching that subtables share: input, backtrack
/// and lookahead sequences, ligature formation, and the nested lookups of contextual rules. Ported from HarfBuzz's
/// <c>hb_ot_apply_context_t</c> and the functions around it, whose behavior it keeps exactly.
/// </summary>
/// <remarks>Reused from one shaping to the next; not thread-safe.</remarks>
internal sealed class ApplyContext
{
    /// <summary>How deeply contextual lookups may nest.</summary>
    public const int MaxNestingLevel = 64;

    /// <summary>The longest input sequence a rule may match.</summary>
    public const int MaxContextLength = 64;

    /// <summary>The largest value a feature can have (an alternate index; the random feature uses it).</summary>
    public const int MaxFeatureValue = 255;

    private readonly int[][] _matchPositionStack = new int[MaxNestingLevel + 2][];
    private int _depth;

    public ApplyContext()
    {
        InputIterator = new SkippingIterator(this);
        ContextIterator = new SkippingIterator(this);
        for (var i = 0; i < _matchPositionStack.Length; i++) _matchPositionStack[i] = new int[MaxContextLength];
        MatchPositions = _matchPositionStack[0];
    }

    public GlyphBuffer Buffer { get; private set; } = null!;

    /// <summary>The table whose lookups apply, which contextual rules recurse into; null for lookups made without one.</summary>
    public LayoutTable? Table { get; private set; }

    public GlyphDefinitions Definitions { get; private set; } = GlyphDefinitions.Empty;

    public bool IsPositioning { get; private set; }

    public bool HasGlyphClasses { get; private set; }

    /// <summary>The variation store's region scalars at the instance being shaped, or null at the default instance.</summary>
    public float[]? Scalars { get; private set; }

    public SkippingIterator InputIterator { get; }

    public SkippingIterator ContextIterator { get; }

    /// <summary>The positions of the glyphs the current rule matched (input positions, or output positions once applying).</summary>
    public int[] MatchPositions { get; private set; }

    public uint LookupMask = 1;
    public int LookupIndex = -1;
    public int LookupProps;
    public int NestingLevelLeft = MaxNestingLevel;
    public bool AutoZwnj = true;
    public bool AutoZwj = true;
    public bool PerSyllable;
    public bool Random;
    /// <summary>The syllable substituted glyphs get, or -1 to keep theirs.</summary>
    public int NewSyllables = -1;
    /// <summary>The base the last mark attached to, for mark-to-base positioning (-1 when unknown).</summary>
    public int LastBase = -1;
    public int LastBaseUntil;

    /// <summary>
    /// Starts applying the lookups of GSUB or GPOS (<paramref name="isPositioning"/>) to <paramref name="buffer"/>: those
    /// of <paramref name="table"/>, or, when the font lacks it, ones a shaper makes.
    /// </summary>
    public void Start(GlyphBuffer buffer, LayoutTable? table, bool isPositioning, GlyphDefinitions definitions, float[]? scalars)
    {
        Buffer = buffer;
        Table = table;
        Definitions = definitions;
        IsPositioning = isPositioning;
        HasGlyphClasses = definitions.HasGlyphClasses;
        Scalars = scalars;
        LookupMask = 1;
        LookupIndex = -1;
        LookupProps = 0;
        NestingLevelLeft = MaxNestingLevel;
        AutoZwnj = true;
        AutoZwj = true;
        PerSyllable = false;
        Random = false;
        NewSyllables = -1;
        LastBase = -1;
        LastBaseUntil = 0;
        _depth = 0;
        MatchPositions = _matchPositionStack[0];
        InitIterators();
    }

    public void InitIterators()
    {
        InputIterator.Init(contextMatch: false);
        ContextIterator.Init(contextMatch: true);
    }

    public void SetLookupMask(uint mask)
    {
        LookupMask = mask;
        LastBase = -1;
        LastBaseUntil = 0;
    }

    /// <summary>Sets the lookup flags (and mark filtering set in the high 16 bits); an invalid mark set is ignored.</summary>
    public void SetLookupProps(int props)
    {
        if ((props & LookupFlags.UseMarkFilteringSet) != 0 && (props >>> 16) >= Definitions.MarkSetCount) props &= ~LookupFlags.UseMarkFilteringSet;
        LookupProps = props;
        InitIterators();
    }

    /// <summary>
    /// Applies <paramref name="lookup"/> to the whole buffer under the current mask: forward through an output buffer
    /// (in place for positioning), or backward in place for a reverse chaining substitution.
    /// </summary>
    public void ApplyString(Lookup lookup)
    {
        var buffer = Buffer;
        if (buffer.Length == 0 || LookupMask == 0) return;
        SetLookupProps(lookup.Props);
        if (!lookup.IsReverse)
        {
            if (!IsPositioning) buffer.ClearOutput();
            buffer.Index = 0;
            ApplyForward(lookup);
            if (!IsPositioning) buffer.Sync();
        }
        else
        {
            buffer.Index = buffer.Length - 1;
            ApplyBackward(lookup);
        }
    }

    /// <summary>
    /// Applies a substitution lookup that isn't in the font (a shaper's fallback) under <paramref name="mask"/>, with the
    /// settings of a fresh context, as HarfBuzz applies these: ZWJ and ZWNJ skipped, nothing random, across syllables.
    /// </summary>
    public void ApplySynthesized(Lookup lookup, uint mask)
    {
        LookupIndex = -1;
        AutoZwj = true;
        AutoZwnj = true;
        Random = false;
        PerSyllable = false;
        SetLookupMask(mask);
        ApplyString(lookup);
    }

    private void ApplyForward(Lookup lookup)
    {
        var buffer = Buffer;
        while (buffer.Successful)
        {
            var info = buffer.Info;
            var j = buffer.Index;
            while (j < buffer.Length && !(lookup.Digest.MayHave(info[j].Codepoint) && (info[j].Mask & LookupMask) != 0 && CheckGlyphProperty(info[j], LookupProps))) j++;
            if (j > buffer.Index && !buffer.NextGlyphs(j - buffer.Index)) break;
            if (buffer.Index >= buffer.Length) break;
            if (!lookup.ApplyOnce(this)) buffer.NextGlyph();
        }
    }

    private void ApplyBackward(Lookup lookup)
    {
        var buffer = Buffer;
        do
        {
            ref var current = ref buffer.Current;
            if (lookup.Digest.MayHave(current.Codepoint) && (current.Mask & LookupMask) != 0 && CheckGlyphProperty(current, LookupProps)) lookup.ApplyOnce(this);
            // A reverse lookup doesn't move the position itself.
            buffer.Index--;
        }
        while (buffer.Index >= 0);
    }

    /// <summary>
    /// The next number of the random feature's generator: minstd_rand as HarfBuzz computes it, in 32-bit arithmetic
    /// whose product wraps around before the remainder is taken.
    /// </summary>
    public uint NextRandom()
    {
        Buffer.RandomState = unchecked(Buffer.RandomState * 48271u) % 2147483647u;
        return Buffer.RandomState;
    }

    /// <summary>Whether a lookup with <paramref name="matchProps"/> sees the glyph.</summary>
    public bool CheckGlyphProperty(in GlyphInfo info, int matchProps)
    {
        int glyphProps = info.GlyphProps;
        // A ligature, say, isn't seen by a lookup that ignores ligatures.
        if ((glyphProps & matchProps & LookupFlags.IgnoreFlags) != 0) return false;
        if ((glyphProps & GlyphProps.Mark) != 0)
        {
            if ((matchProps & LookupFlags.UseMarkFilteringSet) != 0) return Definitions.MarkSetCovers(matchProps >>> 16, info.Codepoint);
            if ((matchProps & LookupFlags.MarkAttachmentType) != 0) return (matchProps & LookupFlags.MarkAttachmentType) == (glyphProps & LookupFlags.MarkAttachmentType);
        }
        return true;
    }

    /// <summary>Applies lookup <paramref name="lookupIndex"/> at the current position, for a contextual rule.</summary>
    public bool Recurse(int lookupIndex)
    {
        if (NestingLevelLeft == 0)
        {
            Buffer.Fail();
            return false;
        }
        if (!Buffer.Spend(1)) return false;

        var lookup = Table?.GetLookup(lookupIndex);
        NestingLevelLeft--;
        var savedProps = LookupProps;
        var savedIndex = LookupIndex;
        var savedPositions = MatchPositions;
        LookupIndex = lookupIndex;
        SetLookupProps(lookup?.Props ?? 0);
        MatchPositions = _matchPositionStack[++_depth];

        var applied = lookup is not null && lookup.ApplyOnce(this);

        MatchPositions = savedPositions;
        _depth--;
        LookupIndex = savedIndex;
        SetLookupProps(savedProps);
        NestingLevelLeft++;
        return applied;
    }

    // --- Glyph replacement, keeping glyph classes up to date ---

    public void ReplaceGlyph(int glyph)
    {
        SetGlyphClass(glyph, 0, ligature: false, component: false);
        Buffer.ReplaceGlyph(glyph);
    }

    public void ReplaceGlyphInPlace(int glyph)
    {
        SetGlyphClass(glyph, 0, ligature: false, component: false);
        Buffer.Current.Codepoint = glyph;
    }

    public void ReplaceGlyphWithLigature(int glyph, int classGuess)
    {
        SetGlyphClass(glyph, classGuess, ligature: true, component: false);
        Buffer.ReplaceGlyph(glyph);
    }

    public void OutputGlyphForComponent(int glyph, int classGuess)
    {
        SetGlyphClass(glyph, classGuess, ligature: false, component: true);
        Buffer.OutputGlyph(glyph);
    }

    private void SetGlyphClass(int glyph, int classGuess, bool ligature, bool component)
    {
        Buffer.Digest.Add(glyph);
        ref var current = ref Buffer.Current;
        if (NewSyllables != -1) current.Syllable = (byte)NewSyllables;
        var props = current.GlyphProps | GlyphProps.Substituted;
        if (ligature)
        {
            props |= GlyphProps.Ligated;
            // As Uniscribe does, a ligature forgives an earlier multiplication.
            props &= ~GlyphProps.Multiplied;
        }
        if (component) props |= GlyphProps.Multiplied;
        if (HasGlyphClasses) props = (props & GlyphProps.Preserve) | Definitions.PropsOf(glyph);
        else if (classGuess != 0) props = (props & GlyphProps.Preserve) | classGuess;
        current.GlyphProps = (ushort)props;
    }

    // --- Matching sequences ---

    /// <summary>
    /// Matches the rest of an input sequence of <paramref name="count"/> glyphs (the first is the current glyph) and
    /// records their positions in <see cref="MatchPositions"/>. Marks attached to different ligature components
    /// don't form a sequence.
    /// </summary>
    public bool MatchInput(int count, in MatchData input, out int endPosition, out int totalComponentCount)
    {
        var buffer = Buffer;
        totalComponentCount = 0;
        if (count == 1)
        {
            endPosition = buffer.Index + 1;
            MatchPositions[0] = buffer.Index;
            totalComponentCount = buffer.Current.LigatureComponentCount;
            return true;
        }
        if (count > MaxContextLength)
        {
            endPosition = 0;
            return false;
        }

        var iterator = InputIterator;
        iterator.Reset(buffer.Index);
        iterator.SetMatch(input);

        var firstId = buffer.Current.LigatureId;
        var firstComponent = buffer.Current.LigatureComponent;
        const int NotChecked = 0, MayNotSkip = 1, MaySkip = 2;
        var ligatureBase = NotChecked;
        for (var i = 1; i < count; i++)
        {
            if (!iterator.Next(out var unsafeTo))
            {
                endPosition = unsafeTo;
                return false;
            }
            MatchPositions[i] = iterator.Index;
            ref readonly var info = ref buffer.Info[iterator.Index];
            var thisId = info.LigatureId;
            var thisComponent = info.LigatureComponent;
            if (firstId != 0 && firstComponent != 0)
            {
                // A sequence that starts on a mark attached to a ligature component continues only on marks attached
                // to the same component...
                if (firstId != thisId || firstComponent != thisComponent)
                {
                    // ...unless that ligature is itself ignored by the lookup.
                    if (ligatureBase == NotChecked)
                    {
                        var found = false;
                        var output = buffer.OutInfo;
                        var j = buffer.OutLength;
                        while (j > 0 && output[j - 1].LigatureId == firstId)
                        {
                            if (output[j - 1].LigatureComponent == 0)
                            {
                                j--;
                                found = true;
                                break;
                            }
                            j--;
                        }
                        ligatureBase = found && iterator.MaySkipYes(output[j]) ? MaySkip : MayNotSkip;
                    }
                    if (ligatureBase == MayNotSkip)
                    {
                        endPosition = 0;
                        return false;
                    }
                }
            }
            else
            {
                // Otherwise no glyph of it may be attached to a ligature component, except the first glyph's own.
                if (thisId != 0 && thisComponent != 0 && thisId != firstId)
                {
                    endPosition = 0;
                    return false;
                }
            }
            totalComponentCount += info.LigatureComponentCountInLigation;
        }

        endPosition = iterator.Index + 1;
        totalComponentCount += buffer.Current.LigatureComponentCount;
        MatchPositions[0] = buffer.Index;
        return true;
    }

    /// <summary>
    /// Replaces the glyphs <see cref="MatchInput"/> matched with <paramref name="ligature"/>, giving the marks between
    /// and after them the ligature's id and the component they follow.
    /// </summary>
    public void LigateInput(int count, int matchEnd, int ligature, int totalComponentCount)
    {
        var buffer = Buffer;
        buffer.MergeClusters(buffer.Index, matchEnd);

        // A base and marks ligate into a base, so following marks still attach to it; marks ligate into a mark that
        // keeps its ligature id, so it can still attach to an earlier ligature.
        var isBaseLigature = buffer.Info[MatchPositions[0]].IsBaseGlyph;
        var isMarkLigature = buffer.Info[MatchPositions[0]].IsMark;
        for (var i = 1; i < count; i++)
        {
            if (!buffer.Info[MatchPositions[i]].IsMark)
            {
                isBaseLigature = false;
                isMarkLigature = false;
                break;
            }
        }
        var isLigature = !isBaseLigature && !isMarkLigature;
        var classGuess = isLigature ? GlyphProps.Ligature : 0;
        var ligatureId = isLigature ? buffer.AllocateLigatureId() : 0;
        var lastId = buffer.Current.LigatureId;
        var lastComponentCount = buffer.Current.LigatureComponentCount;
        var componentsSoFar = lastComponentCount;

        if (isLigature)
        {
            buffer.Current.SetLigaturePropsForLigature(ligatureId, totalComponentCount);
            if (buffer.Current.GeneralCategory == GeneralCategory.NonspacingMark) buffer.Current.SetGeneralCategory(GeneralCategory.OtherLetter);
        }
        ReplaceGlyphWithLigature(ligature, classGuess);

        for (var i = 1; i < count; i++)
        {
            while (buffer.Index < MatchPositions[i] && buffer.Successful)
            {
                if (isLigature)
                {
                    var thisComponent = buffer.Current.LigatureComponent;
                    if (thisComponent == 0) thisComponent = lastComponentCount;
                    var newComponent = componentsSoFar - lastComponentCount + Math.Min(thisComponent, lastComponentCount);
                    buffer.Current.SetLigaturePropsForMark(ligatureId, newComponent);
                }
                buffer.NextGlyph();
            }
            lastId = buffer.Current.LigatureId;
            lastComponentCount = buffer.Current.LigatureComponentCountInLigation;
            componentsSoFar += lastComponentCount;
            // Skip the component itself.
            buffer.Index++;
        }

        if (!isMarkLigature && lastId != 0)
        {
            // Re-number the marks following.
            for (var i = buffer.Index; i < buffer.Length; i++)
            {
                if (lastId != buffer.Info[i].LigatureId) break;
                var thisComponent = buffer.Info[i].LigatureComponent;
                if (thisComponent == 0) break;
                var newComponent = componentsSoFar - lastComponentCount + Math.Min(thisComponent, lastComponentCount);
                buffer.Info[i].SetLigaturePropsForMark(ligatureId, newComponent);
            }
        }
    }

    /// <summary>Matches <paramref name="count"/> glyphs before the current one, nearest first; <paramref name="matchStart"/> is the output position reached.</summary>
    public bool MatchBacktrack(int count, in MatchData backtrack, out int matchStart)
    {
        if (count == 0)
        {
            matchStart = Buffer.BacktrackLength;
            return true;
        }
        var iterator = ContextIterator;
        iterator.ResetBack(Buffer.BacktrackLength);
        iterator.SetMatch(backtrack);
        for (var i = 0; i < count; i++)
        {
            if (!iterator.Previous(out var unsafeFrom))
            {
                matchStart = unsafeFrom;
                return false;
            }
        }
        matchStart = iterator.Index;
        return true;
    }

    /// <summary>Matches <paramref name="count"/> glyphs from input position <paramref name="startIndex"/>; <paramref name="endIndex"/> is where it ended.</summary>
    public bool MatchLookahead(int count, in MatchData lookahead, int startIndex, out int endIndex)
    {
        if (count == 0)
        {
            endIndex = startIndex;
            return true;
        }
        var iterator = ContextIterator;
        iterator.Reset(startIndex - 1);
        iterator.SetMatch(lookahead);
        for (var i = 0; i < count; i++)
        {
            if (!iterator.Next(out var unsafeTo))
            {
                endIndex = unsafeTo;
                return false;
            }
        }
        endIndex = iterator.Index + 1;
        return true;
    }

    /// <summary>
    /// Applies a rule's nested lookups to the glyphs <see cref="MatchInput"/> matched (<paramref name="count"/> of
    /// them, ending at <paramref name="matchEnd"/>), following them as nested lookups add and remove glyphs.
    /// </summary>
    public void ApplyLookups(int count, LookupRecord[] records, int recordStart, int recordCount, int matchEnd)
    {
        var buffer = Buffer;
        var positions = MatchPositions;

        // Positions are distances from the start of the output.
        var backtrack = buffer.BacktrackLength;
        var end = backtrack + matchEnd - buffer.Index;
        var delta = backtrack - buffer.Index;
        for (var j = 0; j < count; j++) positions[j] += delta;

        for (var i = 0; i < recordCount && buffer.Successful; i++)
        {
            var record = records[recordStart + i];
            int index = record.SequenceIndex;
            if (index >= count) continue;

            var originalLength = buffer.BacktrackLength + buffer.LookaheadLength;
            // Earlier nested lookups may have deleted many glyphs.
            if (positions[index] >= originalLength) continue;
            if (!buffer.MoveTo(positions[index])) break;
            if (buffer.MaxOperations <= 0) break;

            if (!Recurse(record.LookupIndex)) continue;

            var newLength = buffer.BacktrackLength + buffer.LookaheadLength;
            delta = newLength - originalLength;
            if (delta == 0) continue;

            // The nested lookup changed the number of glyphs: assume that glyphs were added right after the current
            // position, or that positions after it were removed.
            end += delta;
            if (end < positions[index])
            {
                // Never rewind past the current position.
                delta += positions[index] - end;
                end = positions[index];
            }

            var next = index + 1;
            if (delta > 0)
            {
                if (delta + count > MaxContextLength) break;
            }
            else
            {
                delta = Math.Max(delta, next - count);
                next -= delta;
            }

            Array.Copy(positions, next, positions, next + delta, count - next);
            next += delta;
            count += delta;

            for (var j = index + 1; j < next; j++) positions[j] = positions[j - 1] + 1;
            for (; next < count; next++) positions[next] += delta;
        }

        buffer.MoveTo(end);
    }
}
