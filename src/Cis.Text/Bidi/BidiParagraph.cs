using static Cis.Text.BidiClass;

namespace Cis.Text;

/// <summary>How the direction of a paragraph is chosen.</summary>
internal enum BidiDirection : byte
{
    /// <summary>From the paragraph's first strong character, left to right if it has none (rules P2 and P3).</summary>
    Auto,

    /// <summary>Left to right: paragraph level 0.</summary>
    LeftToRight,

    /// <summary>Right to left: paragraph level 1.</summary>
    RightToLeft,
}

/// <summary>
/// The Unicode Bidirectional Algorithm of UAX #9 (revision 52, for Unicode 18) for one paragraph: resolves the
/// embedding level of each UTF-16 unit, gives the levels of a line (rule L1), and orders runs for display (rule L2).
/// </summary>
/// <remarks>
/// <para>
/// An instance keeps its buffers and reuses them, so resolving paragraphs no longer than earlier ones allocates
/// nothing. It is not thread-safe; each layout thread uses its own.
/// </para>
/// <para>
/// The characters rule X9 removes (embedding and override controls, PDF, and BN, such as ZWJ) are left out while
/// levels are resolved, then take the level of the character before them, or the paragraph level at the start
/// (section 5.2). The second unit of a surrogate pair is resolved with the first: it is left out the same way, and
/// always has the level of its first unit. Rules L3 (combining marks after right-to-left bases) and L4 (mirrored
/// glyphs, from <see cref="CharacterData.MirroredGlyph"/>) belong to shaping.
/// </para>
/// <para>
/// Every step is linear in the paragraph's length, except bracket pairing (N0), which looks inside each pair and
/// back from it for context; pairs nest at most 63 deep, so that is linear too. Hostile input (deep isolates,
/// thousands of brackets) cannot make the work quadratic.
/// </para>
/// </remarks>
internal sealed class BidiParagraph
{
    /// <summary>The deepest valid explicit embedding level (BD2).</summary>
    public const int MaxDepth = 125;

    /// <summary>How many open brackets BD16 keeps track of before it gives up on pairing.</summary>
    private const int MaxOpenBrackets = 63;

    private BidiClass[] _original = [];
    private BidiClass[] _types = [];
    private bool[] _trail = [];
    private byte[] _levels = [];
    private int[] _matches = [];
    private int[] _kept = [];
    private int[] _runs = [];
    private byte[] _runLevels = [];
    private int[] _sequence = [];
    private BidiClass[] _sequenceTypes = [];
    private int[] _stack = [];
    private BracketPair[] _pairs = [];
    private int _length;

    /// <summary>The length of the paragraph last resolved, in UTF-16 units.</summary>
    public int Length => _length;

    /// <summary>The paragraph embedding level: 0 for left to right, 1 for right to left.</summary>
    public byte ParagraphLevel { get; private set; }

    /// <summary>The resolved level of each UTF-16 unit, before rule L1 adjusts the ends of lines.</summary>
    public ReadOnlySpan<byte> Levels => _levels.AsSpan(0, _length);

    /// <summary>
    /// The length of the first paragraph of <paramref name="text"/> (rule P1): up to and including its first
    /// paragraph separator (Bidi_Class B, with CR LF as one), or all of it.
    /// </summary>
    public static int ParagraphLength(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (CharacterData.Get(text[i]).BidiClass != B) continue;
            return text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? i + 2 : i + 1;
        }
        return text.Length;
    }

    /// <summary>
    /// Resolves the levels of one paragraph: <paramref name="text"/> may contain a paragraph separator only at its
    /// end (see <see cref="ParagraphLength"/>).
    /// </summary>
    public void Resolve(ReadOnlySpan<char> text, BidiDirection direction)
    {
        Classify(text);
        MatchIsolates();
        ParagraphLevel = direction switch
        {
            BidiDirection.LeftToRight => 0,
            BidiDirection.RightToLeft => 1,
            _ => FirstStrongLevel(0, _length) == 1 ? (byte)1 : (byte)0,
        };
        ResolveExplicit();
        ResolveImplicit(text);

        // Section 5.2: what X9 removed takes the level of the character before it.
        var levels = _levels.AsSpan(0, _length);
        for (var i = 0; i < levels.Length; i++)
        {
            if (IsRemoved(i)) levels[i] = i > 0 ? levels[i - 1] : ParagraphLevel;
        }
    }

    /// <summary>The Bidi_Class of each UTF-16 unit of the paragraph last resolved, as read (the second unit of a surrogate pair is BN).</summary>
    public ReadOnlySpan<BidiClass> Classes => _original.AsSpan(0, _length);

    /// <summary>Whether each UTF-16 unit of the paragraph last resolved is the second of a surrogate pair.</summary>
    public ReadOnlySpan<bool> Trail => _trail.AsSpan(0, _length);

    /// <summary>
    /// The levels of the line from <paramref name="start"/> to <paramref name="end"/> of the paragraph: the resolved
    /// levels, with rule L1 resetting separators, and the whitespace before them and at the end of the line, to the
    /// paragraph level.
    /// </summary>
    public void GetLineLevels(int start, int end, Span<byte> levels)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, _length);
        GetLineLevels(Classes, Trail, Levels, ParagraphLevel, start, end, levels);
    }

    /// <summary>
    /// <see cref="GetLineLevels(int, int, Span{byte})"/> for a paragraph resolved earlier, from what was kept of it:
    /// its <see cref="Classes"/>, <see cref="Trail"/> and <see cref="Levels"/>, and its paragraph level. Layout keeps
    /// those so that breaking the paragraph into lines again needn't resolve it again.
    /// </summary>
    public static void GetLineLevels(ReadOnlySpan<BidiClass> classes, ReadOnlySpan<bool> trail, ReadOnlySpan<byte> resolved,
        byte paragraphLevel, int start, int end, Span<byte> levels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, resolved.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, end);
        if (levels.Length < end - start) throw new ArgumentException("There must be a level for every unit of the line.", nameof(levels));
        resolved[start..end].CopyTo(levels);

        var reset = true;
        for (var i = end - 1; i >= start; i--)
        {
            var type = classes[i];
            if (type is S or B)
            {
                levels[i - start] = paragraphLevel;
                reset = true;
            }
            else if (reset && (type is WS or LRI or RLI or FSI or PDI || IsRemoved(type, trail[i])))
            {
                levels[i - start] = paragraphLevel;
            }
            else
            {
                reset = false;
            }
        }
        // A surrogate pair is one character: its second unit was reset if its first was whitespace, and only then.
        for (var i = start + 1; i < end; i++)
        {
            if (trail[i]) levels[i - start] = levels[i - start - 1];
        }
    }

    /// <summary>
    /// Rule L2: the display order, left to right, of a line's runs (or characters), given their levels in logical
    /// order. <paramref name="order"/> receives indices into <paramref name="levels"/>. The units of an odd-level run
    /// display in reverse.
    /// </summary>
    public static void Reorder(ReadOnlySpan<byte> levels, Span<int> order)
    {
        if (order.Length < levels.Length) throw new ArgumentException("There must be room for every run.", nameof(order));
        var highest = 0;
        var lowestOdd = int.MaxValue;
        for (var i = 0; i < levels.Length; i++)
        {
            order[i] = i;
            highest = Math.Max(highest, levels[i]);
            if ((levels[i] & 1) == 1) lowestOdd = Math.Min(lowestOdd, levels[i]);
        }
        for (var level = highest; level >= lowestOdd; level--)
        {
            for (var i = 0; i < levels.Length;)
            {
                if (levels[order[i]] < level)
                {
                    i++;
                    continue;
                }
                var end = i + 1;
                while (end < levels.Length && levels[order[end]] >= level) end++;
                order[i..end].Reverse();
                i = end;
            }
        }
    }

    /// <summary>Reads the class of every unit, and checks that a paragraph separator can only end the text.</summary>
    private void Classify(ReadOnlySpan<char> text)
    {
        var n = text.Length;
        if (_original.Length < n || TextBuffers.Oversized<int>(_original.Length, n))
        {
            var capacity = _original.Length < n ? Math.Max(n, _original.Length * 2) : n;
            _original = new BidiClass[capacity];
            _types = new BidiClass[capacity];
            _trail = new bool[capacity];
            _levels = new byte[capacity];
            _matches = new int[capacity];
            _kept = new int[capacity];
            _runs = new int[capacity + 1];
            _runLevels = new byte[capacity];
            _sequence = new int[capacity];
            _sequenceTypes = new BidiClass[capacity];
            _stack = new int[capacity];
        }
        _length = n;
        for (var i = 0; i < n; i++)
        {
            var codePoint = Utf16.CodePointAt(text, i, out var length);
            var type = CharacterData.Get(codePoint).BidiClass;
            if (type == B && i != n - 1 && !(i == n - 2 && text[i] == '\r' && text[i + 1] == '\n'))
                throw new ArgumentException("A paragraph separator can only end the paragraph.", nameof(text));
            _original[i] = type;
            _trail[i] = false;
            if (length == 2)
            {
                _original[i + 1] = BN;
                _trail[i + 1] = true;
                i++;
            }
        }
    }

    /// <summary>BD9: pairs each isolate initiator with its matching PDI (-1 for none), at any depth.</summary>
    private void MatchIsolates()
    {
        var open = 0;
        for (var i = 0; i < _length; i++)
        {
            _matches[i] = -1;
            switch (_original[i])
            {
                case LRI or RLI or FSI:
                    _stack[open++] = i;
                    break;
                case PDI when open > 0:
                    var initiator = _stack[--open];
                    _matches[initiator] = i;
                    _matches[i] = initiator;
                    break;
            }
        }
    }

    /// <summary>
    /// Rules P2 and P3 over the units from <paramref name="start"/> to <paramref name="end"/>: 0 or 1 for the first
    /// strong character outside isolates, or -1 for none.
    /// </summary>
    private int FirstStrongLevel(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            switch (_original[i])
            {
                case L:
                    return 0;
                case R or AL:
                    return 1;
                case LRI or RLI or FSI:
                    if (_matches[i] < 0) return -1;
                    i = _matches[i];
                    break;
            }
        }
        return -1;
    }

    /// <summary>Rules X1 to X8: explicit embedding levels and directional overrides.</summary>
    private void ResolveExplicit()
    {
        Span<Status> stack = stackalloc Status[MaxDepth + 2];
        var depth = 0;
        stack[0] = new Status(ParagraphLevel, ON, false);
        var overflowIsolates = 0;
        var overflowEmbeddings = 0;
        var validIsolates = 0;

        for (var i = 0; i < _length; i++)
        {
            var type = _original[i];
            _types[i] = type;
            var top = stack[depth];
            switch (type)
            {
                case RLE or LRE or RLO or LRO:
                    {
                        _levels[i] = top.Level;
                        var level = type is RLE or RLO ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                            stack[++depth] = new Status((byte)level, type switch { RLO => R, LRO => L, _ => ON }, false);
                        else if (overflowIsolates == 0)
                            overflowEmbeddings++;
                        break;
                    }
                case RLI or LRI or FSI:
                    {
                        _levels[i] = top.Level;
                        if (top.Override != ON) _types[i] = top.Override;
                        var rightToLeft = type == RLI || (type == FSI && FirstStrongLevel(i + 1, _matches[i] < 0 ? _length : _matches[i]) == 1);
                        var level = rightToLeft ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            validIsolates++;
                            stack[++depth] = new Status((byte)level, ON, true);
                        }
                        else
                        {
                            overflowIsolates++;
                        }
                        break;
                    }
                case PDI:
                    if (overflowIsolates > 0)
                    {
                        overflowIsolates--;
                    }
                    else if (validIsolates > 0)
                    {
                        overflowEmbeddings = 0;
                        while (!stack[depth].IsIsolate) depth--;
                        depth--;
                        validIsolates--;
                    }
                    top = stack[depth];
                    _levels[i] = top.Level;
                    if (top.Override != ON) _types[i] = top.Override;
                    break;
                case PDF:
                    if (overflowIsolates == 0)
                    {
                        if (overflowEmbeddings > 0) overflowEmbeddings--;
                        else if (!top.IsIsolate && depth > 0) depth--;
                    }
                    _levels[i] = stack[depth].Level;
                    break;
                case B:
                    _levels[i] = ParagraphLevel;
                    break;
                case BN:
                    _levels[i] = top.Level;
                    break;
                default:
                    _levels[i] = top.Level;
                    if (top.Override != ON) _types[i] = top.Override;
                    break;
            }
        }
    }

    /// <summary>
    /// Rule X10, then W1 to I2 on each isolating run sequence: the level runs of the units X9 keeps, linked from an
    /// isolate initiator to its matching PDI.
    /// </summary>
    private void ResolveImplicit(ReadOnlySpan<char> text)
    {
        // X9: the units that take part.
        var kept = 0;
        for (var i = 0; i < _length; i++)
        {
            if (!IsRemoved(i)) _kept[kept++] = i;
        }
        // BD7: level runs, as their first positions in _kept, with an end sentinel, and their explicit levels,
        // which X10 compares even after I1 and I2 have raised the levels of the runs resolved before.
        var runCount = 0;
        for (var k = 0; k < kept; k++)
        {
            if (k > 0 && _levels[_kept[k]] == _levels[_kept[k - 1]]) continue;
            _runLevels[runCount] = _levels[_kept[k]];
            _runs[runCount++] = k;
        }
        _runs[runCount] = kept;

        for (var r = 0; r < runCount; r++)
        {
            var first = _kept[_runs[r]];
            if (_original[first] == PDI && _matches[first] >= 0) continue; // it continues the sequence of its initiator

            // BD13: append the runs that continue at the matching PDI of the initiator each one ends with.
            var length = 0;
            var run = r;
            while (true)
            {
                for (var k = _runs[run]; k < _runs[run + 1]; k++) _sequence[length++] = _kept[k];
                var last = _kept[_runs[run + 1] - 1];
                if (_original[last] is not (LRI or RLI or FSI) || _matches[last] < 0) break;
                var next = _kept.AsSpan(0, kept).BinarySearch(_matches[last]);
                var nextRun = _runs.AsSpan(0, runCount).BinarySearch(next);
                if (nextRun < 0) break; // the matching PDI does not start a level run: the isolate did not raise the level
                run = nextRun;
            }

            // X10: sos and eos, from the higher level on each side of the sequence.
            var level = _runLevels[r];
            var before = r > 0 ? _runLevels[r - 1] : ParagraphLevel;
            var after = _original[_sequence[length - 1]] is LRI or RLI or FSI || run + 1 >= runCount ? ParagraphLevel : _runLevels[run + 1];
            var sos = (Math.Max(level, before) & 1) == 1 ? R : L;
            var eos = (Math.Max(level, after) & 1) == 1 ? R : L;
            ResolveSequence(text, _sequence.AsSpan(0, length), level, sos, eos);
        }
    }

    /// <summary>Rules W1 to W7, N0 to N2, I1 and I2 on one isolating run sequence.</summary>
    private void ResolveSequence(ReadOnlySpan<char> text, ReadOnlySpan<int> sequence, byte level, BidiClass sos, BidiClass eos)
    {
        var types = _sequenceTypes.AsSpan(0, sequence.Length);
        for (var p = 0; p < sequence.Length; p++) types[p] = _types[sequence[p]];

        // W1: nonspacing marks take the type of what they follow; after an isolate initiator or PDI, ON.
        var previous = sos;
        for (var p = 0; p < types.Length; p++)
        {
            if (types[p] == NSM) types[p] = previous;
            else previous = types[p] is LRI or RLI or FSI or PDI ? ON : types[p];
        }
        // W2, W3: European numbers after Arabic letters are Arabic numbers; Arabic letters are R.
        var strong = sos;
        for (var p = 0; p < types.Length; p++)
        {
            if (types[p] is L or R or AL) strong = types[p];
            else if (types[p] == EN && strong == AL) types[p] = AN;
        }
        for (var p = 0; p < types.Length; p++)
        {
            if (types[p] == AL) types[p] = R;
        }
        // W4: a single separator between two numbers of the same kind joins them.
        for (var p = 1; p + 1 < types.Length; p++)
        {
            if (types[p] == ES && types[p - 1] == EN && types[p + 1] == EN) types[p] = EN;
            else if (types[p] == CS && types[p - 1] is EN or AN && types[p + 1] == types[p - 1]) types[p] = types[p - 1];
        }
        // W5: terminators next to a European number are part of it.
        for (var p = 0; p < types.Length;)
        {
            if (types[p] != ET)
            {
                p++;
                continue;
            }
            var end = p + 1;
            while (end < types.Length && types[end] == ET) end++;
            if ((p > 0 && types[p - 1] == EN) || (end < types.Length && types[end] == EN)) types[p..end].Fill(EN);
            p = end;
        }
        // W6, W7: the remaining separators and terminators are neutral; European numbers in left-to-right text are L.
        strong = sos;
        for (var p = 0; p < types.Length; p++)
        {
            if (types[p] is ES or ET or CS) types[p] = ON;
            if (types[p] is L or R) strong = types[p];
            else if (types[p] == EN && strong == L) types[p] = L;
        }

        var embedding = (level & 1) == 1 ? R : L;
        ResolveBrackets(text, sequence, types, embedding, sos);

        // N1, N2: a run of neutrals takes the direction around it if both sides agree (numbers count as R), the
        // embedding direction otherwise.
        for (var p = 0; p < types.Length;)
        {
            if (!IsNeutral(types[p]))
            {
                p++;
                continue;
            }
            var end = p + 1;
            while (end < types.Length && IsNeutral(types[end])) end++;
            var leading = p > 0 ? StrongDirection(types[p - 1]) : sos;
            var trailing = end < types.Length ? StrongDirection(types[end]) : eos;
            types[p..end].Fill(leading == trailing ? leading : embedding);
            p = end;
        }

        // I1, I2.
        for (var p = 0; p < types.Length; p++)
        {
            var type = types[p];
            _levels[sequence[p]] = (byte)(level + ((level & 1) == 0
                ? type switch { R => 1, AN or EN => 2, _ => 0 }
                : type is L or EN or AN ? 1 : 0));
        }
    }

    /// <summary>BD16 and rule N0: bracket pairs take a direction together, from what they enclose and what precedes them.</summary>
    private void ResolveBrackets(ReadOnlySpan<char> text, ReadOnlySpan<int> sequence, Span<BidiClass> types, BidiClass embedding, BidiClass sos)
    {
        // BD16: find the pairs, giving up on the sequence if brackets nest deeper than 63.
        Span<(int Bracket, int Position)> open = stackalloc (int, int)[MaxOpenBrackets];
        var openCount = 0;
        var pairCount = 0;
        for (var p = 0; p < sequence.Length; p++)
        {
            if (types[p] != ON) continue;
            var codePoint = Utf16.CodePointAt(text, sequence[p], out _);
            var bracket = CharacterData.Get(codePoint).BidiPairedBracketType;
            if (bracket == BidiPairedBracketType.Open)
            {
                if (openCount == MaxOpenBrackets)
                {
                    pairCount = 0;
                    break;
                }
                open[openCount++] = (Canonical(CharacterData.PairedBracket(codePoint)), p);
            }
            else if (bracket == BidiPairedBracketType.Close)
            {
                var closing = Canonical(codePoint);
                for (var k = openCount - 1; k >= 0; k--)
                {
                    if (open[k].Bracket != closing) continue;
                    if (_pairs.Length == pairCount) Array.Resize(ref _pairs, Math.Max(16, pairCount * 2));
                    _pairs[pairCount++] = new BracketPair(open[k].Position, p);
                    openCount = k;
                    break;
                }
            }
        }
        var pairs = _pairs.AsSpan(0, pairCount);
        pairs.Sort();

        var opposite = embedding == L ? R : L;
        foreach (var (opening, closing) in pairs)
        {
            var inside = ON;
            for (var p = opening + 1; p < closing; p++)
            {
                var direction = StrongDirection(types[p]);
                if (direction == embedding)
                {
                    inside = embedding;
                    break;
                }
                if (direction == opposite) inside = opposite;
            }
            if (inside == ON) continue; // N0 d: nothing strong inside, leave the pair to N1 and N2

            var resolved = embedding;
            if (inside == opposite)
            {
                // N0 c: the opposite direction only if the context before the pair has it too.
                var context = sos;
                for (var p = opening - 1; p >= 0; p--)
                {
                    var direction = StrongDirection(types[p]);
                    if (direction == ON) continue;
                    context = direction;
                    break;
                }
                resolved = context;
            }
            SetBracket(sequence, types, opening, resolved);
            SetBracket(sequence, types, closing, resolved);
        }
    }

    /// <summary>Gives a bracket its direction, and the nonspacing marks right after it the same (N0).</summary>
    private void SetBracket(ReadOnlySpan<int> sequence, Span<BidiClass> types, int position, BidiClass direction)
    {
        types[position] = direction;
        // The marks' types before W1, which _types still holds for this sequence.
        for (var p = position + 1; p < sequence.Length && _types[sequence[p]] == NSM; p++) types[p] = direction;
    }

    /// <summary>The bracket U+2329 and U+232A are canonically equivalent to (U+3008, U+3009); BD16 compares them as such.</summary>
    private static int Canonical(int bracket) => CharacterData.TryDecompose(bracket, out var first, out var second) && second == 0 ? first : bracket;

    /// <summary>L, or R for R, EN and AN (as N0 and N1 count numbers), or ON for anything else.</summary>
    private static BidiClass StrongDirection(BidiClass type) => type switch
    {
        L => L,
        R or EN or AN => R,
        _ => ON,
    };

    /// <summary>NI: neutrals and isolate formatting characters.</summary>
    private static bool IsNeutral(BidiClass type) => type is B or S or WS or ON or LRI or RLI or FSI or PDI;

    /// <summary>X9: embedding and override controls, PDF and BN are left out, and so is the second unit of a surrogate pair.</summary>
    private bool IsRemoved(int i) => IsRemoved(_original[i], _trail[i]);

    /// <summary>Whether rule X9 removes a unit: an embedding or override control, PDF, BN, or the second unit of a surrogate pair.</summary>
    private static bool IsRemoved(BidiClass type, bool trail) => trail || type is RLE or LRE or RLO or LRO or PDF or BN;

    /// <summary>An entry of the directional status stack.</summary>
    private readonly record struct Status(byte Level, BidiClass Override, bool IsIsolate);

    /// <summary>A bracket pair, as positions in its isolating run sequence, ordered by the opening bracket.</summary>
    private readonly record struct BracketPair(int Opening, int Closing) : IComparable<BracketPair>
    {
        public int CompareTo(BracketPair other) => Opening.CompareTo(other.Opening);
    }
}
