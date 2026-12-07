namespace Cis.Text;

/// <summary>
/// Splits text into runs of one script, for shaping: each run is shaped with one script's rules, and usually one font.
/// </summary>
/// <remarks>
/// <para>
/// Characters of the Common, Inherited and Unknown scripts (spaces, punctuation, digits, combining marks, symbols,
/// unassigned and private-use characters) join the run around them; text that starts with them takes the script of
/// what follows, and text of nothing else is Common. A character used by several scripts (its Script_Extensions, such
/// as the Devanagari danda or the Arabic comma) joins a run of any of them, and a run of only such characters narrows
/// its script to the ones they share. A closing bracket takes the script of its opening bracket, so "abc (日本) def"
/// gives the closing parenthesis to the Latin text, as in the opening one.
/// </para>
/// <para>
/// Open brackets are tracked on a stack the caller provides (<see cref="BracketStackSize"/> is enough for real
/// text); when it is full, the outermost bracket is forgotten. Nothing is allocated.
/// </para>
/// </remarks>
internal ref struct ScriptRuns
{
    /// <summary>A bracket stack size deep enough for any real text.</summary>
    public const int BracketStackSize = 32;

    private readonly ReadOnlySpan<char> _text;
    private readonly Span<OpenBracket> _brackets;
    private int _bracketCount;
    private int _runBrackets; // the brackets from here up were opened in the current run
    private int _position;

    /// <param name="text">The text to split.</param>
    /// <param name="brackets">Room for the open brackets the runs remember, usually <see cref="BracketStackSize"/> entries.</param>
    public ScriptRuns(ReadOnlySpan<char> text, Span<OpenBracket> brackets)
    {
        if (brackets.IsEmpty) throw new ArgumentException("There must be room for at least one bracket.", nameof(brackets));
        _text = text;
        _brackets = brackets;
    }

    /// <summary>Finds the next run: from <paramref name="start"/> to <paramref name="end"/>, in <paramref name="script"/>.</summary>
    public bool MoveNext(out int start, out int end, out Script script)
    {
        start = _position;
        if (_position >= _text.Length)
        {
            end = start;
            script = Script.Common;
            return false;
        }

        var set = default(ScriptSet);
        var constrained = false;
        _runBrackets = _bracketCount;
        var i = _position;
        while (i < _text.Length)
        {
            var codePoint = Utf16.CodePointAt(_text, i, out var length);
            var properties = CharacterData.Get(codePoint);
            var bracket = properties.BidiPairedBracketType;
            var closes = bracket == BidiPairedBracketType.Close ? Match(Canonical(codePoint)) : -1;
            if (!ScriptSet.TryOf(codePoint, properties, out var scripts))
            {
                // A closing bracket whose opening one is in an earlier run of known script is in that script; any
                // other character of no script of its own joins this run.
                if (closes < 0 || closes >= _runBrackets || _brackets[closes].Script == Script.Common)
                {
                    Consume(bracket, codePoint, closes);
                    i += length;
                    continue;
                }
                scripts = ScriptSet.Of(_brackets[closes].Script);
            }

            var narrowed = constrained ? set.Intersect(scripts) : scripts;
            if (narrowed.IsEmpty) break; // this character starts the next run
            set = narrowed;
            constrained = true;
            Consume(bracket, codePoint, closes);
            i += length;
        }

        script = constrained ? set.First : Script.Common;
        // The brackets this run opened and left open belong to its script.
        for (var k = _runBrackets; k < _bracketCount; k++) _brackets[k] = _brackets[k] with { Script = script };
        end = _position = i;
        return true;
    }

    /// <summary>Takes a character into the run: an opening bracket opens, a closing one closes its opening one and those inside.</summary>
    private void Consume(BidiPairedBracketType bracket, int codePoint, int closes)
    {
        if (bracket == BidiPairedBracketType.Open)
        {
            Push(Canonical(CharacterData.PairedBracket(codePoint)));
        }
        else if (closes >= 0)
        {
            _bracketCount = closes;
            _runBrackets = Math.Min(_runBrackets, closes);
        }
    }

    /// <summary>Opens a bracket that the closing bracket <paramref name="closing"/> closes; when the stack is full, the oldest is dropped.</summary>
    private void Push(int closing)
    {
        if (_bracketCount == _brackets.Length)
        {
            _brackets[1..].CopyTo(_brackets);
            _bracketCount--;
            _runBrackets = Math.Max(0, _runBrackets - 1);
        }
        _brackets[_bracketCount++] = new OpenBracket(closing, Script.Common);
    }

    /// <summary>The innermost open bracket that <paramref name="closing"/> closes, or -1.</summary>
    private readonly int Match(int closing)
    {
        for (var k = _bracketCount - 1; k >= 0; k--)
        {
            if (_brackets[k].Closing == closing) return k;
        }
        return -1;
    }

    /// <summary>U+2329 and U+232A are canonically equivalent to U+3008 and U+3009, and pair with them.</summary>
    private static int Canonical(int bracket) => CharacterData.TryDecompose(bracket, out var first, out var second) && second == 0 ? first : bracket;

    /// <summary>An open bracket: the closing bracket that pairs with it, and the script of the run it is in (Common until known).</summary>
    public readonly record struct OpenBracket(int Closing, Script Script);

    /// <summary>A set of the scripts below Inherited, as a bit per script.</summary>
    private readonly record struct ScriptSet(ulong Low, ulong Middle, ulong High)
    {
        public bool IsEmpty => (Low | Middle | High) == 0;

        /// <summary>The script of the set with the lowest value.</summary>
        public Script First => (Script)(Low != 0 ? ulong.TrailingZeroCount(Low)
            : Middle != 0 ? 64 + ulong.TrailingZeroCount(Middle)
            : 128 + ulong.TrailingZeroCount(High));

        public ScriptSet Intersect(ScriptSet other) => new(Low & other.Low, Middle & other.Middle, High & other.High);

        public static ScriptSet Of(Script script) => default(ScriptSet).With((int)script);

        /// <summary>The scripts a character is used with, or false for one that joins any run.</summary>
        public static bool TryOf(int codePoint, CharacterProperties properties, out ScriptSet scripts)
        {
            scripts = default;
            if (properties.HasScriptExtensions)
            {
                foreach (var script in CharacterData.ScriptExtensions(codePoint))
                {
                    if (script < (int)Script.Inherited) scripts = scripts.With(script);
                }
            }
            else if (properties.Script < Script.Inherited)
            {
                scripts = Of(properties.Script);
            }
            return !scripts.IsEmpty;
        }

        private ScriptSet With(int script) => script switch
        {
            < 64 => this with { Low = Low | (1UL << script) },
            < 128 => this with { Middle = Middle | (1UL << (script - 64)) },
            _ => this with { High = High | (1UL << (script - 128)) },
        };
    }
}
