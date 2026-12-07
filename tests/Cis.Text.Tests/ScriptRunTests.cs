namespace Cis.Text.Tests;

/// <summary>Script runs: what joins a run, what starts one, and how brackets carry their script.</summary>
public class ScriptRunTests
{
    [Theory]
    [InlineData("hello, world", "Latin:hello, world")]
    [InlineData("abc (日本) def", "Latin:abc (|Han:日本|Latin:) def")] // the closing bracket goes with the opening one
    [InlineData("русский (english) русский", "Cyrillic:русский (|Latin:english|Cyrillic:) русский")]
    [InlineData("日本語のテキスト", "Han:日本語|Hiragana:の|Katakana:テキスト")]
    [InlineData("ラーメン", "Katakana:ラーメン")] // the prolonged sound mark is Hiragana or Katakana
    [InlineData("123 abc", "Latin:123 abc")] // leading digits take the script that follows
    [InlineData("  !? ", "Common:  !? ")]
    [InlineData("abc) 日本", "Latin:abc) |Han:日本")] // an unmatched closing bracket is like any punctuation
    [InlineData("नमस्ते। বাংলা", "Devanagari:नमस्ते। |Bengali:বাংলা")] // the danda is shared by both scripts
    [InlineData("مرحبا، world", "Arabic:مرحبا، |Latin:world")] // so is the Arabic comma
    [InlineData("abc ༺ཀ༻", "Latin:abc |Tibetan:༺ཀ༻")] // Tibetan brackets are Tibetan
    [InlineData("𐌰𐌱 abc", "Gothic:𐌰𐌱 |Latin:abc")] // supplementary characters
    [InlineData("a〈日〉b", "Latin:a|Han:〈日〉|Latin:b")] // CJK brackets are used only with CJK scripts
    public void Runs_of_common_text(string text, string expected) => Assert.Equal(expected, Runs(text));

    [Fact]
    public void Marks_join_the_character_before_them_or_the_script_after()
    {
        // U+0301 COMBINING ACUTE ACCENT is Inherited.
        Assert.Equal("Cyrillic:" + Text('а', 'б', 0x0301), Runs(Text('а', 'б', 0x0301)));
        Assert.Equal("Latin:" + Text(0x0301, 'a', 'b'), Runs(Text(0x0301, 'a', 'b')));
        // Unassigned and private-use characters (Unknown) join too.
        Assert.Equal("Latin:" + Text('a', 0xE000, 0x0378, 'b'), Runs(Text('a', 0xE000, 0x0378, 'b')));
    }

    [Fact]
    public void A_full_bracket_stack_forgets_the_outermost_bracket()
    {
        // With room for one bracket, the "(" is forgotten when "[" opens, so ")" no longer returns to the Latin script.
        Assert.Equal("Latin:a(|Han:日[|Latin:b|Han:]|Latin:) c", Runs("a(日[b]) c", stackSize: 2));
        Assert.Equal("Latin:a(|Han:日[|Latin:b|Han:]) |Latin:c", Runs("a(日[b]) c", stackSize: 1));
        // Deep nesting never fails.
        var deep = new string('(', 1000) + "日" + new string(')', 1000) + "a";
        Assert.Equal($"Han:{deep[..^1]}|Latin:a", Runs(deep));
    }

    [Fact]
    public void Empty_text_has_no_runs()
    {
        Span<ScriptRuns.OpenBracket> brackets = stackalloc ScriptRuns.OpenBracket[ScriptRuns.BracketStackSize];
        var runs = new ScriptRuns("", brackets);
        Assert.False(runs.MoveNext(out _, out _, out _));
    }

    [Fact]
    public void Inherited_Common_and_Unknown_are_the_last_scripts()
    {
        // ScriptRuns keeps sets of the scripts before them in 192 bits.
        var scripts = Enum.GetValues<Script>();
        Assert.Equal([Script.Inherited, Script.Common, Script.Unknown], scripts.OrderBy(s => s).TakeLast(3));
        Assert.True((int)Script.Inherited <= 192);
    }

    [Fact]
    public void Runs_cover_the_text_in_order_for_any_input()
    {
        var random = new Random(99);
        int[] pool = ['a', 'b', ' ', '(', ')', '[', ']', 0x0301, 0x05D0, 0x0627, 0x060C, 0x0964, 0x0915, 0x6C38, 0x3042, 0x30FC, 0x30A2, 0x0F3A, 0x0F3B, 0x10330, 0xD800, 0xDC00];
        Span<ScriptRuns.OpenBracket> brackets = stackalloc ScriptRuns.OpenBracket[2];
        for (var round = 0; round < 2000; round++)
        {
            var builder = new System.Text.StringBuilder();
            for (var i = random.Next(40); i > 0; i--)
            {
                var c = pool[random.Next(pool.Length)];
                if (c is 0xD800 or 0xDC00) builder.Append((char)c); // lone surrogates
                else builder.Append(char.ConvertFromUtf32(c));
            }
            var text = builder.ToString();
            var runs = new ScriptRuns(text, brackets);
            var position = 0;
            while (runs.MoveNext(out var start, out var end, out _))
            {
                Assert.Equal(position, start);
                Assert.True(end > start);
                position = end;
            }
            Assert.Equal(text.Length, position);
        }
    }

    private static string Runs(string text, int stackSize = ScriptRuns.BracketStackSize)
    {
        Span<ScriptRuns.OpenBracket> brackets = stackalloc ScriptRuns.OpenBracket[stackSize];
        var runs = new ScriptRuns(text, brackets);
        var parts = new List<string>();
        while (runs.MoveNext(out var start, out var end, out var script)) parts.Add($"{script}:{text[start..end]}");
        return string.Join('|', parts);
    }

    private static string Text(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));
}
