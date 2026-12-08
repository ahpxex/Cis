namespace Cis.Text;

/// <summary>Reads GSUB subtables. Ported from HarfBuzz's <c>OT/Layout/GSUB</c>, whose behavior the subtables keep.</summary>
internal static class SubstitutionSubtables
{
    /// <summary>Reads a subtable of lookup type <paramref name="type"/>; null for a type or format that is unknown.</summary>
    public static LookupSubtable? Read(LayoutReader reader, int type, int offset)
    {
        var format = reader.Data.U16(offset);
        return (type, format) switch
        {
            (1, 1) => new SingleSubstitution(reader, offset, format),
            (1, 2) => new SingleSubstitution(reader, offset, format),
            (2, 1) => new MultipleSubstitution(reader, offset),
            (3, 1) => new AlternateSubstitution(reader, offset),
            (4, 1) => new LigatureSubstitution(reader, offset),
            (5, 1 or 2 or 3) => new ContextSubtable(reader, offset, format, chain: false),
            (6, 1 or 2 or 3) => new ContextSubtable(reader, offset, format, chain: true),
            (8, 1) => new ReverseChainSubstitution(reader, offset),
            _ => null,
        };
    }
}

/// <summary>Replaces a glyph with another: by adding a delta (format 1), or from a list (format 2).</summary>
internal sealed class SingleSubstitution : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int _delta;
    private readonly ushort[] _substitutes;

    public SingleSubstitution(LayoutReader reader, int offset, int format)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        if (format == 1)
        {
            _delta = data.U16(offset + 4);
            _substitutes = [];
        }
        else
        {
            _substitutes = ReadArray(reader, offset + 6, data.U16(offset + 4));
            _delta = -1;
        }
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext) => glyphs.Length == 1 && _coverage.Covers(glyphs[0]);

    public override bool Apply(ApplyContext c)
    {
        var glyph = c.Buffer.Current.Codepoint;
        var index = _coverage.IndexOf(glyph);
        if (index < 0) return false;
        if (_delta >= 0)
        {
            c.ReplaceGlyph((glyph + _delta) & 0xFFFF);
            return true;
        }
        if (index >= _substitutes.Length) return false;
        c.ReplaceGlyph(_substitutes[index]);
        return true;
    }
}

/// <summary>Replaces a glyph with a sequence of glyphs (or, with an empty one, deletes it).</summary>
internal sealed class MultipleSubstitution : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int[] _starts; // sequence i is _glyphs[_starts[i].._starts[i + 1]]
    private readonly ushort[] _glyphs;

    public MultipleSubstitution(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        var sequences = ReadOffsets(reader, offset, offset + 6, data.U16(offset + 4));
        _starts = new int[sequences.Length + 1];
        var glyphs = new List<ushort>();
        for (var i = 0; i < sequences.Length; i++)
        {
            _starts[i] = glyphs.Count;
            if (sequences[i] < 0) continue;
            glyphs.AddRange(ReadArray(reader, sequences[i] + 2, data.U16(sequences[i])));
        }
        _starts[^1] = glyphs.Count;
        _glyphs = [.. glyphs];
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext) => glyphs.Length == 1 && _coverage.Covers(glyphs[0]);

    public override bool Apply(ApplyContext c)
    {
        var index = _coverage.IndexOf(c.Buffer.Current.Codepoint);
        if (index < 0) return false;
        // A sequence that doesn't exist is empty.
        var start = index < _starts.Length - 1 ? _starts[index] : 0;
        var count = index < _starts.Length - 1 ? _starts[index + 1] - start : 0;
        var buffer = c.Buffer;
        if (count == 1)
        {
            // In place, not counted as a multiplication.
            c.ReplaceGlyph(_glyphs[start]);
            return true;
        }
        if (count == 0)
        {
            // The specification forbids it, but Uniscribe deletes the glyph.
            buffer.DeleteGlyph();
            return true;
        }
        var classGuess = buffer.Current.IsLigature ? GlyphProps.BaseGlyph : 0;
        var ligatureId = buffer.Current.LigatureId;
        for (var i = 0; i < count; i++)
        {
            // A glyph attached to a ligature stays so.
            if (ligatureId == 0) buffer.Current.SetLigaturePropsForComponent(i);
            c.OutputGlyphForComponent(_glyphs[start + i], classGuess);
        }
        buffer.SkipGlyph();
        return true;
    }
}

/// <summary>Replaces a glyph with one of its alternates, picked by the feature's value.</summary>
internal sealed class AlternateSubstitution : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int[] _starts;
    private readonly ushort[] _glyphs;

    public AlternateSubstitution(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        var sets = ReadOffsets(reader, offset, offset + 6, data.U16(offset + 4));
        _starts = new int[sets.Length + 1];
        var glyphs = new List<ushort>();
        for (var i = 0; i < sets.Length; i++)
        {
            _starts[i] = glyphs.Count;
            if (sets[i] < 0) continue;
            glyphs.AddRange(ReadArray(reader, sets[i] + 2, data.U16(sets[i])));
        }
        _starts[^1] = glyphs.Count;
        _glyphs = [.. glyphs];
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext) => glyphs.Length == 1 && _coverage.Covers(glyphs[0]);

    public override bool Apply(ApplyContext c)
    {
        var buffer = c.Buffer;
        var index = _coverage.IndexOf(buffer.Current.Codepoint);
        if (index < 0 || index >= _starts.Length - 1) return false;
        var start = _starts[index];
        var count = _starts[index + 1] - start;
        if (count == 0) return false;

        // The feature's value is the alternate's number (this breaks if two features enabled the lookup together).
        var mask = c.LookupMask;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var alternate = (int)((mask & buffer.Current.Mask) >> shift);
        if (alternate == ApplyContext.MaxFeatureValue && c.Random)
        {
            // The random feature changes the random state, which is hard to track: nothing is safe to break.
            buffer.UnsafeToBreak(0, buffer.Length);
            alternate = (int)(c.NextRandom() % (uint)count) + 1;
        }
        if (alternate > count || alternate == 0) return false;
        c.ReplaceGlyph(_glyphs[start + alternate - 1]);
        return true;
    }
}

/// <summary>Replaces a sequence of glyphs with a ligature.</summary>
internal sealed class LigatureSubstitution : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly int[] _setStarts; // the ligatures of set i are _ligatures[_setStarts[i].._setStarts[i + 1]]
    private readonly LigatureEntry[] _ligatures;
    private readonly ushort[] _components; // each ligature's components after the first

    public LigatureSubstitution(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        var sets = ReadOffsets(reader, offset, offset + 6, data.U16(offset + 4));
        _setStarts = new int[sets.Length + 1];
        var ligatures = new List<LigatureEntry>();
        var components = new List<ushort>();
        for (var i = 0; i < sets.Length; i++)
        {
            _setStarts[i] = ligatures.Count;
            if (sets[i] < 0) continue;
            foreach (var ligature in ReadOffsets(reader, sets[i], sets[i] + 2, data.U16(sets[i])))
            {
                if (ligature < 0)
                {
                    // A null ligature has no components: it never applies.
                    ligatures.Add(new LigatureEntry(0, 0, components.Count));
                    continue;
                }
                var glyph = data.U16(ligature);
                var count = data.U16(ligature + 2);
                if (count > 1) components.AddRange(ReadArray(reader, ligature + 4, count - 1));
                ligatures.Add(new LigatureEntry(glyph, count, components.Count - Math.Max(0, count - 1)));
            }
        }
        _setStarts[^1] = ligatures.Count;
        _ligatures = [.. ligatures];
        _components = [.. components];
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext)
    {
        var index = _coverage.IndexOf(glyphs[0]);
        if (index < 0 || index >= _setStarts.Length - 1) return false;
        for (var i = _setStarts[index]; i < _setStarts[index + 1]; i++)
        {
            var ligature = _ligatures[i];
            if (ligature.ComponentCount != glyphs.Length) continue;
            var matches = true;
            for (var k = 1; k < glyphs.Length && matches; k++) matches = _components[ligature.Components + k - 1] == glyphs[k];
            if (matches) return true;
        }
        return false;
    }

    public override bool Apply(ApplyContext c)
    {
        var index = _coverage.IndexOf(c.Buffer.Current.Codepoint);
        if (index < 0 || index >= _setStarts.Length - 1) return false;
        for (var i = _setStarts[index]; i < _setStarts[index + 1]; i++)
        {
            if (Apply(c, _ligatures[i])) return true;
        }
        return false;
    }

    private bool Apply(ApplyContext c, LigatureEntry ligature)
    {
        var count = ligature.ComponentCount;
        if (count == 0) return false;
        if (count == 1)
        {
            // In place, not counted as a ligation.
            c.ReplaceGlyph(ligature.Glyph);
            return true;
        }
        if (!c.MatchInput(count, MatchData.Glyphs(_components, ligature.Components), out var matchEnd, out var totalComponents)) return false;
        c.LigateInput(count, matchEnd, ligature.Glyph, totalComponents);
        return true;
    }

    private readonly record struct LigatureEntry(ushort Glyph, int ComponentCount, int Components);
}

/// <summary>Replaces a glyph in a context, applied from the end of the text backward.</summary>
internal sealed class ReverseChainSubstitution : LookupSubtable
{
    private readonly Coverage _coverage;
    private readonly Coverage[] _coverages; // backtrack, then lookahead
    private readonly int _backtrackCount;
    private readonly int _lookaheadCount;
    private readonly ushort[] _substitutes;

    public ReverseChainSubstitution(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        _coverage = reader.Coverage(offset, offset + 2);
        var at = offset + 4;
        _backtrackCount = data.U16(at);
        var backtrack = ReadOffsets(reader, offset, at + 2, _backtrackCount);
        at += 2 + (2 * _backtrackCount);
        _lookaheadCount = data.U16(at);
        var lookahead = ReadOffsets(reader, offset, at + 2, _lookaheadCount);
        at += 2 + (2 * _lookaheadCount);
        _substitutes = ReadArray(reader, at + 2, data.U16(at));
        _coverages = [.. backtrack.Select(reader.CoverageAt), .. lookahead.Select(reader.CoverageAt)];
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext) => glyphs.Length == 1 && _coverage.Covers(glyphs[0]);

    public override bool Apply(ApplyContext c)
    {
        var index = _coverage.IndexOf(c.Buffer.Current.Codepoint);
        if (index < 0) return false;
        // Can't be nested in a contextual lookup.
        if (c.NestingLevelLeft != ApplyContext.MaxNestingLevel) return false;
        if (index >= _substitutes.Length) return false;

        if (c.MatchBacktrack(_backtrackCount, MatchData.CoveragesOf(_coverages, 0), out var start) &&
            c.MatchLookahead(_lookaheadCount, MatchData.CoveragesOf(_coverages, _backtrackCount), c.Buffer.Index + 1, out var end))
        {
            c.Buffer.UnsafeToBreakFromOutBuffer(start, end);
            // The position isn't moved: the loop applying the lookup does that.
            c.ReplaceGlyphInPlace(_substitutes[index]);
            return true;
        }
        return false;
    }
}
