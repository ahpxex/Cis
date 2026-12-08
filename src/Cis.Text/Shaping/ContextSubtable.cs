namespace Cis.Text;

/// <summary>
/// A contextual or chained contextual lookup (GSUB 5 and 6, GPOS 7 and 8): rules that match a sequence of glyphs by
/// id (format 1), by class (format 2) or by coverage (format 3), with glyphs before and after it for chained rules,
/// and apply nested lookups to the glyphs they match.
/// </summary>
internal sealed class ContextSubtable : LookupSubtable
{
    private readonly int _format;
    private readonly bool _chain;
    private readonly Coverage _coverage;
    private readonly ClassDefinition _backtrackClasses = ClassDefinition.Empty;
    private readonly ClassDefinition _inputClasses = ClassDefinition.Empty;
    private readonly ClassDefinition _lookaheadClasses = ClassDefinition.Empty;
    private readonly int[] _setStarts; // the rules of set i are _rules[_setStarts[i].._setStarts[i + 1]]
    private readonly Rule[] _rules;
    private readonly ushort[] _values; // glyphs or classes of the rules' sequences
    private readonly Coverage[] _coverages; // format 3
    private readonly LookupRecord[] _records;

    public ContextSubtable(LayoutReader reader, int offset, int format, bool chain)
    {
        _format = format;
        _chain = chain;
        var data = reader.Data;
        var rules = new List<Rule>();
        var values = new List<ushort>();
        var records = new List<LookupRecord>();
        if (format == 3)
        {
            var coverages = new List<Coverage>();
            int backtrack = 0, input, lookahead = 0, recordCount;
            var at = offset + 2;
            if (chain)
            {
                backtrack = data.U16(at);
                coverages.AddRange(ReadOffsets(reader, offset, at + 2, backtrack).Select(reader.CoverageAt));
                at += 2 + (2 * backtrack);
                input = data.U16(at);
                coverages.AddRange(ReadOffsets(reader, offset, at + 2, input).Select(reader.CoverageAt));
                at += 2 + (2 * input);
                lookahead = data.U16(at);
                coverages.AddRange(ReadOffsets(reader, offset, at + 2, lookahead).Select(reader.CoverageAt));
                at += 2 + (2 * lookahead);
                recordCount = data.U16(at);
                at += 2;
            }
            else
            {
                input = data.U16(at);
                recordCount = data.U16(at + 2);
                coverages.AddRange(ReadOffsets(reader, offset, at + 4, input).Select(reader.CoverageAt));
                at += 4 + (2 * input);
            }
            ReadRecords(reader, at, recordCount, records);
            // The first input coverage decides where the rule can start.
            _coverage = input > 0 ? coverages[backtrack] : Coverage.Empty;
            rules.Add(new Rule(0, backtrack, backtrack + 1, input, backtrack + input, lookahead, 0, recordCount));
            _coverages = [.. coverages];
            _setStarts = [0, 1];
        }
        else
        {
            _coverage = reader.Coverage(offset, offset + 2);
            int setCount, setsAt;
            if (format == 1)
            {
                setCount = data.U16(offset + 4);
                setsAt = offset + 6;
            }
            else if (chain)
            {
                _backtrackClasses = reader.Classes(offset, offset + 4);
                _inputClasses = reader.Classes(offset, offset + 6);
                _lookaheadClasses = reader.Classes(offset, offset + 8);
                setCount = data.U16(offset + 10);
                setsAt = offset + 12;
            }
            else
            {
                _inputClasses = reader.Classes(offset, offset + 4);
                setCount = data.U16(offset + 6);
                setsAt = offset + 8;
            }
            var sets = ReadOffsets(reader, offset, setsAt, setCount);
            _setStarts = new int[sets.Length + 1];
            for (var i = 0; i < sets.Length; i++)
            {
                _setStarts[i] = rules.Count;
                if (sets[i] < 0) continue;
                foreach (var rule in ReadOffsets(reader, sets[i], sets[i] + 2, data.U16(sets[i])))
                {
                    if (rule >= 0) rules.Add(ReadRule(reader, rule, chain, values, records));
                }
            }
            _setStarts[^1] = rules.Count;
            _coverages = [];
        }
        _rules = [.. rules];
        _values = [.. values];
        _records = [.. records];
    }

    public override void AddCoverage(ref GlyphDigest digest) => _coverage.AddTo(ref digest);

    public override bool Apply(ApplyContext c)
    {
        var glyph = c.Buffer.Current.Codepoint;
        var index = _coverage.IndexOf(glyph);
        if (index < 0) return false;
        var set = _format switch
        {
            1 => index,
            2 => _inputClasses.ClassOf(glyph),
            _ => 0,
        };
        if (set >= _setStarts.Length - 1) return false;
        for (var i = _setStarts[set]; i < _setStarts[set + 1]; i++)
        {
            if (Apply(c, _rules[i])) return true;
        }
        return false;
    }

    public override bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext)
    {
        // Unlike applying, only format 1 looks the first glyph up in the coverage; the others go by its class, or by
        // nothing (the lookup's digest has let it through).
        int set;
        switch (_format)
        {
            case 1:
                set = _coverage.IndexOf(glyphs[0]);
                if (set < 0) return false;
                break;
            case 2:
                set = _inputClasses.ClassOf(glyphs[0]);
                break;
            default:
                set = 0;
                break;
        }
        if (set >= _setStarts.Length - 1) return false;
        for (var i = _setStarts[set]; i < _setStarts[set + 1]; i++)
        {
            if (WouldApply(glyphs, zeroContext, _rules[i])) return true;
        }
        return false;
    }

    private bool WouldApply(ReadOnlySpan<int> glyphs, bool zeroContext, in Rule rule)
    {
        if (zeroContext && _chain && (rule.BacktrackCount != 0 || rule.LookaheadCount != 0)) return false;
        if (rule.InputCount != glyphs.Length) return false;
        var data = Data(_inputClasses, rule.Input);
        for (var i = 1; i < glyphs.Length; i++)
        {
            if (!data.Matches(glyphs[i], rule.Input + i - 1)) return false;
        }
        return true;
    }

    private bool Apply(ApplyContext c, in Rule rule)
    {
        if (rule.InputCount > ApplyContext.MaxContextLength) return false;
        var buffer = c.Buffer;
        if (!_chain)
        {
            if (!c.MatchInput(rule.InputCount, Data(_inputClasses, rule.Input), out var end, out _)) return false;
            buffer.UnsafeToBreak(buffer.Index, end);
            c.ApplyLookups(rule.InputCount, _records, rule.Records, rule.RecordCount, end);
            return true;
        }

        if (!c.MatchInput(rule.InputCount, Data(_inputClasses, rule.Input), out var matchEnd, out _)) return false;
        if (!c.MatchLookahead(rule.LookaheadCount, Data(_lookaheadClasses, rule.Lookahead), matchEnd, out var endIndex)) return false;
        if (!c.MatchBacktrack(rule.BacktrackCount, Data(_backtrackClasses, rule.Backtrack), out var startIndex)) return false;
        buffer.UnsafeToBreakFromOutBuffer(startIndex, endIndex);
        c.ApplyLookups(rule.InputCount, _records, rule.Records, rule.RecordCount, matchEnd);
        return true;
    }

    private MatchData Data(ClassDefinition classes, int start) => _format switch
    {
        1 => MatchData.Glyphs(_values, start),
        2 => MatchData.ClassesOf(classes, _values, start),
        _ => MatchData.CoveragesOf(_coverages, start),
    };

    private static Rule ReadRule(LayoutReader reader, int offset, bool chain, List<ushort> values, List<LookupRecord> records)
    {
        var data = reader.Data;
        int backtrack = 0, lookahead = 0, recordCount;
        int backtrackStart = values.Count, inputStart, lookaheadStart;
        int input;
        var at = offset;
        if (chain)
        {
            backtrack = data.U16(at);
            values.AddRange(ReadArray(reader, at + 2, backtrack));
            at += 2 + (2 * backtrack);
            input = data.U16(at);
            inputStart = values.Count;
            values.AddRange(ReadArray(reader, at + 2, Math.Max(0, input - 1)));
            at += 2 + (2 * Math.Max(0, input - 1));
            lookahead = data.U16(at);
            lookaheadStart = values.Count;
            values.AddRange(ReadArray(reader, at + 2, lookahead));
            at += 2 + (2 * lookahead);
            recordCount = data.U16(at);
            at += 2;
        }
        else
        {
            input = data.U16(at);
            recordCount = data.U16(at + 2);
            inputStart = values.Count;
            values.AddRange(ReadArray(reader, at + 4, Math.Max(0, input - 1)));
            lookaheadStart = values.Count;
            at += 4 + (2 * Math.Max(0, input - 1));
        }
        var recordStart = records.Count;
        ReadRecords(reader, at, recordCount, records);
        return new Rule(backtrackStart, backtrack, inputStart, input, lookaheadStart, lookahead, recordStart, recordCount);
    }

    private static void ReadRecords(LayoutReader reader, int at, int count, List<LookupRecord> records)
    {
        var data = reader.Data;
        data.CheckArray(at, count, 4, "lookup records");
        reader.Spend(count);
        for (var i = 0; i < count; i++) records.Add(new LookupRecord(data.U16(at + (4 * i)), data.U16(at + (4 * i) + 2)));
    }

    /// <summary>
    /// A rule: where its backtrack, input (after the first glyph) and lookahead values start in the value pool, how
    /// many glyphs each matches (the input count includes the first glyph), and its nested lookups.
    /// </summary>
    private readonly record struct Rule(int Backtrack, int BacktrackCount, int Input, int InputCount, int Lookahead, int LookaheadCount, int Records, int RecordCount);
}
