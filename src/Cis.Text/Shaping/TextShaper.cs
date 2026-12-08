namespace Cis.Text;

/// <summary>
/// Turns a run of text in one font, script and direction into positioned glyphs: OpenType shaping with the font's GSUB
/// and GPOS tables (or Apple's <c>morx</c> in place of GSUB, Apple's <c>kerx</c> in place of GPOS, and the legacy
/// <c>kern</c> table where GPOS doesn't kern, then Apple's <c>trak</c> tracking) and the script's shaper, ported from
/// HarfBuzz's <c>hb-ot-shape.cc</c>. The result matches HarfBuzz's (with its OpenType font functions) glyph for glyph
/// and unit for unit, with two exceptions for broken fonts. Where a font multiplies glyphs past the limit on a text's
/// length, HarfBuzz doesn't always hold the limit (<see cref="GlyphBuffer.EnsureCapacity"/>). And where one part of a
/// GSUB or GPOS table is malformed, HarfBuzz drops the whole table (and then shapes as for a font without it: with the
/// legacy <c>kern</c> table and fallback mark positioning in place of GPOS), while this keeps the table and skips only
/// the malformed lookup or feature variations, since it reads lookups when they are first used rather than checking the
/// whole table up front.
/// </summary>
/// <remarks>
/// <para>
/// The clusters are in order: rising left to right, falling right to left. HarfBuzz leaves them out of order in a few
/// cases, which its own <c>hb-shape --verify</c> rejects. Those found are the Indic shaper's: it reorders a syllable
/// longer than <see cref="GlyphBuffer.MaxSyllableLength"/> glyphs in pieces, which can leave a left matra's cluster
/// above those of the glyphs after it; and it merges a left matra's cluster with the base only after the basic features, so a lookup among them that
/// deletes the glyph before the syllable merges that glyph's cluster into the matra's, which then comes out lower than
/// those of the glyphs it ends up after. Where that happens, the clusters out of order are merged into one (<see cref="GlyphBuffer.OrderClusters"/>);
/// everywhere else the result is HarfBuzz's.
/// </para>
/// <para>
/// The buffers are reused from one run to the next, so shaping in a steady state doesn't allocate. One shaper serves
/// one thread at a time; the fonts and their plans are shared.
/// </para>
/// <para>
/// Results are in font units with y up, in visual order (left to right) whatever the direction. Each glyph's cluster
/// is the UTF-16 offset of the first character it came from.
/// </para>
/// </remarks>
internal sealed class TextShaper
{
    private const int ReplacementCharacter = 0xFFFD;

    private readonly GlyphBuffer _buffer = new();
    private readonly ApplyContext _context = new();
    private readonly AatApplyContext _aatContext = new();
    private readonly AatFeatureMap _aatMap = new();
    private ShapePlan _plan = null!;
    private Typeface _typeface = null!;
    private FeatureSetting[] _features = [];
    private int _featureCount;
    private TextDirection _targetDirection;
    private float _pointSize;
    private string? _languageTag;

    /// <summary>
    /// Whether the clusters are merged into order where HarfBuzz leaves them out of it (<see cref="GlyphBuffer.OrderClusters"/>);
    /// on but for the tests that compare the port with HarfBuzz as it is.
    /// </summary>
    internal bool OrderClusters { get; set; } = true;

    /// <summary>The result of the last run: glyph ids (in <see cref="GlyphInfo.Codepoint"/>), clusters and flags.</summary>
    public ReadOnlySpan<GlyphInfo> Glyphs => _buffer.Info.AsSpan(0, _buffer.Length);

    /// <summary>The positions of the last run's glyphs.</summary>
    public ReadOnlySpan<GlyphPosition> Positions => _buffer.Positions.AsSpan(0, _buffer.Length);

    internal GlyphBuffer Buffer => _buffer;

    /// <summary>
    /// Shapes <paramref name="text"/>[<paramref name="start"/>..<paramref name="start"/> + <paramref name="length"/>],
    /// using up to five characters on each side as context (for joining, say). <paramref name="beginningOfText"/> and
    /// <paramref name="endOfText"/> say whether the run starts or ends the paragraph. <paramref name="pointSize"/> is
    /// the size the text is set at, which only Apple's tracking depends on (<see cref="TrackingTable"/>); when it isn't
    /// positive, the text is tracked as at <see cref="TrackingTable.DefaultPointSize"/>, as HarfBuzz tracks a font
    /// whose size in points isn't set. <paramref name="language"/> picks the font's language systems;
    /// <paramref name="languageTag"/> is the same language as a BCP 47 tag in HarfBuzz's canonical form
    /// (<see cref="LanguageTags.Canonical"/>), or null for none, which Apple's <c>morx</c> table matches the languages
    /// of its <c>ltag</c> table against.
    /// </summary>
    public void Shape(Typeface typeface, ReadOnlySpan<char> text, int start, int length, Script script, TextDirection direction,
        OpenTypeLanguage language = default, ReadOnlySpan<FeatureSetting> features = default, bool beginningOfText = false, bool endOfText = false,
        float pointSize = 0f, string? languageTag = null)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + length, text.Length, nameof(length));

        var buffer = _buffer;
        buffer.Clear();
        buffer.FitTo(length);
        buffer.Script = script;
        buffer.Direction = direction;
        buffer.BeginningOfText = beginningOfText;
        buffer.EndOfText = endOfText;
        for (var i = start; i > 0 && buffer.PreContextLength < GlyphBuffer.ContextLength;)
        {
            var c = Utf16.CodePointBefore(text, i, out var units);
            buffer.AddPreContext(Sanitize(c));
            i -= units;
        }
        for (var i = start; i < start + length;)
        {
            var c = Utf16.CodePointAt(text[..(start + length)], i, out var units);
            buffer.Add(Sanitize(c), i);
            i += units;
        }
        for (var i = start + length; i < text.Length && buffer.PostContextLength < GlyphBuffer.ContextLength;)
        {
            var c = Utf16.CodePointAt(text, i, out var units);
            buffer.AddPostContext(Sanitize(c));
            i += units;
        }
        if (buffer.Length == 0) return;

        if (_features.Length < features.Length) _features = new FeatureSetting[features.Length];
        features.CopyTo(_features);
        _featureCount = features.Length;
        _typeface = typeface;
        _pointSize = pointSize;
        _languageTag = languageTag;
        var instance = typeface.Layout;
        _plan = typeface.Face.Layout.GetPlan(script, direction, language, features, instance);
        buffer.Enter();
        ShapeBuffer(instance);
    }

    /// <summary>A lone surrogate is shaped as U+FFFD, as HarfBuzz reads UTF-16.</summary>
    private static int Sanitize(int c) => c is >= 0xD800 and <= 0xDFFF ? ReplacementCharacter : c;

    private ReadOnlySpan<FeatureSetting> Features => _features.AsSpan(0, _featureCount);

    private void ShapeBuffer(TypefaceLayout instance)
    {
        var buffer = _buffer;
        var plan = _plan;
        _targetDirection = buffer.Direction;

        SetUnicodeProps(plan.GlobalMask);
        InsertDottedCircle();
        FormClusters();
        EnsureNativeDirection();
        plan.Shaper.PreprocessText(plan, buffer, _typeface);

        // Substitute.
        RotateCharacters();
        Normalizer.Normalize(plan, buffer, _typeface);
        SetupMasks();
        if (plan.FallbackMarkPositioning) FallbackPositioning.RecategorizeMarks(buffer);
        MapGlyphs();
        SubstituteStart();
        if (plan.FallbackGlyphClasses) SynthesizeGlyphClasses();
        if (plan.ApplyMorx)
        {
            ApplyMorx();
            if (plan.ApplyGpos)
            {
                buffer.UpdateDigest();
                RemoveDeletedGlyphs();
            }
        }
        else
        {
            // The stages run even without GSUB: their pauses can do a shaper's work (Arabic's fallback forms).
            ApplyLookups(0, plan.Layout.Substitution, null);
        }

        // Position.
        buffer.ClearPositions();
        PositionDefault();
        PositionPlan(instance);
        if (buffer.Direction == TextDirection.RightToLeft) buffer.Reverse();

        // Clean up. Without GPOS, the glyphs morx deleted were positioned (with no advance) and go only now.
        if (plan.ApplyMorx && !plan.ApplyGpos) RemoveDeletedGlyphs();
        HideDefaultIgnorables();
        plan.Shaper.PostprocessGlyphs(plan, buffer, _typeface);
        PropagateFlags();
        buffer.Direction = _targetDirection;
        if (OrderClusters) buffer.OrderClusters(falling: _targetDirection == TextDirection.RightToLeft);
    }

    /// <summary>
    /// Sets each character's properties, and marks as continuations what mustn't be split from the character before
    /// it when the run is reversed: marks, emoji modifiers, the second of a pair of regional indicators, ZWJ and an
    /// emoji after it, and a few other extenders (HarfBuzz's <c>hb_set_unicode_props</c>).
    /// </summary>
    private void SetUnicodeProps(uint globalMask)
    {
        var buffer = _buffer;
        var info = buffer.Info;
        var count = buffer.Length;
        for (var i = 0; i < count; i++)
        {
            info[i].Mask = globalMask;
            ShapingCharacters.SetUnicodeProps(ref info[i], buffer);
            var c = info[i].Codepoint;
            if (c < 0x80) continue;
            var category = info[i].GeneralCategory;
            if (category is GeneralCategory.LowercaseLetter or GeneralCategory.UppercaseLetter or GeneralCategory.TitlecaseLetter
                or GeneralCategory.OtherLetter or GeneralCategory.SpaceSeparator)
            {
                continue;
            }

            // Marks are continuations already.
            if (category == GeneralCategory.ModifierSymbol && c is >= 0x1F3FB and <= 0x1F3FF)
            {
                SetContinuation(ref info[i]);
            }
            else if (i > 0 && ShapingCharacters.IsRegionalIndicator(c))
            {
                if (ShapingCharacters.IsRegionalIndicator(info[i - 1].Codepoint) && !info[i - 1].IsContinuation) SetContinuation(ref info[i]);
            }
            else if (info[i].IsZwj)
            {
                SetContinuation(ref info[i]);
                if (i + 1 < count && CharacterData.Get(info[i + 1].Codepoint).IsExtendedPictographic)
                {
                    i++;
                    info[i].Mask = globalMask;
                    ShapingCharacters.SetUnicodeProps(ref info[i], buffer);
                    SetContinuation(ref info[i]);
                }
            }
            else if (c is (>= 0xFF9E and <= 0xFF9F) or (>= 0xE0020 and <= 0xE007F))
            {
                // Other_Grapheme_Extend that isn't a mark (ZWNJ is left alone, for finer clusters).
                SetContinuation(ref info[i]);
            }
            else if (c == ShapingCharacters.FractionSlash)
            {
                buffer.Scratch |= ScratchFlags.HasFractionSlash;
            }
        }
    }

    private void SetContinuation(ref GlyphInfo info)
    {
        info.SetContinuation();
        _buffer.Scratch |= ScratchFlags.HasContinuations;
    }

    /// <summary>A mark at the start of the paragraph gets a dotted circle to sit on, if the font has one.</summary>
    private void InsertDottedCircle()
    {
        var buffer = _buffer;
        if (!buffer.BeginningOfText || buffer.PreContextLength > 0 || !buffer.Info[0].IsUnicodeMark) return;
        if (!_typeface.Face.TryGetGlyph(ShapingCharacters.DottedCircle, out _)) return;

        var dottedCircle = new GlyphInfo { Codepoint = ShapingCharacters.DottedCircle };
        ShapingCharacters.SetUnicodeProps(ref dottedCircle, buffer);
        buffer.ClearOutput();
        buffer.Index = 0;
        dottedCircle.Cluster = buffer.Current.Cluster;
        dottedCircle.Mask = buffer.Current.Mask;
        buffer.OutputInfo(dottedCircle);
        buffer.Sync();
    }

    /// <summary>Gives each grapheme (as <see cref="SetUnicodeProps"/> approximates them) one cluster.</summary>
    private void FormClusters()
    {
        var buffer = _buffer;
        if ((buffer.Scratch & ScratchFlags.HasContinuations) == 0) return;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.GraphemeEnd(start);
            buffer.MergeGraphemeClusters(start, end);
            start = end;
        }
    }

    /// <summary>
    /// Shapes the run in its script's own direction, reversing it (grapheme by grapheme) when asked for the other one.
    /// Digits and regional indicators without letters in a right-to-left script are left to right.
    /// </summary>
    private void EnsureNativeDirection()
    {
        var buffer = _buffer;
        var native = ScriptDirections.IsRightToLeft(buffer.Script) ? TextDirection.RightToLeft : TextDirection.LeftToRight;
        if (!ScriptDirections.HasDirection(buffer.Script)) return;

        if (native == TextDirection.RightToLeft && buffer.Direction == TextDirection.LeftToRight)
        {
            bool number = false, letter = false, regionalIndicator = false;
            var info = buffer.Info;
            for (var i = 0; i < buffer.Length; i++)
            {
                var category = info[i].GeneralCategory;
                if (category is GeneralCategory.LowercaseLetter or GeneralCategory.ModifierLetter or GeneralCategory.OtherLetter
                    or GeneralCategory.TitlecaseLetter or GeneralCategory.UppercaseLetter)
                {
                    letter = true;
                    break;
                }
                if (category == GeneralCategory.DecimalNumber) number = true;
                else if (ShapingCharacters.IsRegionalIndicator(info[i].Codepoint)) regionalIndicator = true;
            }
            if ((number || regionalIndicator) && !letter) native = TextDirection.LeftToRight;
        }
        if (buffer.Direction != native)
        {
            buffer.ReverseGraphemes();
            buffer.Direction = native;
        }
    }

    /// <summary>In right-to-left text, characters with a mirror take it when the font has it; the rest get 'rtlm'.</summary>
    private void RotateCharacters()
    {
        if (_targetDirection != TextDirection.RightToLeft) return;
        var buffer = _buffer;
        var info = buffer.Info;
        var rtlm = _plan.RtlmMask;
        for (var i = 0; i < buffer.Length; i++)
        {
            var mirrored = ShapingCharacters.Mirror(info[i].Codepoint);
            if (mirrored != info[i].Codepoint && _typeface.Face.TryGetGlyph(mirrored, out _)) info[i].Codepoint = mirrored;
            else info[i].Mask |= rtlm;
        }
    }

    private void SetupMasks()
    {
        var buffer = _buffer;
        SetupFractionMasks();
        _plan.Shaper.SetupMasks(_plan, buffer, _typeface);
        foreach (var feature in Features)
        {
            if (feature.IsGlobal) continue;
            var mask = _plan.GetMask(feature.Tag, out var shift);
            buffer.SetMasks((uint)feature.Value << shift, mask, feature.Start, feature.End);
        }
    }

    /// <summary>Digits on both sides of a fraction slash get 'numr', 'frac' and 'dnom'.</summary>
    private void SetupFractionMasks()
    {
        var buffer = _buffer;
        var plan = _plan;
        if ((buffer.Scratch & ScratchFlags.HasFractionSlash) == 0 || !plan.HasFrac) return;
        uint pre, post;
        if (buffer.Direction == TextDirection.LeftToRight)
        {
            pre = plan.NumrMask | plan.FracMask;
            post = plan.FracMask | plan.DnomMask;
        }
        else
        {
            pre = plan.FracMask | plan.DnomMask;
            post = plan.NumrMask | plan.FracMask;
        }
        var info = buffer.Info;
        var count = buffer.Length;
        for (var i = 0; i < count; i++)
        {
            if (info[i].Codepoint != ShapingCharacters.FractionSlash) continue;
            int start = i, end = i + 1;
            while (start > 0 && info[start - 1].GeneralCategory == GeneralCategory.DecimalNumber) start--;
            while (end < count && info[end].GeneralCategory == GeneralCategory.DecimalNumber) end++;
            if (start == i || end == i + 1) continue;
            buffer.UnsafeToBreak(start, end);
            for (var j = start; j < i; j++) info[j].Mask |= pre;
            info[i].Mask |= plan.FracMask;
            for (var j = i + 1; j < end; j++) info[j].Mask |= post;
            i = end - 1;
        }
    }

    /// <summary>Takes the glyphs normalization found.</summary>
    private void MapGlyphs()
    {
        var info = _buffer.Info;
        for (var i = 0; i < _buffer.Length; i++) info[i].Codepoint = info[i].NormalizedGlyph;
    }

    /// <summary>Gives each glyph its GDEF class and starts the buffer's digest.</summary>
    private void SubstituteStart()
    {
        var buffer = _buffer;
        var definitions = _plan.Layout.Definitions;
        var info = buffer.Info;
        buffer.Digest = default;
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer.Digest.Add(info[i].Codepoint);
            info[i].GlyphProps = definitions.PropsOf(info[i].Codepoint);
            info[i].ClearLigatureProps();
        }
    }

    /// <summary>
    /// Without GDEF classes, nonspacing marks are marks and the rest are bases; default ignorables never are marks
    /// (some Mongolian fonts without GDEF rely on that).
    /// </summary>
    private void SynthesizeGlyphClasses()
    {
        var info = _buffer.Info;
        for (var i = 0; i < _buffer.Length; i++)
        {
            var mark = info[i].GeneralCategory == GeneralCategory.NonspacingMark && !info[i].IsDefaultIgnorable;
            info[i].GlyphProps = mark ? GlyphProps.Mark : GlyphProps.BaseGlyph;
        }
    }

    /// <summary>
    /// Applies <c>morx</c> (or <c>mort</c>) under the chains' default flags, or under those the requested features set
    /// over their ranges when the font's <c>feat</c> table offers any of them, and the run's language sets.
    /// </summary>
    private void ApplyMorx()
    {
        var layout = _plan.Layout;
        var table = layout.Metamorphosis!;
        var map = _aatMap.Compile(table, layout.FeatureNames, Features, layout.Languages, _languageTag) ? _aatMap : null;
        _aatContext.Start(_plan, _typeface, _buffer, _context);
        table.Apply(_aatContext, map);
    }

    /// <summary>Removes the glyphs <c>morx</c> deleted, merging their clusters into their neighbors'.</summary>
    private void RemoveDeletedGlyphs()
    {
        var buffer = _buffer;
        if ((buffer.Scratch & ScratchFlags.AatHasDeleted) != 0) buffer.DeleteGlyphsInPlace(static info => info.IsAatDeleted);
    }

    /// <summary>Applies the plan's lookups of GSUB (0) or GPOS (1), stage by stage, running the pause after each.</summary>
    private void ApplyLookups(int tableIndex, LayoutTable? table, float[]? scalars)
    {
        var buffer = _buffer;
        var c = _context;
        var plan = _plan;
        c.Start(buffer, table, tableIndex == 1, plan.Layout.Definitions, scalars);
        var lookups = plan.Lookups[tableIndex];
        var i = 0;
        foreach (var stage in plan.Stages[tableIndex])
        {
            for (; i < stage.LastLookup; i++)
            {
                var map = lookups[i];
                // A plan has lookups only for a table the font has.
                var lookup = table!.GetLookup(map.Index);
                if (lookup is null || !lookup.Digest.MayIntersect(buffer.Digest)) continue;
                c.LookupIndex = map.Index;
                c.SetLookupMask(map.Mask);
                c.AutoZwj = map.AutoZwj;
                c.AutoZwnj = map.AutoZwnj;
                c.Random = map.Random;
                c.PerSyllable = map.PerSyllable;
                c.ApplyString(lookup);
            }
            if (stage.Pause is { } pause && pause(plan, _typeface, c)) buffer.UpdateDigest();
        }
    }

    /// <summary>Each glyph advances by its advance width; spaces the font lacked get their fallback widths.</summary>
    private void PositionDefault()
    {
        var buffer = _buffer;
        var info = buffer.Info;
        var positions = buffer.Positions;
        for (var i = 0; i < buffer.Length; i++) positions[i].XAdvance = _typeface.GetShapingAdvance(info[i].Codepoint);
        if ((buffer.Scratch & ScratchFlags.HasSpaceFallback) != 0) FallbackPositioning.Spaces(buffer, _typeface);
    }

    private void PositionPlan(TypefaceLayout instance)
    {
        var buffer = _buffer;
        var plan = _plan;
        // Without GPOS, a zeroed mark in left-to-right text shifts back over the glyph before it; in right-to-left
        // text it ends up over the glyph after it once the run is reversed.
        var adjustOffsets = plan.AdjustMarkPositioningWhenZeroing && buffer.Direction == TextDirection.LeftToRight;

        var positions = buffer.Positions;
        for (var i = 0; i < buffer.Length; i++)
        {
            positions[i].AttachChain = 0;
            positions[i].AttachType = 0;
        }
        if (plan.ZeroMarks && plan.Shaper.ZeroWidthMarks == ZeroWidthMarks.ByGdefEarly) ZeroMarkWidthsByGdef(adjustOffsets);

        if (plan.ApplyGpos && plan.Layout.Positioning is { } positioning)
        {
            ApplyLookups(1, positioning, instance.DefinitionScalars);
        }
        else if (plan.ApplyKerx)
        {
            _aatContext.Start(plan, _typeface, buffer, _context);
            plan.Layout.ExtendedKerning!.Apply(_aatContext);
        }
        if (plan.ApplyKern)
        {
            _aatContext.Start(plan, _typeface, buffer, _context);
            plan.Layout.Kerning!.Apply(_aatContext);
        }
        if (plan.Layout.Tracking is { } tracking) Track(tracking.GetTracking(_pointSize));

        if (plan.ZeroMarks && plan.Shaper.ZeroWidthMarks == ZeroWidthMarks.ByGdefLate) ZeroMarkWidthsByGdef(adjustOffsets);

        ZeroWidthDefaultIgnorables();
        PropagateAttachmentOffsets();
        if (plan.FallbackMarkPositioning) FallbackPositioning.Marks(plan, buffer, _typeface, adjustOffsets);
    }

    /// <summary>The first glyph of each grapheme advances by <paramref name="tracking"/>, in the text's own order.</summary>
    private void Track(int tracking)
    {
        if (tracking == 0) return;
        var buffer = _buffer;
        var positions = buffer.Positions;
        for (var start = 0; start < buffer.Length; start = buffer.GraphemeEnd(start))
        {
            positions[start].XAdvance = Saturating.Add(positions[start].XAdvance, tracking);
        }
    }

    private void ZeroMarkWidthsByGdef(bool adjustOffsets)
    {
        var buffer = _buffer;
        var info = buffer.Info;
        var positions = buffer.Positions;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsMark) continue;
            if (adjustOffsets)
            {
                positions[i].XOffset = Saturating.Subtract(positions[i].XOffset, positions[i].XAdvance);
                positions[i].YOffset = Saturating.Subtract(positions[i].YOffset, positions[i].YAdvance);
            }
            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
        }
    }

    private void ZeroWidthDefaultIgnorables()
    {
        var buffer = _buffer;
        if ((buffer.Scratch & ScratchFlags.HasDefaultIgnorables) == 0) return;
        var info = buffer.Info;
        var positions = buffer.Positions;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsDefaultIgnorable) continue;
            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
            positions[i].XOffset = 0;
        }
    }

    /// <summary>Adds the offsets of the glyphs attached glyphs hang from to theirs (cursive chains and marks).</summary>
    private void PropagateAttachmentOffsets()
    {
        var buffer = _buffer;
        if ((buffer.Scratch & ScratchFlags.HasGposAttachment) == 0) return;
        var positions = buffer.Positions.AsSpan(0, buffer.Length);
        var forward = buffer.Direction == TextDirection.LeftToRight;
        if (forward)
        {
            for (var i = 0; i < positions.Length; i++)
            {
                if (positions[i].AttachChain != 0) PropagateAttachmentOffsets(positions, i, forward, ApplyContext.MaxNestingLevel);
            }
        }
        else
        {
            for (var i = positions.Length - 1; i >= 0; i--)
            {
                if (positions[i].AttachChain != 0) PropagateAttachmentOffsets(positions, i, forward, ApplyContext.MaxNestingLevel);
            }
        }
    }

    private static void PropagateAttachmentOffsets(Span<GlyphPosition> positions, int i, bool forward, int nesting)
    {
        int chain = positions[i].AttachChain;
        int type = positions[i].AttachType;
        positions[i].AttachChain = 0;
        var j = i + chain;
        if ((uint)j >= (uint)positions.Length || nesting == 0) return;
        if (positions[j].AttachChain != 0) PropagateAttachmentOffsets(positions, j, forward, nesting - 1);

        ref var p = ref positions[i];
        if ((type & CursivePositioning.AttachCursive) != 0)
        {
            p.YOffset = Saturating.Add(p.YOffset, positions[j].YOffset);
            return;
        }
        p.XOffset = Saturating.Add(p.XOffset, positions[j].XOffset);
        if (j < i)
        {
            // The common case, the only one in OpenType: the mark follows its base.
            if (forward)
            {
                for (var k = j; k < i; k++)
                {
                    p.XOffset = Saturating.Subtract(p.XOffset, positions[k].XAdvance);
                    p.YOffset = Saturating.Subtract(p.YOffset, positions[k].YAdvance);
                }
            }
            else
            {
                for (var k = j + 1; k < i + 1; k++)
                {
                    p.XOffset = Saturating.Add(p.XOffset, positions[k].XAdvance);
                    p.YOffset = Saturating.Add(p.YOffset, positions[k].YAdvance);
                }
            }
        }
        else if (forward)
        {
            for (var k = i; k < j; k++)
            {
                p.XOffset = Saturating.Add(p.XOffset, positions[k].XAdvance);
                p.YOffset = Saturating.Add(p.YOffset, positions[k].YAdvance);
            }
        }
        else
        {
            for (var k = i + 1; k < j + 1; k++)
            {
                p.XOffset = Saturating.Subtract(p.XOffset, positions[k].XAdvance);
                p.YOffset = Saturating.Subtract(p.YOffset, positions[k].YAdvance);
            }
        }
    }

    /// <summary>
    /// Default ignorables that are still themselves draw as the font's space glyph (with no advance), or are removed
    /// when the font has no space.
    /// </summary>
    private void HideDefaultIgnorables()
    {
        var buffer = _buffer;
        if ((buffer.Scratch & ScratchFlags.HasDefaultIgnorables) == 0) return;
        if (_typeface.Face.TryGetGlyph(0x0020, out var space))
        {
            var info = buffer.Info;
            for (var i = 0; i < buffer.Length; i++)
            {
                if (info[i].IsDefaultIgnorable) info[i].Codepoint = space;
            }
        }
        else
        {
            buffer.DeleteGlyphsInPlace(static info => info.IsDefaultIgnorable);
        }
    }

    /// <summary>Gives every glyph of a cluster the cluster's unsafe-to-break flag, and clears the other mask bits.</summary>
    private void PropagateFlags()
    {
        var buffer = _buffer;
        var info = buffer.Info;
        const uint Keep = GlyphFlags.UnsafeToBreak;
        for (var start = 0; start < buffer.Length;)
        {
            var end = buffer.ClusterEnd(start);
            if (end - start == 1)
            {
                info[start].Mask &= Keep;
            }
            else
            {
                uint mask = 0;
                for (var i = start; i < end; i++) mask |= info[i].Mask;
                mask &= Keep;
                for (var i = start; i < end; i++) info[i].Mask = mask;
            }
            start = end;
        }
    }
}
