using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>
/// The test fonts with Apple layout tables (kerx, ankr, morx, mort, feat, ltag, trak) and the legacy kern table
/// (AatTest-*.ttf), for the shaping reference; two more are built on the same glyphs: one whose GDEF HarfBuzz ignores
/// by its tables' lengths, and its twin. This is their data: the glyph set, the feature files their GDEF, GPOS and
/// GSUB are compiled from, and their Apple tables, assembled byte by byte; and the font files built from it.
/// </summary>
/// <remarks>
/// The fonts are made here from nothing, so they carry no one else's license: simple rectangles for ASCII letters, a
/// few punctuation marks and three combining marks, with GDEF classes, and optionally a GPOS that attaches the marks.
/// Their kern, kerx, ankr, morx, mort, feat, trak and STAT tables are assembled byte by byte, to reach the formats and
/// header forms fontTools doesn't write and to break them on purpose.
/// <para>Glyph ids follow <see cref="Glyphs"/>, so the tables below name glyphs by their position there.</para>
/// </remarks>
internal static class AatTestFonts
{
    // --- the glyph set ---

    public const string Lower = "abcdefghijklmnopqrstuvwxyz";
    public const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The combining marks and their characters, in glyph order.</summary>
    public static readonly IReadOnlyList<(string Name, int CodePoint)> Marks =
        [("gravecomb", 0x0300), ("acutecomb", 0x0301), ("dotbelowcomb", 0x0323)];

    /// <summary>The punctuation glyphs and their characters, in glyph order.</summary>
    public static readonly IReadOnlyList<(string Name, int CodePoint)> Punctuation =
        [("space", 0x20), ("period", 0x2E), ("comma", 0x2C), ("hyphen", 0x2D)];

    /// <summary>The glyph names, by glyph id: .notdef, the punctuation, the lowercase and uppercase letters, the marks.</summary>
    public static readonly IReadOnlyList<string> Glyphs =
        [".notdef", .. Punctuation.Select(p => p.Name), .. Letters(Lower), .. Letters(Upper), .. Marks.Select(m => m.Name)];

    private static readonly Dictionary<string, int> s_gid = Glyphs.Select((name, id) => (name, id)).ToDictionary(g => g.name, g => g.id);

    /// <summary>The glyph id of <paramref name="name"/>.</summary>
    public static int Gid(string name) => s_gid[name];

    /// <summary>The characters the fonts map and their glyphs: the letters, the marks and the punctuation.</summary>
    public static SortedDictionary<int, string> CharacterMap()
    {
        var map = new SortedDictionary<int, string>();
        foreach (var letter in Lower + Upper) map[letter] = letter.ToString();
        foreach (var (name, codePoint) in Marks) map[codePoint] = name;
        foreach (var (name, codePoint) in Punctuation) map[codePoint] = name;
        return map;
    }

    /// <summary>The advance width of glyph <paramref name="name"/>.</summary>
    public static int Advance(string name)
    {
        if (IsMark(name)) return 250;
        if (IsPunctuation(name))
        {
            return name switch
            {
                "space" => 260,
                "period" => 220,
                "comma" => 230,
                _ => 300, // hyphen
            };
        }
        if (IsLetter(name, Lower)) return 400 + (20 * (Lower.IndexOf(name[0], StringComparison.Ordinal) % 10));
        if (IsLetter(name, Upper)) return 600 + (10 * (Upper.IndexOf(name[0], StringComparison.Ordinal) % 7));
        return 500;
    }

    /// <summary>
    /// The rectangle glyph <paramref name="name"/> is drawn as (one contour: from the bottom left up, across the top,
    /// down and closed), or null for the space, which has no outline.
    /// </summary>
    public static (int XMin, int YMin, int XMax, int YMax)? Box(string name)
    {
        if (name == "space") return null;
        if (IsMark(name)) return name == "dotbelowcomb" ? (40, -150, 210, -50) : (40, 560, 210, 700);
        return (40, 0, Advance(name) - 40, IsLetter(name, Upper) ? 700 : 500);
    }

    /// <summary>The left side bearing of glyph <paramref name="name"/> in hmtx.</summary>
    public static int LeftSideBearing(string name) => name == "space" ? 0 : 40;

    private static IEnumerable<string> Letters(string letters) => letters.Select(c => c.ToString());

    private static bool IsLetter(string name, string letters) => name.Length == 1 && letters.Contains(name[0], StringComparison.Ordinal);

    private static bool IsMark(string name) => Marks.Any(m => m.Name == name);

    private static bool IsPunctuation(string name) => Punctuation.Any(p => p.Name == name);

    // --- the feature files ---

    /// <summary>
    /// GPOS for the fonts that keep one: mark attachment everywhere, and kern only for the Turkish language system, so
    /// that language has GPOS kerning (the kern table is then ignored) and the others don't. Its GDEF classes the
    /// letters as bases and the marks as marks.
    /// </summary>
    public const string GposFea = """

        languagesystem DFLT dflt;
        languagesystem latn dflt;
        languagesystem latn TRK;
        @BASES = [a b c d e f g h i j k l m n o p q r s t u v w x y z A B C D E F G H I J K L M N O P Q R S T U V W X Y Z];
        @MARKS = [gravecomb acutecomb dotbelowcomb];
        table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;
        markClass [gravecomb acutecomb] <anchor 125 600> @TOP;
        markClass [dotbelowcomb] <anchor 125 0> @BOTTOM;
        feature mark { pos base @BASES <anchor 200 760> mark @TOP <anchor 200 -60> mark @BOTTOM; } mark;
        feature kern { script latn; language TRK exclude_dflt; pos A V -70; pos T o -60; } kern;

        """;

    /// <summary>The GDEF alone, for the fonts without GPOS.</summary>
    public const string GdefFea = """

        @BASES = [a b c d e f g h i j k l m n o p q r s t u v w x y z A B C D E F G H I J K L M N O P Q R S T U V W X Y Z];
        @MARKS = [gravecomb acutecomb dotbelowcomb];
        table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;

        """;

    /// <summary>The GSUB of the kerx fonts that have one (only its GSUB is compiled).</summary>
    public const string GsubFea = """

        feature salt { sub a by e; } salt;

        """;

    /// <summary>
    /// A default GSUB feature, for the fonts where morx takes GSUB's place, or doesn't (only its GSUB is compiled).
    /// </summary>
    public const string MorxGsubFea = """

        languagesystem DFLT dflt;
        languagesystem latn dflt;
        feature ccmp { sub a by e; sub W by V; } ccmp;

        """;

    /// <summary>
    /// A GDEF that classes the letter x a mark, so its advance is zeroed when the GDEF counts, and a GSUB to pad (its
    /// GDEF and GSUB are compiled, in place of <see cref="GposFea"/>'s GDEF).
    /// </summary>
    public const string GdefXMarkFea = """

        languagesystem DFLT dflt;
        languagesystem latn dflt;
        @BASES = [a b c d e f g h i j k l m n o p q r s t u v w y z A B C D E F G H I J K L M N O P Q R S T U V W X Y Z];
        @MARKS = [gravecomb acutecomb dotbelowcomb x];
        table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;
        feature ccmp { sub W by V; } ccmp;

        """;

    // --- the fonts ---

    /// <summary>
    /// A kern test font: its file name, whether it has <see cref="GposFea"/>'s GPOS (else <see cref="GdefFea"/>'s GDEF
    /// alone), and its kern table.
    /// </summary>
    public sealed record KernFont(string Name, bool Gpos, byte[] Kern);

    /// <summary>
    /// A kerx test font: its file name, whether it has <see cref="GposFea"/>'s GPOS, whether it has
    /// <see cref="GsubFea"/>'s GSUB, and its kerx, ankr and kern tables (null where the font has none).
    /// </summary>
    public sealed record KerxFont(string Name, bool Gpos, bool Gsub, byte[] Kerx, byte[]? Ankr, byte[]? Kern);

    /// <summary>
    /// A metamorphosis test font: its file name, whether it has <see cref="GposFea"/>'s GPOS, whether it has
    /// <see cref="MorxGsubFea"/>'s GSUB, its Apple tables in order, and the lengths to pad tables to with zeros (null:
    /// none). The tables in <see cref="Tables"/> are already padded; the others in <see cref="Pad"/> are the compiled
    /// ones.
    /// </summary>
    public sealed record MorxFont(
        string Name, bool Gpos, bool Gsub, IReadOnlyList<(string Tag, byte[] Data)> Tables, IReadOnlyList<(string Tag, int Length)>? Pad);

    /// <summary>
    /// A font with <see cref="GdefXMarkFea"/>'s GDEF and GSUB and <see cref="GposFea"/>'s GPOS: its file name, and the
    /// lengths to pad the compiled tables to with zeros (null: none).
    /// </summary>
    public sealed record GdefFont(string Name, IReadOnlyList<(string Tag, int Length)>? Pad);

    /// <summary>
    /// A tracking test font: its file name, whether it has <see cref="GposFea"/>'s GPOS, and its trak and STAT tables.
    /// </summary>
    public sealed record TrakFont(string Name, bool Gpos, byte[] Trak, byte[] Stat);

    // --- kern ---

    /// <summary>
    /// A kern subtable: its format, coverage and body, and the length to write in its header if not its own.
    /// </summary>
    private sealed record KernSubtable(int Format, int Coverage, byte[] Body, int? Length = null);

    /// <summary>
    /// The binary search header of <paramref name="count"/> units of <paramref name="unit"/> bytes, of 16-bit or (with
    /// <paramref name="wide"/>) 32-bit fields.
    /// </summary>
    private static byte[] SearchHeader(int count, int unit, bool wide = false)
    {
        var power = count != 0 ? 1 << (BitLength(count) - 1) : 0;
        var entrySelector = count != 0 ? BitLength(power) - 1 : 0;
        long[] values = [count, power * unit, entrySelector, (count - power) * unit];
        var output = new BigEndian();
        foreach (var value in values)
        {
            if (wide) output.U32(value);
            else output.U16(value);
        }
        return output.ToArray();
    }

    /// <summary>The (left, right, value) pairs by glyph id, sorted.</summary>
    private static (int Left, int Right, int Value)[] SortedPairs(IEnumerable<(string Left, string Right, int Value)> pairs) =>
        [.. pairs.Select(p => (Gid(p.Left), Gid(p.Right), p.Value)).OrderBy(r => r.Item1).ThenBy(r => r.Item2).ThenBy(r => r.Item3)];

    /// <summary>Format 0: the pairs (left, right, value), sorted.</summary>
    private static byte[] PairsBody(IEnumerable<(string Left, string Right, int Value)> pairs)
    {
        var rows = SortedPairs(pairs);
        var output = new BigEndian().Bytes(SearchHeader(rows.Length, 6));
        foreach (var (left, right, value) in rows) output.U16(left).U16(right).I16(value);
        return output.ToArray();
    }

    /// <summary>
    /// The class table of kern format 2: the first glyph id, the count, and each glyph's value
    /// (<paramref name="offset"/> + <paramref name="scale"/> × its class, or 0 for a glyph without one).
    /// </summary>
    private static byte[] KernClassTable(IReadOnlyDictionary<string, int> classes, int scale, int offset)
    {
        var gids = classes.Keys.Select(Gid).Order().ToArray();
        int first = gids[0], last = gids[^1];
        var byGid = classes.ToDictionary(c => Gid(c.Key), c => c.Value);
        var output = new BigEndian().U16(first).U16(last - first + 1);
        for (var g = first; g <= last; g++) output.U16(byGid.TryGetValue(g, out var n) ? offset + (scale * n) : 0);
        return output.ToArray();
    }

    /// <summary>
    /// Format 2: <paramref name="left"/> and <paramref name="right"/> map glyphs to row and column numbers;
    /// values[row][column].
    /// </summary>
    private static byte[] ClassArrayBody(int headerSize, IReadOnlyDictionary<string, int> left, IReadOnlyDictionary<string, int> right, int[][] values)
    {
        var columns = values[0].Length;
        var rowWidth = 2 * columns;
        var fields = headerSize + 8;
        var rightTable = KernClassTable(right, 2, 0);
        var leftOffset = fields + rightTable.Length;
        var leftGids = left.Keys.Select(Gid).ToArray();
        var leftSize = 4 + (2 * (leftGids.Max() - leftGids.Min() + 1));
        var arrayOffset = leftOffset + leftSize;
        var leftTable = KernClassTable(left, rowWidth, arrayOffset);
        var output = new BigEndian().U16(rowWidth).U16(leftOffset).U16(fields).U16(arrayOffset).Bytes(rightTable).Bytes(leftTable);
        foreach (var row in values)
        {
            foreach (var value in row) output.I16(value);
        }
        return output.ToArray();
    }

    /// <summary>
    /// Format 3: 8-bit classes of the first <paramref name="glyphCount"/> glyphs, and indices[left][right] into
    /// <paramref name="values"/>.
    /// </summary>
    private static byte[] IndexArrayBody(int glyphCount, int[] values, IReadOnlyDictionary<string, int> left, IReadOnlyDictionary<string, int> right, int[][] indices)
    {
        var leftClasses = new int[glyphCount];
        var rightClasses = new int[glyphCount];
        foreach (var (g, n) in left) leftClasses[Gid(g)] = n;
        foreach (var (g, n) in right) rightClasses[Gid(g)] = n;
        var output = new BigEndian().U16(glyphCount).U8(values.Length).U8(indices.Length).U8(indices[0].Length).U8(0);
        foreach (var value in values) output.I16(value);
        foreach (var n in leftClasses) output.U8(n);
        foreach (var n in rightClasses) output.U8(n);
        foreach (var row in indices)
        {
            foreach (var i in row) output.U8(i);
        }
        return output.ToArray();
    }

    /// <summary>
    /// The old state table of Apple's kern format 1: <see cref="Classes"/> maps glyphs to classes (4 and up),
    /// <see cref="States"/> lists rows of entry numbers per class, <see cref="Entries"/> are (state number, flags, value
    /// list name or null), and <see cref="Values"/> the value lists, in order.
    /// </summary>
    private sealed record KernStateMachine(
        IReadOnlyDictionary<string, int> Classes, int[][] States, (int State, int Flags, string? ValueList)[] Entries, (string Name, int[] Values)[] Values);

    /// <summary>
    /// The class array of an old state table (kern format 1 and mort): the first glyph id, the count, and a byte per
    /// glyph, 1 (out of bounds) for glyphs between that <paramref name="classes"/> leaves out.
    /// </summary>
    private static byte[] ClassArray(IReadOnlyDictionary<string, int> classes)
    {
        var gids = classes.Keys.Select(Gid).Order().ToArray();
        int first = gids[0], last = gids[^1];
        var byGid = classes.ToDictionary(c => Gid(c.Key), c => c.Value);
        var output = new BigEndian().U16(first).U16(last - first + 1);
        for (var g = first; g <= last; g++) output.U8(byGid.GetValueOrDefault(g, 1));
        return output.ToArray();
    }

    /// <summary>
    /// Format 1, the old state table of Apple's kern. The state machine starts right after the 8-byte subtable header;
    /// offsets count from there. With <paramref name="badState"/>, the last entry goes to a state before the state
    /// array.
    /// </summary>
    private static byte[] StateMachineBody(KernStateMachine machine, bool badState = false)
    {
        var classCount = machine.States[0].Length;
        var classTable = ClassArray(machine.Classes);
        var classOffset = 10;
        var stateOffset = classOffset + classTable.Length;
        var stateArray = new BigEndian();
        foreach (var row in machine.States)
        {
            foreach (var entry in row) stateArray.U8(entry);
        }
        var entryOffset = stateOffset + stateArray.Length;
        entryOffset += entryOffset % 2;
        var valueOffset = entryOffset + (4 * machine.Entries.Length);
        var valueBytes = new BigEndian();
        var valueAt = new Dictionary<string, int>();
        foreach (var (name, list) in machine.Values)
        {
            valueAt[name] = valueOffset + valueBytes.Length;
            foreach (var value in list) valueBytes.I16(value);
        }
        var entryBytes = new BigEndian();
        for (var i = 0; i < machine.Entries.Length; i++)
        {
            var (state, flags, values) = machine.Entries[i];
            var newState = stateOffset + (state * classCount);
            if (badState && i == machine.Entries.Length - 1) newState = stateOffset - classCount;
            entryBytes.U16(newState).U16(flags | (values is not null ? valueAt[values] : 0));
        }
        return new BigEndian()
            .U16(classCount).U16(classOffset).U16(stateOffset).U16(entryOffset).U16(valueOffset)
            .Bytes(classTable).Bytes(stateArray.ToArray())
            .PadTo(entryOffset)
            .Bytes(entryBytes.ToArray()).Bytes(valueBytes.ToArray())
            .ToArray();
    }

    /// <summary>
    /// A kern table of <paramref name="subtables"/>, in Apple's form (a 32-bit version and count, and Apple's subtable
    /// headers) or OpenType's. A subtable's <see cref="KernSubtable.Length"/> is written in place of its own.
    /// </summary>
    private static byte[] KernTable(IEnumerable<KernSubtable> subtables, bool apple)
    {
        var list = subtables.ToList();
        var output = apple ? new BigEndian().U32(0x00010000).U32(list.Count) : new BigEndian().U16(0).U16(list.Count);
        foreach (var (format, coverage, body, length) in list)
        {
            var written = length ?? ((apple ? 8 : 6) + body.Length);
            if (apple) output.U32(written).U8(coverage).U8(format).U16(0).Bytes(body);
            else output.U16(0).U16(written).U8(format).U8(coverage).Bytes(body);
        }
        return output.ToArray();
    }

    // OpenType coverage bits, and Apple's.
    private const int OtHorizontal = 0x01, OtCross = 0x04;
    private const int AatVertical = 0x80, AatCross = 0x40, AatVariation = 0x20;

    private static readonly (string Left, string Right, int Value)[] s_pairs =
    [
        ("A", "V", -120), ("V", "A", -120), ("T", "o", -90), ("a", "v", -30), ("v", "a", -31), ("f", "f", 25),
        ("L", "T", -15), ("o", "period", 12),
    ];

    private static byte[] KernClasses(int headerSize) => ClassArrayBody(
        headerSize,
        new Dictionary<string, int> { ["T"] = 0, ["V"] = 1, ["W"] = 1, ["Y"] = 1 },
        new Dictionary<string, int> { ["o"] = 1, ["e"] = 1, ["a"] = 1, ["period"] = 2, ["comma"] = 2 },
        [[0, -80, -40], [0, -50, -100]]);

    /// <summary>
    /// L, P and F kern before T, Y, V and the period and comma; K is in a class past the count, and the index for (P,
    /// comma) points past the values (to bytes of the class arrays that aren't 0): both kern by nothing.
    /// </summary>
    private static byte[] KernIndices() => IndexArrayBody(
        Glyphs.Count - 3,
        [0, -110, -50, 77],
        new Dictionary<string, int> { ["L"] = 1, ["P"] = 1, ["F"] = 1, ["K"] = 7 },
        new Dictionary<string, int> { ["T"] = 1, ["Y"] = 1, ["V"] = 1, ["period"] = 2, ["comma"] = 3 },
        [[0, 0, 0, 0], [0, 1, 2, 4 + (Gid("L") / 2)]]);

    /// <summary>
    /// A state machine that kerns a vowel after T: T pushes itself; the vowel pushes itself and pops both, kerning the
    /// vowel by -40 and T by -20 (the odd value ends the list, before the 33 after it). A hyphen after T goes back to
    /// the start without advancing; x stays in the start state without advancing, forever but for the buffer's
    /// operation limit.
    /// </summary>
    private static readonly KernStateMachine s_tVowelMachine = new(
        new Dictionary<string, int> { ["T"] = 4, ["a"] = 5, ["e"] = 5, ["o"] = 5, ["hyphen"] = 6, ["x"] = 7 },
        [[0, 0, 0, 0, 1, 0, 0, 4], [0, 0, 0, 0, 1, 0, 0, 4], [0, 0, 0, 0, 1, 2, 3, 0]],
        [(0, 0, null), (2, 0x8000, null), (0, 0x8000, "vowel"), (0, 0x4000, null), (0, 0x4000, null)],
        [("vowel", [-40, -19, 33])]);

    /// <summary>Across the line: b rises by 80, and d drops back to the line, taking the glyphs after each with it.</summary>
    private static readonly KernStateMachine s_riseMachine = new(
        new Dictionary<string, int> { ["b"] = 4, ["d"] = 5 },
        [[0, 0, 0, 0, 1, 2], [0, 0, 0, 0, 1, 2]],
        [(0, 0, null), (0, 0x8000, "rise"), (0, 0x8000, "reset")],
        [("rise", [81]), ("reset", [-32767])]);

    /// <summary>Across the line again: d rises by 50, but only if still chained, which the rise machine's reset undoes.</summary>
    private static readonly KernStateMachine s_riseDMachine = new(
        new Dictionary<string, int> { ["d"] = 4 },
        [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]],
        [(0, 0, null), (0, 0x8000, "rise")],
        [("rise", [51])]);

    /// <summary>The kern test fonts.</summary>
    public static IReadOnlyList<KernFont> KernFonts()
    {
        var ot = KernTable(
        [
            new(0, OtHorizontal, PairsBody(s_pairs)),
            new(2, OtHorizontal, KernClasses(6)),
            new(3, OtHorizontal, KernIndices()),
            new(0, 0, PairsBody([("A", "V", 500)])), // vertical: never applies
            new(7, OtHorizontal, new byte[8]), // an unknown format: skipped
            // The last subtable's length is too small; HarfBuzz reads it to the end of the table anyway.
            new(0, OtHorizontal, PairsBody([("K", "a", -45), ("r", "comma", -35)]), 10),
        ], apple: false);
        var otCross = KernTable(
        [
            new(0, OtHorizontal | OtCross, PairsBody([("a", "b", 60), ("b", "c", -30)])),
            new(0, OtHorizontal, PairsBody(s_pairs)),
        ], apple: false);
        var apple = KernTable(
        [
            new(1, 0, StateMachineBody(s_tVowelMachine)),
            new(1, AatCross, StateMachineBody(s_riseMachine)),
            new(1, AatCross, StateMachineBody(s_riseDMachine)),
            new(0, 0, PairsBody(s_pairs)),
            new(2, 0, KernClasses(8)),
            new(3, 0, KernIndices()),
            new(0, AatVariation, PairsBody([("A", "V", 300)])), // a variation subtable: not applied
            new(0, AatVertical, PairsBody([("A", "V", 400)])),
        ], apple: true);
        var appleMachine = KernTable([new(1, 0, StateMachineBody(s_tVowelMachine)), new(0, 0, PairsBody(s_pairs))], apple: true);
        // The first subtable claims more pairs than it holds; only the last subtable may run past its length, so the
        // table is rejected.
        var badBody = PairsBody(s_pairs);
        var bad = KernTable(
        [
            new(0, OtHorizontal, new BigEndian().U16(s_pairs.Length + 3).Bytes(badBody.AsSpan(2)).ToArray()),
            new(0, OtHorizontal, PairsBody([("K", "a", -45)])),
        ], apple: false);
        // A state machine that goes to a state before its state array is rejected, and the table with it.
        var badState = KernTable(
        [
            new(1, 0, StateMachineBody(s_tVowelMachine, badState: true)),
            new(0, 0, PairsBody(s_pairs)),
        ], apple: true);
        return
        [
            new("AatTest-Kern.ttf", true, ot),
            new("AatTest-KernCross.ttf", true, otCross),
            new("AatTest-KernApple.ttf", false, apple),
            new("AatTest-KernMachine.ttf", false, appleMachine),
            new("AatTest-KernBad.ttf", false, bad),
            new("AatTest-KernBadState.ttf", false, badState),
        ];
    }

    // --- kerx and ankr ---

    /// <summary>
    /// An AAT lookup table of format 0, 2, 4, 6, 8 or 10 mapping glyph names to values; glyphs it leaves out have none
    /// (0 in formats 0, 8 and 10). Format 10's values take <paramref name="unitSize"/> bytes
    /// (<paramref name="valueSize"/> by default).
    /// </summary>
    private static byte[] Lookup(int format, IReadOnlyDictionary<string, long> mapping, int valueSize = 2, int? unitSize = null)
    {
        var items = mapping.Select(m => (Gid: Gid(m.Key), m.Value)).OrderBy(i => i.Gid).ThenBy(i => i.Value).ToArray();
        var byGid = items.ToDictionary(i => i.Gid, i => i.Value);

        static BigEndian BinarySearchHeader(BigEndian output, int unit, int units)
        {
            var power = units != 0 ? 1 << (BitLength(units) - 1) : 0;
            return output.U16(unit).U16(units).U16(power * unit).U16(Math.Max(BitLength(power) - 1, 0)).U16((units - power) * unit);
        }

        var output = new BigEndian();
        switch (format)
        {
            case 0:
                output.U16(0);
                for (var g = 0; g < Glyphs.Count; g++) output.Value(byGid.GetValueOrDefault(g, 0), valueSize);
                return output.ToArray();
            case 8 or 10:
                {
                    int first = items[0].Gid, last = items[^1].Gid;
                    var count = last - first + 1;
                    var size = format == 8 ? valueSize : unitSize ?? valueSize;
                    if (format == 8) output.U16(8).U16(first).U16(count);
                    else output.U16(10).U16(size).U16(first).U16(count);
                    for (var g = first; g <= last; g++) output.Value(byGid.GetValueOrDefault(g, 0), size);
                    return output.ToArray();
                }
            case 6:
                {
                    BinarySearchHeader(output.U16(6), 2 + valueSize, items.Length + 1);
                    foreach (var (g, v) in items) output.U16(g).Value(v, valueSize);
                    return output.U16(0xFFFF).Zeros(valueSize).ToArray();
                }
        }
        // Formats 2 and 4: segments of consecutive glyphs, with one value (2) or an array of values (4).
        var segments = new List<(int First, int Last, long Value, List<long> Values)>();
        foreach (var (g, v) in items)
        {
            if (segments.Count > 0 && segments[^1].Last == g - 1 && (format == 4 || segments[^1].Value == v))
            {
                segments[^1] = segments[^1] with { Last = g };
                segments[^1].Values.Add(v);
            }
            else
            {
                segments.Add((g, g, v, [v]));
            }
        }
        if (format == 2)
        {
            BinarySearchHeader(output.U16(2), 4 + valueSize, segments.Count + 1);
            foreach (var (first, last, value, _) in segments) output.U16(last).U16(first).Value(value, valueSize);
            return output.U32(0xFFFFFFFF).Zeros(valueSize).ToArray();
        }
        var head = 2 + 10 + (6 * (segments.Count + 1));
        var arrays = new BigEndian();
        BinarySearchHeader(output.U16(4), 6, segments.Count + 1);
        foreach (var (first, last, _, values) in segments)
        {
            output.U16(last).U16(first).U16(head + arrays.Length);
            foreach (var value in values) arrays.Value(value, valueSize);
        }
        return output.U32(0xFFFFFFFF).U16(0).Bytes(arrays.ToArray()).ToArray();
    }

    /// <summary>
    /// The extended state table of kerx formats 1 and 4: <paramref name="classes"/> maps glyphs to classes (4 and up)
    /// through a lookup of <paramref name="classFormat"/>, <paramref name="states"/> lists rows of entry numbers per
    /// class (rows 0 and 1 are the start states), and <paramref name="entries"/> are (new state, flags, data). After the
    /// 16-byte header comes a 32-bit field, <paramref name="field"/>(offset of <paramref name="tail"/>), and
    /// <paramref name="tail"/> follows the entries. Offsets count from the start of the state table.
    /// </summary>
    private static byte[] ExtendedMachine(
        IReadOnlyDictionary<string, long> classes, int[][] states, (int State, int Flags, int Data)[] entries, Func<int, long> field, byte[] tail, int classFormat = 2)
    {
        var classTable = Lookup(classFormat, classes);
        var classOffset = 20;
        var stateOffset = classOffset + classTable.Length;
        stateOffset += stateOffset % 2;
        var stateArray = new BigEndian();
        foreach (var row in states)
        {
            foreach (var entry in row) stateArray.U16(entry);
        }
        var entryOffset = stateOffset + stateArray.Length;
        var entryBytes = new BigEndian();
        foreach (var (state, flags, data) in entries) entryBytes.U16(state).U16(flags).U16(data);
        var tailOffset = entryOffset + entryBytes.Length;
        return new BigEndian()
            .U32(states[0].Length).U32(classOffset).U32(stateOffset).U32(entryOffset).U32(field(tailOffset))
            .Bytes(classTable)
            .PadTo(stateOffset)
            .Bytes(stateArray.ToArray()).Bytes(entryBytes.ToArray()).Bytes(tail)
            .ToArray();
    }

    /// <summary>Format 0 of kerx: the pairs (left, right, value), sorted, after a binary search header of 32-bit fields.</summary>
    private static byte[] KerxPairs(IEnumerable<(string Left, string Right, int Value)> pairs)
    {
        var rows = SortedPairs(pairs);
        var output = new BigEndian().Bytes(SearchHeader(rows.Length, 6, wide: true));
        foreach (var (left, right, value) in rows) output.U16(left).U16(right).I16(value);
        return output.ToArray();
    }

    /// <summary>A kerx subtable: its format, coverage bits, body, and tuple count.</summary>
    private sealed record KerxSubtable(int Format, uint Coverage, byte[] Body, int TupleCount = 0);

    /// <summary>
    /// A kerx table of <paramref name="subtables"/>. With <paramref name="coverage"/> (version 3), the offsets after the
    /// subtables; null names the bitfield after them, one bit per glyph (all set).
    /// </summary>
    private static byte[] KerxTable(IReadOnlyList<KerxSubtable> subtables, int version = 2, List<long?>? coverage = null)
    {
        var output = new BigEndian().U16(version).U16(0).U32(subtables.Count);
        foreach (var (format, bits, body, tuples) in subtables)
            output.U32(12 + body.Length).U32(bits | (uint)format).U32(tuples).Bytes(body);
        if (coverage is not null)
        {
            foreach (var offset in coverage) output.U32(offset ?? 4 * coverage.Count);
            if (coverage.Contains(null)) output.Bytes(GlyphBitfield());
        }
        return output.ToArray();
    }

    /// <summary>A bitfield with a bit for every glyph, all set.</summary>
    private static byte[] GlyphBitfield() => [.. Enumerable.Repeat((byte)0xFF, (Glyphs.Count + 7) / 8)];

    private const uint KerxVertical = 0x80000000, KerxCross = 0x40000000, KerxVariation = 0x20000000, KerxBackwards = 0x10000000;
    private const int Push = 0x8000, DontAdvance = 0x4000, Reset = 0x2000, Mark = 0x8000;
    private const int NoAction = 0xFFFF;

    /// <summary>
    /// Format 0 with two-value tuples (a variation subtable, applied in kerx): each value is an offset from the subtable
    /// to its tuple, of which the first value kerns. One offset points past the subtable and one is negative: both kern
    /// by nothing.
    /// </summary>
    private static byte[] KerxTuples()
    {
        (string Left, string Right, int Value)[] pairs = [("W", "a", 0), ("W", "e", 0), ("W", "o", 0x7000), ("Y", "o", -2)];
        var head = 12 + 16 + (6 * pairs.Length);
        var tuples = new BigEndian().I16(-66).I16(999).I16(17).I16(-999).ToArray();
        var rows = pairs.Select(p => (p.Left, p.Right) switch
        {
            ("W", "a") => (p.Left, p.Right, head),
            ("W", "e") => (p.Left, p.Right, head + 4),
            _ => p,
        });
        return [.. KerxPairs(rows), .. tuples];
    }

    /// <summary>
    /// Format 1: T pushes itself; a vowel after it pushes itself and pops both, kerning the vowel by -40 and T by -20
    /// (the odd value ends the list, before the 33 after it). e resets the stack first, so only it kerns, and by the
    /// list at an odd byte offset (read from the even one before it). A hyphen after T goes back to the start without
    /// advancing; x stays in the start state without advancing.
    /// </summary>
    private static byte[] KerxVowelMachine()
    {
        int[][] states = [[0, 0, 0, 0, 1, 0, 0, 4, 0], [0, 0, 0, 0, 1, 0, 0, 4, 0], [0, 0, 0, 0, 1, 2, 3, 0, 5]];
        (int, int, int)[] entries =
        [
            (0, 0, NoAction), (2, Push, NoAction), (0, Push, 0), (0, DontAdvance, NoAction), (0, DontAdvance, NoAction),
            (0, Push | Reset, 7),
        ];
        var actions = new BigEndian().I16(-40).I16(-19).I16(33).I16(-50).I16(-9).ToArray();
        return ExtendedMachine(
            new Dictionary<string, long> { ["T"] = 4, ["a"] = 5, ["o"] = 5, ["hyphen"] = 6, ["x"] = 7, ["e"] = 8 }, states, entries,
            tail => tail, actions, classFormat: 6);
    }

    /// <summary>Format 1, processed from last glyph to first: o after T (so before it, going backwards) pushes, T pops both.</summary>
    private static byte[] KerxBackwardsMachine()
    {
        int[][] states = [[0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 2]];
        (int, int, int)[] entries = [(0, 0, NoAction), (2, Push, NoAction), (0, Push, 0)];
        return ExtendedMachine(
            new Dictionary<string, long> { ["o"] = 4, ["T"] = 5 }, states, entries, tail => tail, new BigEndian().I16(-24).I16(-11).ToArray(),
            classFormat: 8);
    }

    /// <summary>
    /// Format 2: rows of Y and P by a format 4 lookup, columns of vowels and the period by format 0; index = row +
    /// column.
    /// </summary>
    private static byte[] KerxClasses()
    {
        var rows = Lookup(4, new Dictionary<string, long> { ["Y"] = 0, ["P"] = 3 });
        var columns = Lookup(0, new Dictionary<string, long> { ["a"] = 1, ["o"] = 1, ["period"] = 2 });
        var fields = 12 + 16;
        var array = fields + rows.Length + columns.Length;
        return new BigEndian()
            .U32(6).U32(fields).U32(fields + rows.Length).U32(array)
            .Bytes(rows).Bytes(columns)
            .I16(0).I16(-61).I16(-83).I16(0).I16(-27).I16(-95)
            .ToArray();
    }

    /// <summary>The anchor points of the glyphs that have them, in order: two on each lowercase letter, one on each mark.</summary>
    private static readonly (string Glyph, (int X, int Y)[] Points)[] s_anchors =
    [
        .. Letters(Lower).Select(g => (g, new[] { (200, 760), (200, -60) })),
        ("gravecomb", [(125, 600)]),
        ("acutecomb", [(125, 600)]),
        ("dotbelowcomb", [(125, 0)]),
    ];

    /// <summary>
    /// Anchor points per glyph, by a format 2 lookup of offsets into the anchor data (glyphs with the same points share
    /// them). With <paramref name="badLookup"/>, the lookup's offset points far past the table.
    /// </summary>
    private static byte[] AnkrTable(bool badLookup = false)
    {
        var data = new BigEndian();
        var at = new Dictionary<string, int>();
        var offsets = new Dictionary<string, long>();
        foreach (var (glyph, points) in s_anchors)
        {
            var key = string.Join(";", points);
            if (!at.TryGetValue(key, out var offset))
            {
                at[key] = offset = data.Length;
                data.U32(points.Length);
                foreach (var (x, y) in points) data.I16(x).I16(y);
            }
            offsets[glyph] = offset;
        }
        var table = Lookup(2, offsets);
        var lookupOffset = badLookup ? 0x7FFF0 : 12;
        return new BigEndian().U16(0).U16(0).U32(lookupOffset).U32(12 + table.Length).Bytes(table).Bytes(data.ToArray()).ToArray();
    }

    /// <summary>
    /// Format 4: a base (class 4) is marked; a glyph of class 5 and up attaches to the last one marked, by action
    /// (class - 5) of <paramref name="actions"/>, which are packed as the action type needs. Class 8 is marked too, but
    /// its action lies past the subtable, so it neither attaches nor becomes the mark.
    /// </summary>
    private static byte[] KerxAnchorMachine(int actionType, IReadOnlyDictionary<string, long> classes, byte[] actions)
    {
        int[] row = [0, 0, 0, 0, 1, 2, 3, 4, 5];
        (int, int, int)[] entries = [(0, 0, NoAction), (0, Mark, NoAction), (0, 0, 0), (0, 0, 1), (0, 0, 2), (0, Mark, 0x7FFF)];
        return ExtendedMachine(classes, [row, row], entries, tail => ((long)actionType << 30) | (uint)tail, actions);
    }

    /// <summary>
    /// Format 6 with 32-bit values: rows by a format 8 lookup, columns by format 10 with 24-bit values. Y's row plus o's
    /// column wraps past 32 bits (to the index of K and a), and Q's row times 4 does: both kern by nothing. The glyphs
    /// from K to Z without a row of their own are in row 0. Without tuples, the vector offset (past the table) isn't
    /// checked.
    /// </summary>
    private static byte[] KerxArrayLong()
    {
        var rows = Lookup(8, new Dictionary<string, long> { ["K"] = 0, ["X"] = 3, ["Q"] = 0x40000000, ["Y"] = 0xFFFFFFFF, ["Z"] = 0 }, valueSize: 4);
        var columns = Lookup(10, new Dictionary<string, long> { ["a"] = 1, ["o"] = 2, ["x"] = 0, ["Z"] = 0xFFFFFF }, valueSize: 4, unitSize: 3);
        var head = 12 + 24;
        return new BigEndian()
            .U32(1).U16(2).U16(3).U32(head).U32(head + rows.Length).U32(head + rows.Length + columns.Length).U32(0xFFFFFF00)
            .Bytes(rows).Bytes(columns)
            .I32(0).I32(-1234).I32(75).I32(0).I32(-31).I32(0)
            .ToArray();
    }

    /// <summary>
    /// Format 6 with 16-bit values and one-value tuples: rows by format 10 with 32-bit units (the value is cut to 16
    /// bits, so 0x10002 is row 2), columns by format 6; each value is an offset from the vector to its tuple. The
    /// vector's offset is <paramref name="vectorOffset"/> in place of its own, if given.
    /// </summary>
    private static byte[] KerxArrayShort(long? vectorOffset = null)
    {
        var rows = Lookup(10, new Dictionary<string, long> { ["F"] = 0x10002, ["L"] = 0 }, valueSize: 2, unitSize: 4);
        var columns = Lookup(6, new Dictionary<string, long> { ["a"] = 0, ["o"] = 1, ["comma"] = 1 });
        var head = 12 + 24;
        var array = head + rows.Length + columns.Length;
        var vector = array + 8;
        return new BigEndian()
            .U32(0).U16(2).U16(2).U32(head).U32(head + rows.Length).U32(array).U32(vectorOffset ?? vector)
            .Bytes(rows).Bytes(columns)
            .I16(0).I16(2).I16(4).I16(6)
            .I16(0).I16(-44).I16(38).I16(-57)
            .ToArray();
    }

    /// <summary>A map of each glyph of <paramref name="glyphs"/> to <paramref name="value"/>, then of each of <paramref name="more"/>.</summary>
    private static Dictionary<string, long> Classes(IEnumerable<string> glyphs, long value, params (string Glyph, long Value)[] more)
    {
        var classes = glyphs.ToDictionary(g => g, _ => value);
        foreach (var (glyph, n) in more) classes[glyph] = n;
        return classes;
    }

    private static List<KerxSubtable> KerxSubtables() =>
    [
        new(0, KerxCross, KerxPairs([("b", "c", 70), ("c", "d", -25)])),
        new(0, 0, KerxPairs(s_pairs)),
        new(0, KerxVariation, KerxTuples(), 2),
        new(1, 0, KerxVowelMachine()),
        new(1, KerxBackwards, KerxBackwardsMachine()),
        new(2, 0, KerxClasses()),
        new(6, 0, KerxArrayLong()),
        new(6, 0, KerxArrayShort(), 1),
        // Marks onto lowercase bases by ankr's points: grave on top, dot below below; acute names the base point just
        // past the base's two, so it sits at the base's origin.
        new(4, 0, KerxAnchorMachine(1, Classes(Letters(Lower), 4, ("gravecomb", 5), ("dotbelowcomb", 6), ("acutecomb", 7), ("comma", 8)),
            new BigEndian().U16(0).U16(0).U16(1).U16(0).U16(2).U16(0).ToArray())),
        // Marks onto capitals by coordinates in the subtable.
        new(4, 0, KerxAnchorMachine(2, Classes(Letters(Upper), 4, ("dotbelowcomb", 5), ("gravecomb", 6)),
            new BigEndian().I16(300).I16(-20).I16(125).I16(0).I16(310).I16(720).I16(125).I16(600).ToArray())),
        // By outline points, which there are none of: nothing changes.
        new(4, 0, KerxAnchorMachine(0, new Dictionary<string, long> { ["o"] = 4, ["acutecomb"] = 5 }, new BigEndian().U16(0).U16(0).ToArray())),
        // Attachment without moving: i's dot below keeps what the first anchor subtable gave it, attached to i.
        new(4, 0, KerxAnchorMachine(3, new Dictionary<string, long> { ["i"] = 4, ["dotbelowcomb"] = 5 }, [])),
        new(0, KerxVertical, KerxPairs([("A", "V", 999)])),
        new(3, 0, KernIndices()), // kern's format 3, not one of kerx's: skipped
    ];

    /// <summary>The kerx test fonts.</summary>
    public static IReadOnlyList<KerxFont> KerxFonts()
    {
        var subtables = KerxSubtables();
        List<long?> coverage = [0xFFFFFFFF, 0, .. Enumerable.Repeat<long?>(null, subtables.Count - 2)];
        var full = KerxTable(subtables, version: 3, coverage: coverage);
        // A kern table, which kerx keeps from applying.
        var kern = KernTable([new(0, OtHorizontal, PairsBody([("x", "y", -300), ("A", "V", 200)]))], apple: false);
        var simple = KerxTable([new(0, 0, KerxPairs(s_pairs))]);
        // The last coverage offset points past the table: the table is rejected.
        var bad = KerxTable(subtables, version: 3, coverage: [.. coverage.Take(coverage.Count - 1), 0x10000]);
        var anchorsOnly = KerxTable([subtables[8]]);
        // A subtable with tuples whose vector lies past it: the table is rejected.
        var badVector = KerxTable([new(0, 0, KerxPairs(s_pairs)), new(6, 0, KerxArrayShort(vectorOffset: 0x10000), 1)]);
        byte[] old = [.. new BigEndian().U16(1).U16(0).U32(1).ToArray(), .. simple.AsSpan(8)];
        return
        [
            new("AatTest-Kerx.ttf", true, false, full, AnkrTable(), kern),
            new("AatTest-KerxGsub.ttf", true, true, simple, null, null),
            new("AatTest-KerxBad.ttf", true, false, bad, AnkrTable(), null),
            new("AatTest-KerxBadAnchors.ttf", false, false, anchorsOnly, AnkrTable(badLookup: true), null),
            new("AatTest-KerxBadVector.ttf", true, false, badVector, null, null),
            new("AatTest-KerxEmpty.ttf", true, false, KerxTable([]), null, kern),
            new("AatTest-KerxOld.ttf", true, false, old, null, null),
        ];
    }

    // --- morx, mort and feat ---

    // Entry flags of the metamorphosis subtables.
    private const int MarkFirst = 0x8000, MarkLast = 0x2000; // rearrangement (DontAdvance is 0x4000 in every type)
    private const int SetMark = 0x8000; // contextual and insertion
    private const int SetComponent = 0x8000, PerformAction = 0x2000; // ligature
    private const int CurrentBefore = 0x0800, MarkedBefore = 0x0400; // insertion
    private const uint LigLast = 0x80000000, LigStore = 0x40000000;

    // Coverage bits of a subtable, and its types.
    private const int MorxVertical = 0x80, MorxBackwards = 0x40, MorxAllDirections = 0x20, MorxLogical = 0x10;
    private const int Rearrangement = 0, Contextual = 1, Ligature = 2, Noncontextual = 4, Insertion = 5;

    // Apple feature types and selectors (HarfBuzz's feature_mappings): liga on and off, dlig on, small capitals of the
    // deprecated letter case type, character alternatives, lower case numbers.
    private const int Ligatures = 1, LigaOn = 2, LigaOff = 3, DligOn = 4;
    private const int LetterCase = 3, SmallCaps = 3;
    private const int CharacterAlternatives = 17;
    private const int NumberCase = 21, LowerCaseNumbers = 0;

    private static int InsertionCount(int current = 0, int marked = 0) => (current << 5) | marked;

    /// <summary>
    /// The state table of a metamorphosis subtable, in morx's extended form or mort's: <paramref name="classes"/> maps
    /// glyphs to classes (4 and up; any glyph left out is out of bounds), by a lookup of <paramref name="classFormat"/>
    /// (morx) or a class array (mort); <paramref name="states"/> lists rows of entry numbers per class (rows 0 and 1 are
    /// the start states); <paramref name="entries"/>(tail offset) gives (new state, flags, data...) with
    /// <paramref name="dataCount"/> values, the new state as an index (mort's byte offsets are worked out here). After
    /// the header come the offsets <paramref name="fields"/>(tail offset) and, after the entries,
    /// <paramref name="tail"/>(tail offset). Offsets count from the start of the state table.
    /// </summary>
    private static byte[] MorphMachine(
        bool extended, IReadOnlyDictionary<string, long> classes, int[][] states, Func<int, int[][]> entries, int dataCount,
        Func<int, int[]> fields, Func<int, byte[]> tail, int classFormat = 2)
    {
        var classCount = states[0].Length;
        var headerSize = (extended ? 16 : 8) + (fields(0).Length * (extended ? 4 : 2));
        byte[] classTable;
        if (extended)
        {
            // Formats that have a value for every glyph (0) or every glyph in a range (8) give the rest class 1, not 0
            // (which is the end of the text).
            if (classFormat == 0)
            {
                classes = Glyphs.ToDictionary(g => g, g => classes.GetValueOrDefault(g, 1));
            }
            else if (classFormat == 8)
            {
                var gids = classes.Keys.Select(Gid).Order().ToArray();
                classes = Glyphs.Take(gids[^1] + 1).Skip(gids[0]).ToDictionary(g => g, g => classes.GetValueOrDefault(g, 1));
            }
            classTable = Lookup(classFormat, classes);
        }
        else
        {
            classTable = ClassArray(classes.ToDictionary(c => c.Key, c => (int)c.Value));
        }
        var classOffset = headerSize;
        var stateOffset = classOffset + classTable.Length;
        stateOffset += stateOffset % 2;
        var stateArray = new BigEndian();
        foreach (var row in states)
        {
            foreach (var entry in row)
            {
                if (extended) stateArray.U16(entry);
                else stateArray.U8(entry);
            }
        }
        var entryOffset = stateOffset + stateArray.Length;
        entryOffset += entryOffset % 2;
        var entrySize = 4 + (2 * dataCount);
        var tailOffset = entryOffset + (entrySize * entries(0).Length);
        tailOffset += tailOffset % 4;
        var entryBytes = new BigEndian();
        foreach (var entry in entries(tailOffset))
        {
            if (entry.Length != 2 + dataCount) throw new GeneratorException($"an entry with {entry.Length - 2} values, not {dataCount}");
            var newState = extended ? entry[0] : stateOffset + (entry[0] * classCount);
            entryBytes.U16(newState).U16(entry[1]);
            foreach (var data in entry.AsSpan(2)) entryBytes.U16(data & 0xFFFF);
        }
        var output = new BigEndian();
        void Word(long value)
        {
            if (extended) output.U32(value);
            else output.U16(value);
        }
        Word(classCount);
        Word(classOffset);
        Word(stateOffset);
        Word(entryOffset);
        foreach (var field in fields(tailOffset)) Word(field);
        return output
            .Bytes(classTable)
            .PadTo(stateOffset)
            .Bytes(stateArray.ToArray())
            .PadTo(entryOffset)
            .Bytes(entryBytes.ToArray())
            .PadTo(tailOffset)
            .Bytes(tail(tailOffset))
            .ToArray();
    }

    /// <summary>
    /// p marks the first glyph; q, r and v after it mark the last and rearrange the stretch by verbs 3 (AxD => DxA), 15
    /// (ABxCD => DCxBA) and 9 (AxCD => DCxA); glyphs between them (out of bounds) carry on. w marks the last glyph
    /// without rearranging, and q after it rearranges up to the w by verb 3. q without a p before it rearranges from the
    /// start of the text by verb 1 (Ax => xA).
    /// </summary>
    private static byte[] RearrangementSubtable(bool extended)
    {
        //               EOT OOB DEL EOL p  q  r  v  w
        int[] start = [0, 0, 0, 0, 1, 6, 0, 0, 0];
        int[] marked = [0, 2, 2, 0, 1, 3, 4, 5, 7];
        int[] afterLast = [0, 8, 8, 0, 1, 9, 0, 0, 7];
        int[][] entries =
        [
            [0, 0], [2, MarkFirst], [2, 0], [0, MarkLast | 3], [0, MarkLast | 15], [0, MarkLast | 9], [0, MarkLast | 1],
            [3, MarkLast], [3, 0], [0, 3],
        ];
        return MorphMachine(
            extended, new Dictionary<string, long> { ["p"] = 4, ["q"] = 5, ["r"] = 6, ["v"] = 7, ["w"] = 8 }, [start, start, marked, afterLast],
            _ => entries, 0, _ => [], _ => [], classFormat: 6);
    }

    /// <summary>
    /// The contextual subtable's substitutions: f to F (the marked glyph), g to a dot below (the current one), h (and e)
    /// to H (and E) at the end of the text, and e to itself; with the lookup format morx gives each.
    /// </summary>
    private static readonly (Dictionary<string, string> Substitution, int Format)[] s_contextualSubstitutions =
    [
        (new() { ["f"] = "F" }, 2),
        (new() { ["g"] = "dotbelowcomb" }, 6),
        (new() { ["h"] = "H", ["e"] = "E" }, 4),
        (new() { ["e"] = "e" }, 8),
    ];

    /// <summary>A glyph-for-glyph substitution as a map of glyph names to glyph ids.</summary>
    private static Dictionary<string, long> ToGids(IReadOnlyDictionary<string, string> substitution) =>
        substitution.ToDictionary(s => s.Key, s => (long)Gid(s.Value));

    /// <summary>
    /// f marks itself; g after it (out-of-bounds glyphs between) substitutes the marked f with F and itself with a dot
    /// below, which takes a mark's class. h marks itself, and at the end of the text the marked glyph becomes H; in the
    /// start state too, but only a glyph that was marked: e substitutes itself, which makes it start the subtable, but
    /// never marks itself, so text with e and no f or h ends with nothing to substitute. A second f after f marks it
    /// instead. The substitutions are lookups of formats 2, 6, 4 and 8 (morx), or arrays at signed offsets from the
    /// glyph id (mort).
    /// </summary>
    private static byte[] ContextualSubtable(bool extended)
    {
        //               EOT OOB DEL EOL f  g  h  e
        int[] start = [5, 0, 0, 0, 1, 0, 3, 8];
        int[] afterF = [0, 2, 2, 0, 1, 4, 3, 2];
        int[] afterH = [6, 7, 7, 0, 1, 0, 3, 7];
        var no = extended ? 0xFFFF : 0;

        byte[] Tail(int _)
        {
            var output = new BigEndian();
            if (extended)
            {
                var lookups = s_contextualSubstitutions.Select(s => Lookup(s.Format, ToGids(s.Substitution))).ToArray();
                var offset = 4 * lookups.Length;
                foreach (var table in lookups)
                {
                    output.U32(offset);
                    offset += table.Length;
                }
                foreach (var table in lookups) output.Bytes(table);
                return output.ToArray();
            }
            // Arrays of glyphs by glyph id, each over the glyphs it substitutes.
            foreach (var (substitution, _) in s_contextualSubstitutions)
            {
                var gids = substitution.Keys.Select(Gid).Order().ToArray();
                var byGid = substitution.ToDictionary(s => Gid(s.Key), s => Gid(s.Value));
                for (var g = gids[0]; g <= gids[^1]; g++) output.U16(byGid.GetValueOrDefault(g, 0));
            }
            return output.ToArray();
        }

        // The value an entry names substitution i by: its index (morx), or its array's offset in words from the start of
        // the state table, less the first glyph id it covers (mort; negative when that's further).
        int Index(int at, int i)
        {
            if (extended) return i;
            var offset = at;
            foreach (var (substitution, _) in s_contextualSubstitutions.Take(i))
            {
                var gids = substitution.Keys.Select(Gid).Order().ToArray();
                offset += 2 * (gids[^1] - gids[0] + 1);
            }
            return FloorDivide(offset, 2) - s_contextualSubstitutions[i].Substitution.Keys.Select(Gid).Min();
        }

        int[][] Entries(int at) =>
        [
            [0, 0, no, no], [2, SetMark, no, no], [2, 0, no, no], [3, SetMark, no, no],
            [0, 0, Index(at, 0), Index(at, 1)], [0, 0, Index(at, 2), no], [0, 0, Index(at, 2), no], [3, 0, no, no],
            [0, 0, no, Index(at, 3)],
        ];

        return MorphMachine(
            extended, new Dictionary<string, long> { ["f"] = 4, ["g"] = 5, ["h"] = 6, ["e"] = 7 }, [start, start, afterF, afterH], Entries, 2,
            t => [t], Tail, classFormat: 2);
    }

    /// <summary>
    /// x y z forms X; x y before a space forms Y there, but not at the end of the text, where actions do nothing (marks
    /// between the components are carried over). s t u forms U at the u, stored, and then (morx only) U at the s, from
    /// the sum of all three, deleting the rest; a second t after s t is pushed twice without advancing, which counts
    /// once. t u forms a grave accent at the u, stored, and the stack runs out before an action marked last, so the
    /// accent stays (with a mark's class). A component's value is found by a signed offset from its glyph id: region 0
    /// of the values, for the last component popped, starts at s (so its offset is negative); region 1 holds every
    /// glyph's; region 2 holds u's alone. The values add up to the ligature's index in morx, and to its offset from the
    /// start of the state table in mort, which regions 0 and 2 carry.
    /// </summary>
    private static byte[] LigatureSubtable(bool extended)
    {
        //                  EOT OOB DEL EOL x  y  z  s  t   u   space
        int[] start = [0, 0, 0, 0, 1, 0, 0, 4, 13, 0, 0];
        int[] afterX = [0, 5, 5, 0, 1, 2, 0, 4, 0, 0, 0];
        int[] afterXy = [10, 6, 6, 0, 1, 0, 3, 4, 0, 0, 7];
        int[] afterS = [0, 0, 0, 0, 1, 0, 0, 4, 8, 0, 0];
        int[] afterSt = [0, 0, 0, 0, 1, 0, 0, 4, 11, 9, 0];
        int[] afterStt = [0, 0, 0, 0, 1, 0, 0, 4, 12, 9, 0];
        int[] afterT = [0, 0, 0, 0, 1, 0, 0, 4, 13, 14, 0];
        string[] ligatures = ["Y", "X", "U", "S", "gravecomb"];
        var low = Gid("s");
        // (glyphs covered, values, whether mort's values carry the ligatures' offset)
        (IReadOnlyList<string> Covered, Dictionary<string, int> Values, bool Carries)[] regions =
        [
            ([.. Glyphs.Take(Gid("z") + 1).Skip(low)], new Dictionary<string, int> { ["z"] = 1, ["y"] = 0, ["u"] = 2 }, true),
            (Glyphs, new Dictionary<string, int> { ["s"] = 1 }, false),
            (["t", "u"], new Dictionary<string, int> { ["u"] = 4 }, true),
        ];
        var regionAt = Enumerable.Range(0, regions.Length).Select(i => regions.Take(i).Sum(r => r.Covered.Count)).ToArray();
        // Per action, from the last component pushed: (region, flags).
        (int Region, uint Flags)[][] actions =
        [
            [(0, 0), (1, 0), (1, LigLast)], // z y x: 1 + 0 + 0
            [(0, 0), (1, LigLast)], // y x: 0 + 0
            extended ? [(0, LigStore), (1, 0), (1, LigLast)] : [(0, LigLast)], // u (2), then t s: 2 + 0 + 1
            [(2, LigStore), (1, 0), (1, 0)], // u (4), t, and then none left
        ];
        var starts = Enumerable.Range(0, actions.Length).Select(i => actions.Take(i).Sum(a => a.Length)).ToArray();
        var actionCount = actions.Sum(a => a.Length);
        var valueCount = regions.Sum(r => r.Covered.Count);

        (int Actions, int Components, int Ligatures) Layout(int at)
        {
            var componentsAt = at + (4 * actionCount);
            return (at, componentsAt, componentsAt + (2 * valueCount));
        }

        byte[] Tail(int at)
        {
            var (_, componentsAt, ligaturesAt) = Layout(at);
            var output = new BigEndian();
            foreach (var group in actions)
            {
                foreach (var (region, flags) in group)
                {
                    var offset = regionAt[region] - Gid(regions[region].Covered[0]);
                    if (!extended) offset += FloorDivide(componentsAt, 2);
                    output.U32(flags | (uint)(offset & 0x3FFFFFFF));
                }
            }
            foreach (var (covered, values, carries) in regions)
            {
                foreach (var g in covered)
                {
                    var v = values.GetValueOrDefault(g, 0);
                    // mort's values are byte offsets from the start of the state table.
                    if (!extended) v = (2 * v) + (carries ? ligaturesAt : 0);
                    output.U16(v);
                }
            }
            foreach (var ligature in ligatures) output.U16(Gid(ligature));
            return output.ToArray();
        }

        int[][] Entries(int at)
        {
            var actionsAt = Layout(at).Actions;
            (int State, int Flags, int? Action)[] rows =
            [
                (0, 0, null), (2, SetComponent, null), (3, SetComponent, null), (0, SetComponent, 0), (4, SetComponent, null),
                (2, 0, null), (3, 0, null), (0, DontAdvance, 1), (5, SetComponent, null), (0, SetComponent, 2), (0, 0, 1),
                (6, SetComponent | DontAdvance, null), (5, SetComponent, null), (7, SetComponent, null), (0, SetComponent, 3),
            ];
            return
            [
                .. rows.Select(row => extended
                    // morx names the first action by its index.
                    ? row.Action is { } action ? new[] { row.State, row.Flags | PerformAction, starts[action] } : [row.State, row.Flags, 0]
                    // mort names the action by its offset from the start of the state table, in the flags.
                    : [row.State, row.Flags | (row.Action is { } a ? actionsAt + (4 * starts[a]) : 0)]),
            ];
        }

        var classes = new Dictionary<string, long> { ["x"] = 4, ["y"] = 5, ["z"] = 6, ["s"] = 7, ["t"] = 8, ["u"] = 9, ["space"] = 10 };
        int[][] states = [start, start, afterX, afterXy, afterS, afterSt, afterStt, afterT];
        return MorphMachine(
            extended, classes, states, Entries, extended ? 1 : 0, t =>
            {
                var (actionsAt, componentsAt, ligaturesAt) = Layout(t);
                return [actionsAt, componentsAt, ligaturesAt];
            }, Tail, classFormat: 4);
    }

    /// <summary>The glyphs the insertion subtable inserts, by index.</summary>
    private static readonly string[] s_insertionGlyphs = ["comma", "period", "hyphen", "acutecomb"];

    /// <summary>
    /// m marks itself; n after it inserts a comma after the mark and a period before itself. n alone inserts an acute
    /// after itself, which takes a mark's class; i inserts a hyphen and an acute before itself, and so takes the acute's
    /// class itself (as in HarfBuzz, which sets each inserted glyph's class on the current glyph and copies it from
    /// there). k inserts a period after itself without advancing, so that it sees k again, in a state where k only
    /// advances. Z does the same in the start state, over and over until the buffer's limits stop it, and R inserts two
    /// glyphs after the mark the same way, marking where it stood before the insertion. The end of the text inserts a
    /// period in the start state, and a hyphen before the mark once m is marked; i after m names glyphs to insert but no
    /// count, so nothing is. g marks itself and stays in the start state, which makes it one of the glyphs that start
    /// the subtable. y inserts a comma after the mark and marks where it stood before that, which is where the comma now
    /// is: a second y inserts its comma after the first one's.
    /// </summary>
    private static byte[] InsertionSubtable(bool extended)
    {
        var no = 0xFFFF;
        //                 EOT OOB DEL EOL m  n  i  k  Z   g   R   y
        int[] start = [6, 0, 0, 0, 1, 3, 4, 5, 11, 12, 13, 14];
        int[] afterM = [7, 8, 8, 0, 1, 2, 9, 5, 11, 12, 13, 14];
        int[] afterK = [0, 0, 0, 0, 1, 3, 4, 10, 11, 12, 13, 14];
        int[] afterY = [0, 0, 0, 0, 1, 3, 4, 5, 11, 12, 13, 15];
        int[][] entries =
        [
            [0, 0, no, no],
            [2, SetMark, no, no],
            [0, InsertionCount(current: 1, marked: 1) | CurrentBefore, 1, 0],
            [0, InsertionCount(current: 1), 3, no],
            [0, InsertionCount(current: 2) | CurrentBefore, 2, no],
            [3, InsertionCount(current: 1) | DontAdvance, 1, no],
            [0, InsertionCount(current: 1), 1, no],
            [0, InsertionCount(marked: 1) | MarkedBefore, no, 2],
            [2, 0, no, no],
            [0, 0, 0, no],
            [0, 0, no, no],
            [0, InsertionCount(current: 1) | DontAdvance, 1, no],
            [0, SetMark, no, no],
            [0, InsertionCount(marked: 2) | DontAdvance | SetMark, no, 1],
            [4, InsertionCount(marked: 1) | SetMark, no, 0],
            [0, InsertionCount(marked: 1), no, 0],
        ];
        var glyphs = new BigEndian();
        foreach (var glyph in s_insertionGlyphs) glyphs.U16(Gid(glyph));
        var glyphBytes = glyphs.ToArray();
        return MorphMachine(
            extended,
            new Dictionary<string, long> { ["m"] = 4, ["n"] = 5, ["i"] = 6, ["k"] = 7, ["Z"] = 8, ["g"] = 9, ["R"] = 10, ["y"] = 11 },
            [start, start, afterM, afterK, afterY],
            _ => entries, 2,
            t => [t], _ => glyphBytes, classFormat: extended ? 8 : 2);
    }

    /// <summary>
    /// <paramref name="mark"/> marks itself, and <paramref name="trigger"/> after it (in the order the subtable runs in)
    /// substitutes the mark with <paramref name="substitute"/>.
    /// </summary>
    private static byte[] MarkContextualSubtable(bool extended, string mark, string trigger, string substitute)
    {
        var no = extended ? 0xFFFF : 0;
        //               EOT OOB DEL EOL mark trigger
        int[] start = [0, 0, 0, 0, 1, 0];
        int[] marked = [0, 2, 2, 0, 1, 3];

        int Index(int at) => extended ? 0 : FloorDivide(at, 2) - Gid(mark);

        byte[] Tail(int _) => extended
            ? [.. new BigEndian().U32(4).ToArray(), .. Lookup(6, new Dictionary<string, long> { [mark] = Gid(substitute) })]
            : new BigEndian().U16(Gid(substitute)).ToArray();

        int[][] Entries(int at) => [[0, 0, no, no], [2, SetMark, no, no], [2, 0, no, no], [0, 0, Index(at), no]];

        return MorphMachine(
            extended, new Dictionary<string, long> { [mark] = 4, [trigger] = 5 }, [start, start, marked], Entries, 2, t => [t], Tail);
    }

    /// <summary>A noncontextual subtable: a lookup of <paramref name="format"/> substituting glyphs glyph for glyph.</summary>
    private static byte[] NoncontextualSubtable(int format, Dictionary<string, string> substitution)
    {
        if (format == 0)
        {
            // Format 0 has a value for every glyph, and substitutes each with it.
            var every = Glyphs.ToDictionary(g => g, g => g);
            foreach (var (from, to) in substitution) every[from] = to;
            substitution = every;
        }
        return Lookup(format, ToGids(substitution));
    }

    /// <summary>A feature of a chain: its type and setting, and the flags it turns on and leaves on.</summary>
    private sealed record ChainFeature(int Type, int Setting, uint EnableFlags, uint DisableFlags);

    /// <summary>A subtable of a chain: its type, coverage bits, flags and body.</summary>
    private sealed record ChainSubtable(int Type, int Coverage, uint Flags, byte[] Body);

    /// <summary>
    /// A chain of <paramref name="features"/> and <paramref name="subtables"/>. With <paramref name="coverage"/> (morx
    /// version 3), the offset of each subtable's glyph coverage after the subtables, null naming the bitfield after
    /// them.
    /// </summary>
    private static byte[] MorphChain(
        bool extended, uint defaultFlags, IReadOnlyList<ChainFeature> features, IReadOnlyList<ChainSubtable> subtables, IReadOnlyList<long?>? coverage = null)
    {
        var body = new BigEndian();
        foreach (var (type, setting, enable, disable) in features) body.U16(type).U16(setting).U32(enable).U32(disable);
        foreach (var (type, bits, flags, subtable) in subtables)
        {
            var padding = PaddingTo4(subtable.Length);
            if (extended) body.U32(12 + subtable.Length + padding).U32(((long)bits << 24) | (uint)type).U32(flags);
            else body.U16(8 + subtable.Length + padding).U16((bits << 8) | type).U32(flags);
            body.Bytes(subtable).Zeros(padding);
        }
        if (coverage is not null)
        {
            foreach (var offset in coverage) body.U32(offset ?? 4 * coverage.Count);
            if (coverage.Contains(null)) body.Bytes(GlyphBitfield());
            body.Zeros(PaddingTo4(body.Length));
        }
        var head = extended
            ? new BigEndian().U32(defaultFlags).U32(16 + body.Length).U32(features.Count).U32(subtables.Count)
            : new BigEndian().U32(defaultFlags).U32(12 + body.Length).U16(features.Count).U16(subtables.Count);
        return head.Bytes(body.ToArray()).ToArray();
    }

    /// <summary>A morx table (of <paramref name="version"/>) or a mort table of <paramref name="chains"/>.</summary>
    private static byte[] MorphTable(bool extended, IReadOnlyList<byte[]> chains, int version = 2)
    {
        var output = new BigEndian().U16(extended ? version : 1).U16(0).U32(chains.Count);
        foreach (var chain in chains) output.Bytes(chain);
        return output.ToArray();
    }

    private const uint All = 0xFFFFFFFF;
    private const uint LigaFlag = 0x04, DligFlag = 0x80, SmcpFlag = 0x10, Aalt1Flag = 0x20, Aalt2Flag = 0x40, OnumFlag = 0x100;

    private static readonly ChainFeature[] s_mainFeatures =
    [
        new(Ligatures, LigaOff, 0, All & ~LigaFlag),
        new(Ligatures, LigaOn, LigaFlag, All),
        new(Ligatures, DligOn, DligFlag, All),
        new(Ligatures, DligOn + 1, 0, All & ~DligFlag),
        new(LetterCase, SmallCaps, SmcpFlag, All),
        new(CharacterAlternatives, 1, Aalt1Flag, All),
        new(CharacterAlternatives, 2, Aalt2Flag, All),
        new(NumberCase, LowerCaseNumbers, OnumFlag, All),
    ];

    /// <summary>
    /// Every type of subtable in turn, each under a flag of its own: rearrangement, contextual, ligature and insertion
    /// on by default (ligatures off with liga off), and the glyph-for-glyph substitutions behind features: small
    /// capitals (by the deprecated letter case type, which smcp falls back to), two character alternatives (the second
    /// first, so that both being on shows), dlig, and onum (which the feat table doesn't offer).
    /// </summary>
    private static byte[] MainChain(bool extended, IReadOnlyList<long?>? coverage = null)
    {
        ChainSubtable[] subtables =
        [
            new(Rearrangement, 0, 0x01, RearrangementSubtable(extended)),
            new(Contextual, 0, 0x02, ContextualSubtable(extended)),
            new(Ligature, 0, LigaFlag, LigatureSubtable(extended)),
            new(Insertion, 0, 0x08, InsertionSubtable(extended)),
            new(Noncontextual, 0, SmcpFlag, NoncontextualSubtable(4, new() { ["a"] = "A", ["b"] = "B", ["c"] = "C", ["d"] = "D", ["e"] = "E" })),
            new(Noncontextual, 0, Aalt2Flag, NoncontextualSubtable(2, new() { ["o"] = "Q" })),
            new(Noncontextual, 0, Aalt1Flag, NoncontextualSubtable(6, new() { ["o"] = "O" })),
            new(Noncontextual, 0, DligFlag, NoncontextualSubtable(8, new() { ["j"] = "J" })),
            new(Noncontextual, 0, OnumFlag, NoncontextualSubtable(0, new() { ["n"] = "N" })),
        ];
        return MorphChain(extended, 0x01 | 0x02 | LigaFlag | 0x08, s_mainFeatures, subtables, coverage);
    }

    /// <summary>
    /// The directions subtables run in: W then L, run backwards (in layout order), makes W lowercase; K then E, run
    /// backwards in logical order, makes K lowercase. A vertical subtable never applies; one for all directions does:
    /// k to a hyphen, and X and H (which only the first chain's ligature and contextual subtables make) to V. A subtable
    /// of an unknown type, last so that HarfBuzz's misplaced glyph sets don't come into it, does nothing.
    /// </summary>
    private static byte[] DirectionChain(bool extended, IReadOnlyList<long?>? coverage = null)
    {
        ChainSubtable[] subtables =
        [
            new(Contextual, MorxBackwards, 1, MarkContextualSubtable(extended, "W", "L", "w")),
            new(Contextual, MorxBackwards | MorxLogical, 1, MarkContextualSubtable(extended, "K", "E", "k")),
            new(Noncontextual, MorxVertical, 1, NoncontextualSubtable(6, new() { ["i"] = "I" })),
            new(Noncontextual, MorxVertical | MorxAllDirections, 1, NoncontextualSubtable(6, new() { ["k"] = "hyphen", ["X"] = "V", ["H"] = "V" })),
            new(3, 0, 1, new byte[16]),
        ];
        return MorphChain(extended, 1, [], subtables, coverage);
    }

    private const int LanguageTag = 39;

    /// <summary>
    /// The ltag table's tags, by index: canonical, needing canonicalizing, a prefix of every private-use language, one
    /// that starts with NUL (the invalid language), and one with characters after the language that end it.
    /// </summary>
    private static readonly byte[][] s_ltag = ["pl"u8.ToArray(), "SR_Latn"u8.ToArray(), "x"u8.ToArray(), "\0ab"u8.ToArray(), "de.utf8"u8.ToArray()];

    /// <summary>An ltag table of <paramref name="tags"/>, the strings after the ranges.</summary>
    private static byte[] LtagTable(byte[][] tags)
    {
        var output = new BigEndian().U32(1).U32(0).U32(tags.Length);
        var at = 12 + (4 * tags.Length);
        var strings = new BigEndian();
        foreach (var tag in tags)
        {
            output.U16(at + strings.Length).U16(tag.Length);
            strings.Bytes(tag);
        }
        return output.Bytes(strings.ToArray()).ToArray();
    }

    /// <summary>
    /// Records of the language tag type, each turning on a substitution of its own (a to g uppercased): settings 1 to 5
    /// name the ltag table's tags, setting 0 names none, and setting 9 one past them (the invalid language, as the NUL
    /// tag is).
    /// </summary>
    private static byte[] LanguageChain(bool extended)
    {
        (int Setting, string Letter)[] settings = [(1, "a"), (2, "b"), (3, "c"), (0, "d"), (9, "e"), (4, "f"), (5, "g")];
        var features = settings.Select((s, i) => new ChainFeature(LanguageTag, s.Setting, 1u << i, All)).ToArray();
        var subtables = settings
            .Select((s, i) => new ChainSubtable(Noncontextual, 0, 1u << i, NoncontextualSubtable(6, new() { [s.Letter] = s.Letter.ToUpperInvariant() })))
            .ToArray();
        return MorphChain(extended, 0, features, subtables);
    }

    /// <summary>A feat table of <paramref name="features"/>: (type, exclusive, settings), sorted by type.</summary>
    private static byte[] FeatTable(IReadOnlyList<(int Type, bool Exclusive, int[] Settings)> features)
    {
        var output = new BigEndian().U16(1).U16(0).U16(features.Count).U16(0).U32(0);
        var settingsAt = 12 + (12 * features.Count);
        var settings = new BigEndian();
        foreach (var (type, exclusive, values) in features)
        {
            output.U16(type).U16(values.Length).U32(settingsAt + settings.Length).U16(exclusive ? 0x8000 : 0).I16(256);
            foreach (var value in values) settings.U16(value).I16(257);
        }
        return output.Bytes(settings.ToArray()).ToArray();
    }

    private static byte[] Feat() => FeatTable(
    [
        (Ligatures, false, [LigaOn, LigaOff, DligOn, DligOn + 1]),
        (LetterCase, true, [0, SmallCaps]),
        (CharacterAlternatives, true, [0, 1, 2]),
    ]);

    /// <summary>The metamorphosis test fonts.</summary>
    public static IReadOnlyList<MorxFont> MorxFonts()
    {
        // Version 3 has the offsets of the glyphs each subtable covers (unused) after each chain's subtables.
        var morx = MorphTable(
            true,
            [MainChain(true, coverage: [All, 0, .. Enumerable.Repeat<long?>(null, 7)]), DirectionChain(true, [All, All, All, All, All])],
            version: 3);
        var mort = MorphTable(false, [MainChain(false), DirectionChain(false)]);
        // A chain that claims to be longer than the table: the morx table is rejected, and mort used instead.
        var bad = MorphTable(true, [DirectionChain(true)]);
        bad = [.. bad.AsSpan(0, 12), .. new BigEndian().U32(bad.Length).ToArray(), .. bad.AsSpan(16)];
        var small = MorphTable(true, [DirectionChain(true)]);
        // With morx in GSUB's place, the face counts as having no GSUB, so kerx positions though it has GPOS.
        var kerx = KerxTable([new(0, 0, KerxPairs([("a", "b", -50), ("L", "W", -40)]))]);
        var feat = Feat();
        // The lengths HarfBuzz recognizes AALMAGHRIBI.ttf by: its morx table is ignored, so GSUB applies.
        (string Tag, int Length)[] blocked = [("morx", 19892), ("GSUB", 2794), ("GDEF", 340)];
        return
        [
            new("AatTest-Morx.ttf", true, false, [("morx", morx), ("feat", feat)], null),
            new("AatTest-MorxNoFeat.ttf", true, false, [("morx", morx)], null),
            new("AatTest-Mort.ttf", true, false, [("mort", mort), ("feat", feat)], null),
            new("AatTest-MorxBad.ttf", true, false, [("morx", bad), ("mort", mort), ("feat", feat)], null),
            new("AatTest-MorxGsub.ttf", true, true, [("morx", small), ("kerx", kerx)], null),
            new("AatTest-MorxBlocked.ttf", true, true, Padded([("morx", small)], blocked), blocked),
            // Records turned on by the run's language, without a feat table.
            new("AatTest-MorxLtag.ttf", true, false, [("morx", MorphTable(true, [LanguageChain(true)])), ("ltag", LtagTable(s_ltag))], null),
            new("AatTest-MortLtag.ttf", true, false, [("mort", MorphTable(false, [LanguageChain(false)])), ("ltag", LtagTable(s_ltag))], null),
        ];
    }

    /// <summary><paramref name="tables"/>, each that <paramref name="pad"/> names followed by zeros to its length.</summary>
    private static List<(string Tag, byte[] Data)> Padded(IReadOnlyList<(string Tag, byte[] Data)> tables, IReadOnlyList<(string Tag, int Length)> pad)
    {
        var padded = new List<(string Tag, byte[] Data)>();
        foreach (var (tag, data) in tables)
        {
            var length = pad.FirstOrDefault(p => p.Tag == tag).Length;
            padded.Add((tag, new BigEndian().Bytes(data).PadTo(length).ToArray()));
        }
        return padded;
    }

    // --- GDEF HarfBuzz ignores ---

    /// <summary>
    /// The fonts with <see cref="GdefXMarkFea"/>'s GDEF and <see cref="GposFea"/>'s GPOS. Padded to the lengths of
    /// Cantarell 0.0.21's tables, HarfBuzz's blocklist ignores the GDEF; unpadded, it counts.
    /// </summary>
    public static IReadOnlyList<GdefFont> GdefFonts() =>
    [
        new("AatTest-Gdef.ttf", null),
        new("AatTest-GdefBlocked.ttf", [("GDEF", 188), ("GSUB", 248), ("GPOS", 3852)]),
    ];

    // --- trak and STAT ---

    /// <summary>
    /// Track data placed <paramref name="at"/> bytes into the trak table: <paramref name="tracks"/> are (track, values
    /// at each size) pairs, <paramref name="sizes"/> the point sizes; the sizes and the values follow the track records.
    /// </summary>
    private static byte[] TrackData(int at, (double Track, int[] Values)[] tracks, double[] sizes)
    {
        var output = new BigEndian().U16(tracks.Length).U16(sizes.Length).U32(at + 8 + (8 * tracks.Length));
        var valuesAt = at + 8 + (8 * tracks.Length) + (4 * sizes.Length);
        var values = new BigEndian();
        foreach (var (track, trackValues) in tracks)
        {
            if (trackValues.Length != sizes.Length) throw new GeneratorException($"track {track} has {trackValues.Length} values for {sizes.Length} sizes");
            output.I32(Fixed(track)).U16(256).U16(valuesAt + values.Length);
            foreach (var value in trackValues) values.I16(value);
        }
        foreach (var size in sizes) output.I32(Fixed(size));
        return output.Bytes(values.ToArray()).ToArray();
    }

    /// <summary>A 16.16 fixed-point number, rounded half to even.</summary>
    private static long Fixed(double value) => (long)Math.Round(value * 65536, MidpointRounding.ToEven);

    /// <summary>A trak table with horizontal and (optionally) vertical track data, each (tracks, sizes) or null.</summary>
    private static byte[] TrakTable(
        ((double Track, int[] Values)[] Tracks, double[] Sizes)? horizontal, ((double Track, int[] Values)[] Tracks, double[] Sizes)? vertical = null, int major = 1)
    {
        var data = new BigEndian();
        var offsets = new List<int>();
        foreach (var direction in new[] { horizontal, vertical })
        {
            if (direction is not { } d)
            {
                offsets.Add(0);
                continue;
            }
            offsets.Add(12 + data.Length);
            data.Bytes(TrackData(12 + data.Length, d.Tracks, d.Sizes));
        }
        return new BigEndian().U32((long)major << 16).U16(0).U16(offsets[0]).U16(offsets[1]).U16(0).Bytes(data.ToArray()).ToArray();
    }

    /// <summary>
    /// A STAT table with a weight and a width axis and <paramref name="values"/>, the bytes of its axis value tables (by
    /// default one of each format), each listed by an offset from the list of offsets.
    /// </summary>
    private static byte[] StatTable(int minor = 2, IReadOnlyList<byte[]>? values = null)
    {
        values ??=
        [
            new BigEndian().U16(1).U16(0).U16(0).U16(256).I32(400 << 16).ToArray(),
            new BigEndian().U16(2).U16(1).U16(0).U16(257).I32(100 << 16).I32(75 << 16).I32(125 << 16).ToArray(),
            new BigEndian().U16(3).U16(0).U16(0).U16(258).I32(400 << 16).I32(700 << 16).ToArray(),
            new BigEndian().U16(4).U16(2).U16(0).U16(259).U16(0).I32(700 << 16).U16(1).I32(100 << 16).ToArray(),
        ];
        var axes = new BigEndian().Tag("wght").U16(256).U16(0).Tag("wdth").U16(257).U16(1).ToArray();
        var offsets = new BigEndian();
        var body = new BigEndian();
        foreach (var value in values)
        {
            offsets.U16((2 * values.Count) + body.Length);
            body.Bytes(value);
        }
        return new BigEndian()
            .U16(1).U16(minor).U16(8).U16(2).U32(20).U16(values.Count).U32(20 + axes.Length).U16(2)
            .Bytes(axes).Bytes(offsets.ToArray()).Bytes(body.ToArray())
            .ToArray();
    }

    /// <summary>
    /// Track 0 at sizes up to 144 points, between the tracks either side of it. The values are such that sizes between
    /// those listed give halves (rounded up), negative ones too.
    /// </summary>
    private static readonly ((double Track, int[] Values)[] Tracks, double[] Sizes) s_tracks =
    (
        [(-1.0, [300, 160, 90, 41, -20, -60]), (0.0, [200, 61, 0, -15, -71, -100]), (1.0, [0, 0, 0, 0, 0, 1000])],
        [1, 9, 12, 24, 72, 144]
    );

    /// <summary>Vertical data, which horizontal text doesn't use.</summary>
    private static readonly ((double Track, int[] Values)[] Tracks, double[] Sizes) s_vertical = ([(0.0, [900, 900])], [10, 20]);

    /// <summary>The tracking test fonts.</summary>
    public static IReadOnlyList<TrakFont> TrakFonts()
    {
        var trak = TrakTable(s_tracks, s_vertical);
        // Without track 0: interpolated between the tracks either side, -1.5 and 0.5, at sizes with fractions.
        var between = TrakTable(([(-1.5, [-40, 90, 301]), (0.5, [80, 10, -53])], [8.25, 16.5, 33.75]));
        // One track, not 0, at one size: its value at every size.
        var one = TrakTable(([(2.0, [37])], [100]));
        // The vertical track's values run past the end.
        var badVertical = TrakTable(s_tracks, s_vertical)[..^4];
        // A format 4 axis value listing more axes than the table holds.
        var badStat = StatTable(values: [new BigEndian().U16(4).U16(9).U16(0).U16(259).U16(0).I32(700 << 16).ToArray()]);
        return
        [
            new("AatTest-Trak.ttf", true, trak, StatTable()),
            new("AatTest-TrakBetween.ttf", false, between, StatTable(minor: 1, values: [])),
            new("AatTest-TrakOne.ttf", false, one, StatTable()),
            new("AatTest-TrakBadVertical.ttf", true, badVertical, StatTable()),
            new("AatTest-TrakVersion2.ttf", true, TrakTable(s_tracks, major: 2), StatTable()),
            new("AatTest-TrakStat10.ttf", true, trak, StatTable(minor: 0)),
            new("AatTest-TrakBadStat.ttf", true, trak, badStat),
        ];
    }

    // --- writing ---

    /// <summary>The number of bits <paramref name="value"/> (not negative) takes: 0 for 0.</summary>
    private static int BitLength(long value) => 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)value);

    /// <summary>Division rounded towards negative infinity.</summary>
    private static int FloorDivide(int value, int divisor) => (int)Math.Floor((double)value / divisor);

    /// <summary>The zeros that bring <paramref name="length"/> bytes to a multiple of four.</summary>
    private static int PaddingTo4(int length) => (4 - (length % 4)) % 4;

    /// <summary>
    /// Big-endian bytes, appended to. A value that doesn't fit its field throws rather than wrapping around.
    /// </summary>
    private sealed class BigEndian
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public BigEndian U8(long value) => Write(value, 1, signed: false);

        public BigEndian U16(long value) => Write(value, 2, signed: false);

        public BigEndian I16(long value) => Write(value, 2, signed: true);

        public BigEndian U32(long value) => Write(value, 4, signed: false);

        public BigEndian I32(long value) => Write(value, 4, signed: true);

        /// <summary>A value of <paramref name="size"/> bytes, signed if it is negative.</summary>
        public BigEndian Value(long value, int size) => Write(value, size, signed: value < 0);

        /// <summary>A four-byte tag.</summary>
        public BigEndian Tag(string tag)
        {
            if (tag.Length != 4) throw new GeneratorException($"the tag '{tag}' isn't four characters");
            foreach (var c in tag) U8(c);
            return this;
        }

        public BigEndian Bytes(ReadOnlySpan<byte> bytes)
        {
            _bytes.AddRange(bytes);
            return this;
        }

        /// <summary><paramref name="count"/> zeros; none if it isn't positive.</summary>
        public BigEndian Zeros(int count)
        {
            for (var i = 0; i < count; i++) _bytes.Add(0);
            return this;
        }

        /// <summary>Zeros up to <paramref name="length"/> bytes; none if there are as many already.</summary>
        public BigEndian PadTo(int length) => Zeros(length - Length);

        public byte[] ToArray() => [.. _bytes];

        private BigEndian Write(long value, int size, bool signed)
        {
            var bits = 8 * size;
            var (min, max) = signed ? (-(1L << (bits - 1)), (1L << (bits - 1)) - 1) : (0L, (1L << bits) - 1);
            if (value < min || value > max)
                throw new GeneratorException($"{value} doesn't fit in {size} {(signed ? "signed" : "unsigned")} byte{(size == 1 ? "" : "s")}");
            for (var shift = bits - 8; shift >= 0; shift -= 8) _bytes.Add((byte)(value >> shift));
            return this;
        }
    }

    // --- the font files ---

    /// <summary>Every AatTest font, by file name, and how it is built.</summary>
    public static IEnumerable<(string Name, Func<byte[]> Build)> Fonts()
    {
        foreach (var font in KernFonts())
        {
            yield return (font.Name, () =>
            {
                var builder = BaseFont(font.Gpos);
                builder.SetTable("kern", font.Kern);
                return builder.Build();
            }
            );
        }
        foreach (var font in KerxFonts())
        {
            yield return (font.Name, () =>
            {
                var builder = BaseFont(font.Gpos);
                if (font.Gsub) builder.AddFeatures(GsubFea, ["GSUB"]);
                builder.SetTable("kerx", font.Kerx);
                if (font.Ankr is not null) builder.SetTable("ankr", font.Ankr);
                if (font.Kern is not null) builder.SetTable("kern", font.Kern);
                return builder.Build();
            }
            );
        }
        foreach (var font in MorxFonts())
        {
            yield return (font.Name, () =>
            {
                var builder = BaseFont(font.Gpos);
                if (font.Gsub) builder.AddFeatures(MorxGsubFea, ["GSUB"]);
                foreach (var (tag, data) in font.Tables) builder.SetTable(tag, data);
                foreach (var (tag, length) in font.Pad ?? [])
                {
                    if (!font.Tables.Any(t => t.Tag == tag)) Pad(builder, tag, length);
                }
                return builder.Build();
            }
            );
        }
        foreach (var font in GdefFonts())
        {
            yield return (font.Name, () =>
            {
                var builder = BaseFont(gpos: true);
                builder.RemoveTable("GDEF");
                builder.AddFeatures(GdefXMarkFea, ["GDEF", "GSUB"]);
                foreach (var (tag, length) in font.Pad ?? []) Pad(builder, tag, length);
                return builder.Build();
            }
            );
        }
        foreach (var font in TrakFonts())
        {
            yield return (font.Name, () =>
            {
                var builder = BaseFont(font.Gpos);
                builder.SetTable("trak", font.Trak);
                builder.SetTable("STAT", font.Stat);
                return builder.Build();
            }
            );
        }
    }

    /// <summary>
    /// The glyphs, character map and metrics every font has, with <see cref="GposFea"/>'s GPOS and GDEF when
    /// <paramref name="gpos"/>, else <see cref="GdefFea"/>'s GDEF.
    /// </summary>
    private static FontBuilder BaseFont(bool gpos)
    {
        var builder = new FontBuilder(Glyphs)
        {
            Timestamp = 3880000000,
            CharacterMap = CharacterMap(),
            Glyphs = Glyphs.ToDictionary(g => g, g => Box(g) is var (xMin, yMin, xMax, yMax) ? TrueTypeGlyph.Rectangle(xMin, yMin, xMax, yMax) : TrueTypeGlyph.Empty),
            Metrics = Glyphs.ToDictionary(g => g, g => (Advance(g), LeftSideBearing(g))),
            Ascender = 900,
            Descender = -200,
            TypoAscender = 900,
            TypoDescender = -200,
            WinAscent = 900,
            WinDescent = 200,
        };
        builder.AddName("Cis AAT Test", 1);
        builder.AddName("Regular", 2);
        builder.AddFeatures(gpos ? GposFea : GdefFea, ["GSUB", "GPOS", "GDEF"]);
        return builder;
    }

    /// <summary>The font's table <paramref name="tag"/> followed by zeros to <paramref name="length"/> bytes.</summary>
    private static void Pad(FontBuilder builder, string tag, int length)
    {
        var data = builder.Table(tag) ?? throw new GeneratorException($"no {tag} to pad");
        if (data.Length > length) throw new GeneratorException($"{tag} is {data.Length} bytes, more than the {length} to pad it to");
        builder.SetTable(tag, [.. data, .. new byte[length - data.Length]]);
    }
}
