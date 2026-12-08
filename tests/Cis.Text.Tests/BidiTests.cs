using System.Diagnostics;
using System.Globalization;
using System.Text;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// The bidirectional algorithm against both Unicode conformance files, and what they leave out by their own headers:
/// lines that end inside a paragraph, the levels of the characters X9 removes, surrogate pairs, paragraph separators,
/// and input built to be slow.
/// </summary>
public class BidiTests
{
    /// <summary>A character of each class, for BidiTest.txt, which lists classes: ON is not a bracket, B is U+2029.</summary>
    private static readonly Dictionary<string, int> s_representatives = new()
    {
        ["L"] = 'a',
        ["R"] = 0x05D0,
        ["AL"] = 0x0627,
        ["EN"] = '1',
        ["ES"] = '+',
        ["ET"] = '#',
        ["AN"] = 0x0660,
        ["CS"] = ',',
        ["NSM"] = 0x0300,
        ["BN"] = 0x00AD,
        ["B"] = 0x2029,
        ["S"] = '\t',
        ["WS"] = ' ',
        ["ON"] = '!',
        ["LRE"] = 0x202A,
        ["RLE"] = 0x202B,
        ["PDF"] = 0x202C,
        ["LRO"] = 0x202D,
        ["RLO"] = 0x202E,
        ["LRI"] = 0x2066,
        ["RLI"] = 0x2067,
        ["FSI"] = 0x2068,
        ["PDI"] = 0x2069,
    };

    [Fact]
    public void The_representatives_have_their_classes()
    {
        foreach (var (name, codePoint) in s_representatives)
        {
            Assert.Equal(Enum.Parse<BidiClass>(name), CharacterData.Get(codePoint).BidiClass);
            Assert.Equal(BidiPairedBracketType.None, CharacterData.Get(codePoint).BidiPairedBracketType);
        }
    }

    [Fact]
    public void Every_case_of_BidiTest_passes()
    {
        var bidi = new BidiParagraph();
        var failures = new List<string>();
        var cases = 0;
        string[] levels = [];
        string[] order = [];
        foreach (var (number, line) in UnicodeTestData.Lines("BidiTest"))
        {
            if (line.StartsWith("@Levels:", StringComparison.Ordinal))
            {
                levels = line["@Levels:".Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                continue;
            }
            if (line.StartsWith("@Reorder:", StringComparison.Ordinal))
            {
                order = line["@Reorder:".Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                continue;
            }
            var fields = line.Split(';');
            var classes = fields[0].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var text = string.Concat(classes.Select(c => char.ConvertFromUtf32(s_representatives[c])));
            var directions = int.Parse(fields[1].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            foreach (var (bit, direction) in new[] { (1, BidiDirection.Auto), (2, BidiDirection.LeftToRight), (4, BidiDirection.RightToLeft) })
            {
                if ((directions & bit) == 0) continue;
                cases++;
                var (actualLevels, actualOrder) = Run(bidi, text, direction);
                if (!Matches(actualLevels, levels) || !actualOrder.SequenceEqual(order.Select(int.Parse)))
                {
                    failures.Add($"line {number}: {line} as {direction} gave levels [{Levels(actualLevels)}], order [{string.Join(' ', actualOrder)}]; "
                        + $"expected [{string.Join(' ', levels)}], [{string.Join(' ', order)}]");
                }
            }
        }
        Assert.True(cases > 400_000, $"Only {cases} cases were read.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases} cases failed:\n{string.Join('\n', failures.Take(40))}");
    }

    [Fact]
    public void Every_case_of_BidiCharacterTest_passes()
    {
        var bidi = new BidiParagraph();
        var failures = new List<string>();
        var cases = 0;
        foreach (var (number, line) in UnicodeTestData.Lines("BidiCharacterTest"))
        {
            cases++;
            var fields = line.Split(';');
            var codePoints = fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => int.Parse(c, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            var text = string.Concat(codePoints.Select(char.ConvertFromUtf32));
            var direction = fields[1] switch { "0" => BidiDirection.LeftToRight, "1" => BidiDirection.RightToLeft, _ => BidiDirection.Auto };
            var levels = fields[3].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var order = fields[4].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse);
            var (actualLevels, actualOrder) = Run(bidi, text, direction);
            if (bidi.ParagraphLevel != int.Parse(fields[2], CultureInfo.InvariantCulture) || !Matches(actualLevels, levels) || !actualOrder.SequenceEqual(order))
            {
                failures.Add($"line {number}: {line} gave paragraph level {bidi.ParagraphLevel}, levels [{Levels(actualLevels)}], order [{string.Join(' ', actualOrder)}]");
            }
        }
        Assert.True(cases > 90_000, $"Only {cases} cases were read.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases} cases failed:\n{string.Join('\n', failures.Take(40))}");
    }

    [Fact]
    public void A_line_that_ends_inside_a_paragraph_puts_its_trailing_spaces_at_the_paragraph_level()
    {
        // Two Hebrew words in a left-to-right paragraph: the space between them is right to left, unless a line ends after it.
        var text = Text(0x05D0, 0x05D1, ' ', 0x05D2, 0x05D3);
        var bidi = new BidiParagraph();
        bidi.Resolve(text, BidiDirection.LeftToRight);
        Assert.Equal([1, 1, 1, 1, 1], bidi.Levels.ToArray());
        var first = new byte[3];
        bidi.GetLineLevels(0, 3, first);
        Assert.Equal([1, 1, 0], first);
        var second = new byte[2];
        bidi.GetLineLevels(3, 5, second);
        Assert.Equal([1, 1], second);
    }

    [Fact]
    public void Removed_characters_take_the_level_of_the_character_before_them()
    {
        // A ZWJ (BN) between Arabic letters in a left-to-right paragraph stays in their run, so the letters shape together.
        var bidi = new BidiParagraph();
        bidi.Resolve(Text('a', ' ', 0x0628, 0x200D, 0x0628), BidiDirection.LeftToRight);
        Assert.Equal([0, 0, 1, 1, 1], bidi.Levels.ToArray());
        // At the start of the paragraph, the paragraph level.
        bidi.Resolve(Text(0x200D, 0x0628), BidiDirection.LeftToRight);
        Assert.Equal([0, 1], bidi.Levels.ToArray());
    }

    [Fact]
    public void A_surrogate_pair_keeps_one_level_at_the_end_of_a_line()
    {
        // U+1D400 MATHEMATICAL BOLD CAPITAL A is L; at the end of a right-to-left line its units must not split.
        var text = Text(0x05D0, ' ', 0x1D400);
        var bidi = new BidiParagraph();
        bidi.Resolve(text, BidiDirection.RightToLeft);
        Assert.Equal([1, 1, 2, 2], bidi.Levels.ToArray());
        var line = new byte[4];
        bidi.GetLineLevels(0, 4, line);
        Assert.Equal([1, 1, 2, 2], line);
        // Its strong class decides an automatic paragraph's direction.
        bidi.Resolve(Text(0x1D400, 0x05D0), BidiDirection.Auto);
        Assert.Equal(0, bidi.ParagraphLevel);
        // A supplementary right-to-left letter: U+10800 CYPRIOT SYLLABLE A.
        bidi.Resolve(Text(0x10800, 'a'), BidiDirection.Auto);
        Assert.Equal(1, bidi.ParagraphLevel);
        Assert.Equal([1, 1, 2], bidi.Levels.ToArray());
    }

    [Fact]
    public void Paragraphs_end_at_their_separators_and_CR_LF_ends_one()
    {
        Assert.Equal(3, BidiParagraph.ParagraphLength("ab\ncd"));
        Assert.Equal(4, BidiParagraph.ParagraphLength("ab\r\ncd"));
        Assert.Equal(3, BidiParagraph.ParagraphLength("ab\r"));
        Assert.Equal(3, BidiParagraph.ParagraphLength(Text('a', 'b', 0x2029, 'c')));
        Assert.Equal(2, BidiParagraph.ParagraphLength("ab"));
        // LINE SEPARATOR breaks lines but not paragraphs.
        Assert.Equal(3, BidiParagraph.ParagraphLength(Text('a', 0x2028, 'b')));

        var bidi = new BidiParagraph();
        bidi.Resolve(Text(0x05D0, '\r', '\n'), BidiDirection.Auto);
        Assert.Equal(1, bidi.ParagraphLevel);
        Assert.Throws<ArgumentException>(() => bidi.Resolve("a\nb", BidiDirection.Auto));
        Assert.Throws<ArgumentException>(() => bidi.Resolve("a\n\r", BidiDirection.Auto));
    }

    [Fact]
    public void Runs_reorder_by_level()
    {
        // The runs of the fourth L2 example of UAX #9: reversing levels 4, 3-4, 2-4, then 1-4.
        var order = new int[6];
        BidiParagraph.Reorder([1, 2, 4, 3, 2, 1], order);
        Assert.Equal([5, 1, 3, 2, 4, 0], order);
        BidiParagraph.Reorder([0, 1, 0], order);
        Assert.Equal([0, 1, 2], order[..3]);
        BidiParagraph.Reorder([1, 1], order);
        Assert.Equal([1, 0], order[..2]);
        BidiParagraph.Reorder([], order);
    }

    [Fact]
    public void Deep_isolates_and_many_brackets_resolve_in_linear_time()
    {
        var bidi = new BidiParagraph();
        foreach (var text in new[]
        {
            new string((char)0x2067, 100_000), // unmatched RLIs: all but the first 125 overflow
            new string((char)0x2068, 50_000) + new string((char)0x2069, 50_000), // FSIs, each looking ahead for a strong character
            new string('(', 100_000) + new string(')', 100_000), // past 63 open brackets, BD16 gives up
            string.Concat(Enumerable.Repeat("(" + Text(0x05D0) + ") ", 50_000)), // many pairs, each needing context
            string.Concat(Enumerable.Repeat("a" + Text(0x202B), 100_000)), // embeddings past the depth limit
        })
        {
            var watch = Stopwatch.StartNew();
            bidi.Resolve(text, BidiDirection.LeftToRight);
            Assert.True(watch.ElapsedMilliseconds < 2000, $"Took {watch.ElapsedMilliseconds} ms for a text starting {(int)text[0]:X4}.");
            Assert.All(bidi.Levels.ToArray(), level => Assert.InRange(level, 0, BidiParagraph.MaxDepth + 1));
        }
    }

    [Fact]
    public void Random_text_resolves_to_valid_levels_and_orders()
    {
        // Characters from every class, brackets, surrogates (paired and lone), and separators only at the end.
        int[] pool = [.. s_representatives.Values.Where(c => c != 0x2029), '(', ')', '[', ']', 0x2329, 0x3009, 0x1D400, 0x10800, 0x200D];
        var random = new Random(1234);
        var bidi = new BidiParagraph();
        var text = new StringBuilder();
        for (var round = 0; round < 3000; round++)
        {
            text.Clear();
            var length = random.Next(0, 80);
            for (var i = 0; i < length; i++) text.Append(char.ConvertFromUtf32(pool[random.Next(pool.Length)]));
            if (random.Next(4) == 0) text.Insert(random.Next(text.Length + 1), (char)(random.Next(2) == 0 ? 0xD800 : 0xDC00));
            if (random.Next(4) == 0) text.Append((char)0x2029);
            var direction = (BidiDirection)random.Next(3);
            bidi.Resolve(text.ToString(), direction);

            var levels = new byte[text.Length];
            bidi.GetLineLevels(0, text.Length, levels);
            Assert.All(levels, level => Assert.InRange(level, 0, BidiParagraph.MaxDepth + 1));
            var order = new int[text.Length];
            BidiParagraph.Reorder(levels, order);
            Assert.Equal(Enumerable.Range(0, text.Length), order.Order());
        }
    }

    [Fact]
    public void Resolving_again_allocates_nothing()
    {
        var text = Text(0x05D0, ' ', '(', 'a', 0x2067, '1', ',', '2', 0x2069, ')', 0x0300, ' ', 0x0627, 0x0661, 0x200D, '.');
        var bidi = new BidiParagraph();
        bidi.Resolve(text, BidiDirection.Auto);
        var levels = new byte[text.Length];
        var order = new int[text.Length];
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++)
            {
                bidi.Resolve(text, BidiDirection.Auto);
                bidi.GetLineLevels(0, text.Length, levels);
                BidiParagraph.Reorder(levels, order);
            }
        }));
    }

    /// <summary>Resolves one line, as the conformance files do: levels after L1, and the display order without removed characters.</summary>
    private static (byte[] Levels, List<int> Order) Run(BidiParagraph bidi, string text, BidiDirection direction)
    {
        bidi.Resolve(text, direction);
        var levels = new byte[text.Length];
        bidi.GetLineLevels(0, text.Length, levels);

        // Reorder by run, as layout does, then list the units of each run in display order.
        var runStarts = new List<int>();
        for (var i = 0; i < levels.Length; i++)
        {
            if (i == 0 || levels[i] != levels[i - 1]) runStarts.Add(i);
        }
        var runLevels = runStarts.Select(s => levels[s]).ToArray();
        var runOrder = new int[runLevels.Length];
        BidiParagraph.Reorder(runLevels, runOrder);

        // Code point indices, as the files count.
        var codePointIndex = new int[text.Length];
        for (int i = 0, c = 0; i < text.Length; i++)
        {
            codePointIndex[i] = c;
            if (!(char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))) c++;
        }
        var order = new List<int>();
        foreach (var run in runOrder)
        {
            var start = runStarts[run];
            var end = run + 1 < runStarts.Count ? runStarts[run + 1] : text.Length;
            for (var k = 0; k < end - start; k++)
            {
                var i = (levels[start] & 1) == 1 ? end - 1 - k : start + k;
                if (char.IsLowSurrogate(text[i]) && i > 0 && char.IsHighSurrogate(text[i - 1])) continue;
                if (!IsRemoved(text, i)) order.Add(codePointIndex[i]);
            }
        }

        // Levels per code point.
        var perCodePoint = new List<byte>();
        for (var i = 0; i < text.Length; i++)
        {
            if (!(char.IsLowSurrogate(text[i]) && i > 0 && char.IsHighSurrogate(text[i - 1]))) perCodePoint.Add(levels[i]);
        }
        return ([.. perCodePoint], order);
    }

    private static bool IsRemoved(string text, int i) =>
        CharacterData.Get(char.ConvertToUtf32(text, i)).BidiClass is BidiClass.RLE or BidiClass.LRE or BidiClass.RLO or BidiClass.LRO or BidiClass.PDF or BidiClass.BN;

    /// <summary>Whether the levels match the expected ones, where an x (a removed character) matches anything.</summary>
    private static bool Matches(byte[] actual, string[] expected)
    {
        if (actual.Length != expected.Length) return false;
        for (var i = 0; i < actual.Length; i++)
        {
            if (expected[i] != "x" && expected[i] != actual[i].ToString(CultureInfo.InvariantCulture)) return false;
        }
        return true;
    }

    private static string Levels(byte[] levels) => string.Join(' ', levels);

    private static string Text(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));
}
