using System.Globalization;
using System.Text.RegularExpressions;

namespace Cis.Generators;

/// <summary>
/// Generates <c>src/Cis.Text/Shaping/UseCharacters.g.cs</c>, the category the Universal Shaping Engine gives each
/// character.
/// </summary>
/// <remarks>
/// The data is what HarfBuzz's gen-use-table.py makes of the UCD (IndicSyllabicCategory, IndicPositionalCategory,
/// ArabicShaping, DerivedCoreProperties, UnicodeData, Blocks and Scripts) and Microsoft's overrides of the first two
/// (ms-use/*-Additional.txt in HarfBuzz's source), ported line for line below; the category numbers are those of the
/// USE syllable machine (hb-ot-shaper-use-machine.hh). To check the port, compile HarfBuzz's own table, dump every
/// code point and pass the dump as the third argument, which compares instead of writing:
/// <code>
/// printf '#include "hb.hh"\n#include "hb-ot-shaper-use-table.hh"\n#include &lt;cstdio&gt;\nint main() { for (unsigned u = 0; u &lt; 0x110000; u++)
///   printf("%X %X\\n", u, hb_use_get_category(u)); }' &gt; dump.cc
/// clang++ -std=c++17 -I /path/to/harfbuzz/src dump.cc -o dump &amp;&amp; ./dump &gt; harfbuzz.txt
/// </code>
/// </remarks>
internal static partial class UseTables
{
    private const string Output = "src/Cis.Text/Shaping/UseCharacters.g.cs";
    private const int BlockBits = 7;

    // --- gen-use-table.py, as HarfBuzz has it ---

    private static readonly string[] s_disabledScripts = ["Arabic", "Lao", "Samaritan", "Syriac", "Thai"];

    /// <summary>
    /// The files read, in gen-use-table.py's order, with the field each takes its value from. The last two are
    /// Microsoft's overrides of the first two, and replace their values.
    /// </summary>
    private static readonly (string Name, bool InHarfBuzz, int Field)[] s_files =
    [
        ("IndicSyllabicCategory.txt", false, 1),
        ("IndicPositionalCategory.txt", false, 1),
        ("ArabicShaping.txt", false, 2),
        ("DerivedCoreProperties.txt", false, 1),
        ("UnicodeData.txt", false, 2),
        ("Blocks.txt", false, 1),
        ("Scripts.txt", false, 1),
        ("ms-use/IndicSyllabicCategory-Additional.txt", true, 1),
        ("ms-use/IndicPositionalCategory-Additional.txt", true, 1),
    ];

    private static readonly string[] s_defaults = ["Other", "Not_Applicable", "jt_X", "", "Cn", "No_Block", "Unknown"];

    /// <summary>A character's properties, as map_to_use takes them.</summary>
    private readonly record struct Character(int U, string Uisc, string Uipc, string Ajt, bool Udi, string Ugc);

    private static bool IsBase(Character c) =>
        c.Uisc is "Number" or "Consonant" or "Consonant_Head_Letter" or "Tone_Letter" or "Vowel_Independent" ||
        // TODO: https://github.com/MicrosoftDocs/typography-issues/issues/484
        (c.Ajt is "jt_C" or "jt_D" or "jt_L" or "jt_R" && c.Uisc != "Joiner") ||
        (c.Ugc == "Lo" && c.Uisc is "Avagraha" or "Bindu" or "Consonant_Final" or "Consonant_Medial" or "Consonant_Subjoined" or "Vowel" or "Vowel_Dependent");

    private static bool IsBaseNum(Character c) => c.Uisc == "Brahmi_Joining_Number";

    private static bool IsBaseOther(Character c) =>
        c.Uisc == "Consonant_Placeholder" || c.U is 0x2015 or 0x2022 or 0x25FB or 0x25FC or 0x25FD or 0x25FE;

    // Also includes VARIATION_SELECTOR and ZWJ.
    private static bool IsCgj(Character c) => c.Uisc == "Joiner" || (c.Udi && c.Ugc is "Mc" or "Me" or "Mn");

    private static bool IsConsFinal(Character c) => (c.Uisc == "Consonant_Final" && c.Ugc != "Lo") || c.Uisc == "Consonant_Succeeding_Repha";

    private static bool IsConsFinalMod(Character c) => c.Uisc == "Syllable_Modifier";

    // Consonant_Initial_Postfixed is new in Unicode 11; not in the spec.
    private static bool IsConsMed(Character c) => (c.Uisc == "Consonant_Medial" && c.Ugc != "Lo") || c.Uisc == "Consonant_Initial_Postfixed";

    private static bool IsConsMod(Character c) => c.Uisc is "Nukta" or "Gemination_Mark" or "Consonant_Killer";

    private static bool IsConsSub(Character c) => c.Uisc == "Consonant_Subjoined" && c.Ugc != "Lo";

    private static bool IsConsWithStacker(Character c) => c.Uisc == "Consonant_With_Stacker";

    private static bool IsHalant(Character c) => c.Uisc == "Virama" && !IsHalantOrVowelModifier(c);

    // Split off of HALANT.
    private static bool IsHalantOrVowelModifier(Character c) => c.U == 0x0DCA;

    private static bool IsHalantNum(Character c) => c.Uisc == "Number_Joiner";

    private static bool IsHieroglyph(Character c) => c.Uisc == "Hieroglyph";

    private static bool IsHieroglyphJoiner(Character c) => c.Uisc == "Hieroglyph_Joiner";

    private static bool IsHieroglyphMirror(Character c) => c.Uisc == "Hieroglyph_Mirror";

    private static bool IsHieroglyphMod(Character c) => c.Uisc == "Hieroglyph_Modifier";

    private static bool IsHieroglyphSegmentBegin(Character c) => c.Uisc is "Hieroglyph_Mark_Begin" or "Hieroglyph_Segment_Begin";

    private static bool IsHieroglyphSegmentEnd(Character c) => c.Uisc is "Hieroglyph_Mark_End" or "Hieroglyph_Segment_End";

    // Split off of HALANT.
    private static bool IsInvisibleStacker(Character c) => c.Uisc == "Invisible_Stacker" && !IsSakot(c);

    private static bool IsZwnj(Character c) => c.Uisc == "Non_Joiner";

    // Also includes BASE_IND and SYM.
    private static bool IsOther(Character c) =>
        (c.Ugc == "Po" || c.Uisc is "Consonant_Dead" or "Joiner" or "Modifying_Letter" or "Other") &&
        !IsBase(c) && !IsBaseOther(c) && !IsCgj(c) && !IsSymMod(c) && !IsWordJoiner(c);

    private static bool IsReorderingKiller(Character c) => c.Uisc == "Reordering_Killer";

    private static bool IsRepha(Character c) => c.Uisc is "Consonant_Preceding_Repha" or "Consonant_Prefixed";

    // Split off of HALANT.
    private static bool IsSakot(Character c) => c.U == 0x1A60;

    private static bool IsSymMod(Character c) => c.Uisc == "Symbol_Modifier";

    private static bool IsVowel(Character c) => c.Uisc == "Pure_Killer" || (c.Ugc != "Lo" && c.Uisc is "Vowel" or "Vowel_Dependent");

    private static bool IsVowelMod(Character c) =>
        c.Uisc is "Tone_Mark" or "Cantillation_Mark" or "Register_Shifter" or "Visarga" || (c.Ugc != "Lo" && c.Uisc == "Bindu");

    // Also includes Rsv.
    private static bool IsWordJoiner(Character c) =>
        (c.Udi && c.U is not (0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x1BCA0 or 0x1BCA1 or 0x1BCA2 or 0x1BCA3) && c.Uisc == "Other" && !IsCgj(c)) ||
        c.Ugc == "Cn";

    private static readonly (string Use, Func<Character, bool> Is)[] s_useMapping =
    [
        ("B", IsBase),
        ("N", IsBaseNum),
        ("GB", IsBaseOther),
        ("CGJ", IsCgj),
        ("F", IsConsFinal),
        ("FM", IsConsFinalMod),
        ("M", IsConsMed),
        ("CM", IsConsMod),
        ("SUB", IsConsSub),
        ("CS", IsConsWithStacker),
        ("H", IsHalant),
        ("HVM", IsHalantOrVowelModifier),
        ("HN", IsHalantNum),
        ("IS", IsInvisibleStacker),
        ("G", IsHieroglyph),
        ("HM", IsHieroglyphMod),
        ("HR", IsHieroglyphMirror),
        ("J", IsHieroglyphJoiner),
        ("SB", IsHieroglyphSegmentBegin),
        ("SE", IsHieroglyphSegmentEnd),
        ("ZWNJ", IsZwnj),
        ("O", IsOther),
        ("RK", IsReorderingKiller),
        ("R", IsRepha),
        ("Sk", IsSakot),
        ("SM", IsSymMod),
        ("V", IsVowel),
        ("VM", IsVowelMod),
        ("WJ", IsWordJoiner),
    ];

    /// <summary>
    /// The position suffixes of the categories that take them, by the positional categories each covers. A category in
    /// here without suffixes (gen-use-table.py's <c>None</c>) takes none, but may have a position.
    /// </summary>
    private static readonly Dictionary<string, (string Suffix, string[] Positions)[]> s_usePositions = new()
    {
        ["F"] = [("Abv", ["Top"]), ("Blw", ["Bottom"]), ("Pst", ["Right"])],
        ["M"] = [("Abv", ["Top"]), ("Blw", ["Bottom", "Bottom_And_Left", "Bottom_And_Right"]), ("Pst", ["Right"]), ("Pre", ["Left", "Top_And_Bottom_And_Left"])],
        ["CM"] = [("Abv", ["Top"]), ("Blw", ["Bottom", "Overstruck"])],
        ["V"] =
        [
            ("Abv", ["Top", "Top_And_Bottom", "Top_And_Bottom_And_Right", "Top_And_Right"]),
            ("Blw", ["Bottom", "Overstruck", "Bottom_And_Right"]),
            ("Pst", ["Right"]),
            ("Pre", ["Left", "Top_And_Left", "Top_And_Left_And_Right", "Left_And_Right"]),
        ],
        ["VM"] = [("Abv", ["Top"]), ("Blw", ["Bottom", "Overstruck"]), ("Pst", ["Right"]), ("Pre", ["Left"])],
        ["SM"] = [("Abv", ["Top"]), ("Blw", ["Bottom"])],
        ["H"] = [],
        ["HM"] = [],
        ["HR"] = [],
        ["HVM"] = [],
        ["IS"] = [],
        ["B"] = [],
        ["FM"] = [("Abv", ["Top"]), ("Blw", ["Bottom"]), ("Pst", ["Not_Applicable"])],
        ["R"] = [],
        ["RK"] = [],
        ["SUB"] = [],
    };

    /// <summary>Each file's values by code point, the overrides already in the first two.</summary>
    private static Dictionary<int, string>[] ReadFiles(string src, string ucd)
    {
        var data = new Dictionary<int, string>[7];
        for (var i = 0; i < data.Length; i++) data[i] = [];
        for (var i = 0; i < s_files.Length; i++)
        {
            var (name, inHarfBuzz, field) = s_files[i];
            var lines = inHarfBuzz ? File.ReadAllLines(Path.Combine(src, name)) : Sources.UcdLines(ucd, name);
            // UnicodeData.txt has no header; the others name their version first.
            if (!inHarfBuzz && i != 4) Sources.CheckUcdHeader(name, lines[0].Trim());
            foreach (var line in lines)
            {
                var fields = Sources.Fields(line.Split('#')[0]);
                if (fields.Length == 1) continue;
                var (start, end) = Sources.CodeRange(fields[0]);
                var t = fields[field];
                if (i == 2)
                    t = "jt_" + t;
                else if (i == 3 && t != "Default_Ignorable_Code_Point")
                    continue;
                // TODO: https://github.com/MicrosoftDocs/typography-issues/issues/336
                else if (i == 7 && t == "Consonant_Final_Modifier")
                    t = "Syllable_Modifier";
                else if (i == 8 && t == "NA")
                    t = "Not_Applicable";
                var i0 = i < 7 ? i : i - 7;
                for (var u = start; u <= end; u++) data[i0][u] = t;
            }
        }
        return data;
    }

    /// <summary>Each code point's USE category, as gen-use-table.py computes it; the rest are <c>O</c>.</summary>
    private static Dictionary<int, string> UseData(string src, string ucd)
    {
        var unicodeData = ReadFiles(src, ucd);
        var combined = new Dictionary<int, string[]>();
        for (var i = 0; i < unicodeData.Length; i++)
        {
            foreach (var (u, v) in unicodeData[i])
            {
                if (!combined.TryGetValue(u, out var values))
                {
                    if (i >= 4) continue;
                    combined[u] = values = [.. s_defaults];
                }
                values[i] = v;
            }
        }

        var result = new Dictionary<int, string>();
        foreach (var (u, values) in combined)
        {
            if (s_disabledScripts.Contains(values[6])) continue;
            var (uisc, uipc, ajt, udi, ugc) = (values[0], values[1], values[2], values[3].Length > 0, values[4]);

            // Resolve Indic_Syllabic_Category.
            // TODO: These don't have UISC assigned in Unicode 13.0.0, but have UIPC.
            if (u is >= 0x1CE2 and <= 0x1CE8) uisc = "Cantillation_Mark";
            // Tibetan. TODO: These don't have UISC assigned in Unicode 13.0.0, but have UIPC.
            if (u is >= 0x0F18 and <= 0x0F19 or >= 0x0F3E and <= 0x0F3F) uisc = "Vowel_Dependent";
            // TODO: U+1CED should only be allowed after some of the nasalization marks, maybe only for U+1CE9..U+1CF1.
            if (u == 0x1CED) uisc = "Tone_Mark";

            var character = new Character(u, uisc, uipc, ajt, udi, ugc);
            var matches = s_useMapping.Where(m => m.Is(character)).Select(m => m.Use).ToList();
            if (matches.Count != 1) throw new GeneratorException($"U+{u:X4} ({uisc} {udi} {ugc} {ajt}) is {(matches.Count == 0 ? "no category" : string.Join(" and ", matches))}");
            var use = matches[0];

            // Resolve Indic_Positional_Category.
            // TODO: https://github.com/harfbuzz/harfbuzz/pull/1037 and https://github.com/harfbuzz/harfbuzz/issues/1631
            if (u is 0x11302 or 0x11303 or 0x114C1) uipc = "Top";

            if (uipc is not ("Not_Applicable" or "Visual_Order_Left") && u != 0x0F7F && !s_usePositions.ContainsKey(use))
                throw new GeneratorException($"U+{u:X4} ({use} {uisc} {ugc} {ajt}) has position {uipc}");
            if (s_usePositions.TryGetValue(use, out var positions) && positions.Length > 0)
            {
                var suffixes = positions.Where(p => p.Positions.Contains(uipc)).Select(p => p.Suffix).ToList();
                if (suffixes.Count != 1) throw new GeneratorException($"U+{u:X4} ({use} {uisc} {ugc} {ajt}) has no one position for {uipc}");
                use += suffixes[0];
            }
            result[u] = use;
        }
        return result;
    }

    // --- The numbers the machine gives the categories ---

    private static Dictionary<string, int> CategoryNumbers(string src) =>
        CategoryExport().Matches(Sources.HarfBuzzFile(src, "hb-ot-shaper-use-machine.hh"))
            .ToDictionary(m => m.Groups[1].Value, m => Sources.Integer(m.Groups[2].Value));

    // --- C# ---

    private static string CSharpName(string name) => name switch
    {
        "CGJ" => "Cgj",
        "SUB" => "Sub",
        "ZWNJ" => "Zwnj",
        _ => name,
    };

    public static string Run(string[] args)
    {
        if (args.Length is not (2 or 3)) throw GeneratorException.Usage();
        var src = args[0];
        Sources.CheckHarfBuzz(src);
        var data = UseData(src, args[1]);
        var numbers = CategoryNumbers(src);
        var packed = data.ToDictionary(p => p.Key, p => numbers.TryGetValue(p.Value, out var n) ? n : throw new GeneratorException("the machine has no category " + p.Value));
        var @default = numbers["O"];

        if (args.Length == 3)
        {
            var expected = new Dictionary<int, int>();
            foreach (var line in File.ReadAllLines(args[2]))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                expected[Sources.Hex(parts[0])] = Sources.Hex(parts[1]);
            }
            var wrong = Enumerable.Range(0, 0x110000).Where(u => packed.GetValueOrDefault(u, @default) != expected.GetValueOrDefault(u, @default)).ToList();
            if (wrong.Count > 0)
            {
                throw new GeneratorException($"{wrong.Count} code points differ from HarfBuzz's table: " +
                    string.Join(", ", wrong.Take(10).Select(u => $"U+{u:X4} {packed.GetValueOrDefault(u, @default)} not {expected.GetValueOrDefault(u, @default)}")));
            }
            return "all code points match HarfBuzz's table";
        }

        // Two stages: each block of 2^BlockBits code points names one of the distinct blocks, which hold categories.
        const int Size = 1 << BlockBits;
        var limit = ((packed.Keys.Max() / Size) + 1) * Size;
        var blocks = new List<int[]>();
        var blockIndex = new Dictionary<string, int>();
        var index = new List<int>();
        for (var start = 0; start < limit; start += Size)
        {
            int[] block = [.. Enumerable.Range(start, Size).Select(u => packed.GetValueOrDefault(u, @default))];
            var key = string.Join(",", block);
            if (!blockIndex.TryGetValue(key, out var number))
            {
                blockIndex[key] = number = blocks.Count;
                blocks.Add(block);
            }
            index.Add(number);
        }
        if (blocks.Count > 256) throw new GeneratorException("the block index doesn't fit in bytes");

        var categoryLines = numbers.OrderBy(n => n.Value).Select(n => $"    {CSharpName(n.Key)} = {n.Value},");
        var text = $$"""
            // <auto-generated>
            // Generated by Cis.Generators use-tables from the Unicode Character Database {{Sources.UcdVersion}} and HarfBuzz {{Sources.HarfBuzzVersion}}, as
            // HarfBuzz's gen-use-table.py makes its table. Do not edit.
            // Unicode data: Copyright © 1991-2026 Unicode, Inc. Distributed under the Unicode License v3 (see ../Unicode/UNICODE-LICENSE).
            // HarfBuzz: see HARFBUZZ-LICENSE. Microsoft's Universal Shaping Engine overrides (ms-use/*-Additional.txt): MIT License,
            // Copyright (c) Microsoft Corporation (see MS-USE-LICENSE).
            // </auto-generated>

            namespace Cis.Text;

            /// <summary>
            /// The category of a character in the Universal Shaping Engine's syllable machine (HarfBuzz's <c>USE(…)</c>,
            /// numbered as the machine numbers them).
            /// </summary>
            internal enum UseCategory : byte
            {
            {{string.Join("\n", categoryLines)}}
            }

            internal static class UseCharacters
            {
                private const int BlockBits = {{BlockBits}};
                private const int Limit = 0x{{limit:X}};

                /// <summary>The category HarfBuzz gives <paramref name="u"/> (its <c>hb_use_get_category</c>).</summary>
                public static UseCategory CategoryOf(int u) =>
                    (uint)u < Limit ? (UseCategory)Blocks[(BlockIndex[u >> BlockBits] << BlockBits) + (u & ((1 << BlockBits) - 1))] : UseCategory.O;

                /// <summary>The block of <see cref="Blocks"/> each run of 2^<see cref="BlockBits"/> code points takes.</summary>
                private static ReadOnlySpan<byte> BlockIndex =>
                [
            {{Sources.Rows(index, 32, v => v.ToString(CultureInfo.InvariantCulture))}}
                ];

                /// <summary>The category of each code point of each distinct block.</summary>
                private static ReadOnlySpan<byte> Blocks =>
                [
            {{Sources.Rows([.. blocks.SelectMany(b => b)], 32, v => v.ToString(CultureInfo.InvariantCulture))}}
                ];
            }

            """;
        Sources.Write(Output, text);
        return $"{Output}: {blocks.Count} blocks of {Size}, {limit} code points indexed";
    }

    [GeneratedRegex(@"#define use_syllable_machine_ex_(\w+) (\d+)u")]
    private static partial Regex CategoryExport();
}
