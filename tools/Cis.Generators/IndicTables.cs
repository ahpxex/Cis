using System.Globalization;
using System.Text.RegularExpressions;

namespace Cis.Generators;

/// <summary>
/// Generates <c>src/Cis.Text/Shaping/IndicCharacters.g.cs</c>, the categories and positions the Indic, Khmer and
/// Myanmar shapers give characters.
/// </summary>
/// <remarks>
/// The data is what HarfBuzz's gen-indic-table.py makes of IndicSyllabicCategory.txt, IndicPositionalCategory.txt and
/// Blocks.txt, ported line for line below; the category numbers are those of the syllable machines
/// (hb-ot-shaper-*-machine.hh) and the positions those of hb-ot-shaper-indic.hh, read from the HarfBuzz source. To check
/// the port, compile HarfBuzz's own table, dump every code point and pass the dump as the third argument, which
/// compares instead of writing:
/// <code>
/// printf '#include "hb-ot-shaper-indic-table.cc"\n#include &lt;cstdio&gt;\nint main() { for (unsigned u = 0; u &lt; 0x110000; u++)
///   printf("%X %X\\n", u, hb_indic_get_categories(u)); }' &gt; dump.cc
/// clang++ -std=c++17 -I /path/to/harfbuzz/src dump.cc -o dump &amp;&amp; ./dump &gt; harfbuzz.txt
/// </code>
/// </remarks>
internal static partial class IndicTables
{
    private const string Output = "src/Cis.Text/Shaping/IndicCharacters.g.cs";
    private const int BlockBits = 6;

    // --- gen-indic-table.py, as HarfBuzz has it ---

    private static readonly int[] s_allowedSingles = [0x00A0, 0x25CC];

    private static readonly string[] s_allowedBlocks =
    [
        "Basic Latin", "Latin-1 Supplement", "Devanagari", "Bengali", "Gurmukhi", "Gujarati", "Oriya", "Tamil", "Telugu",
        "Kannada", "Malayalam", "Myanmar", "Khmer", "Vedic Extensions", "General Punctuation", "Superscripts and Subscripts",
        "Devanagari Extended", "Myanmar Extended-B", "Myanmar Extended-A", "Myanmar Extended-C",
    ];

    /// <summary>The categories of each machine, in the order gen-indic-table.py lists them.</summary>
    private static readonly (string Machine, string[] Names)[] s_categories =
    [
        ("indic", ["X", "C", "V", "N", "H", "ZWNJ", "ZWJ", "M", "SM", "A", "VD", "PLACEHOLDER", "DOTTEDCIRCLE", "RS", "MPst",
            "Repha", "Ra", "CM", "Symbol", "CS", "SMPst"]),
        ("khmer", ["VAbv", "VBlw", "VPre", "VPst", "Robatic", "Xgroup", "Ygroup"]),
        ("myanmar", ["VAbv", "VBlw", "VPre", "VPst", "IV", "As", "DB", "GB", "MH", "MR", "MW", "MY", "PT", "VS", "ML"]),
    ];

    private static readonly Dictionary<string, string> s_categoryMap = new()
    {
        ["Other"] = "X",
        ["Avagraha"] = "Symbol",
        ["Bindu"] = "SM",
        ["Brahmi_Joining_Number"] = "PLACEHOLDER", // Don't care.
        ["Cantillation_Mark"] = "A",
        ["Consonant"] = "C",
        ["Consonant_Dead"] = "C",
        ["Consonant_Final"] = "CM",
        ["Consonant_Head_Letter"] = "C",
        ["Consonant_Initial_Postfixed"] = "C", // TODO
        ["Consonant_Killer"] = "M", // U+17CD only.
        ["Consonant_Medial"] = "CM",
        ["Consonant_Placeholder"] = "PLACEHOLDER",
        ["Consonant_Preceding_Repha"] = "Repha",
        ["Consonant_Prefixed"] = "X", // Don't care.
        ["Consonant_Subjoined"] = "CM",
        ["Consonant_Succeeding_Repha"] = "CM",
        ["Consonant_With_Stacker"] = "CS",
        ["Gemination_Mark"] = "SM", // https://github.com/harfbuzz/harfbuzz/issues/552
        ["Invisible_Stacker"] = "H",
        ["Joiner"] = "ZWJ",
        ["Modifying_Letter"] = "X",
        ["Non_Joiner"] = "ZWNJ",
        ["Nukta"] = "N",
        ["Number"] = "PLACEHOLDER",
        ["Number_Joiner"] = "PLACEHOLDER", // Don't care.
        ["Pure_Killer"] = "M", // Is like a vowel matra.
        ["Register_Shifter"] = "RS",
        ["Syllable_Modifier"] = "SM",
        ["Tone_Letter"] = "X",
        ["Tone_Mark"] = "N",
        ["Virama"] = "H",
        ["Visarga"] = "SM",
        ["Vowel"] = "V",
        ["Vowel_Dependent"] = "M",
        ["Vowel_Independent"] = "V",
    };

    private static readonly Dictionary<string, string> s_positionMap = new()
    {
        ["Not_Applicable"] = "END",
        ["Left"] = "PRE_C",
        ["Top"] = "ABOVE_C",
        ["Bottom"] = "BELOW_C",
        ["Right"] = "POST_C",
        // These should resolve to the position of the last part of the split sequence.
        ["Bottom_And_Right"] = "POST_C",
        ["Left_And_Right"] = "POST_C",
        ["Top_And_Bottom"] = "BELOW_C",
        ["Top_And_Bottom_And_Left"] = "BELOW_C",
        ["Top_And_Bottom_And_Right"] = "POST_C",
        ["Top_And_Left"] = "ABOVE_C",
        ["Top_And_Left_And_Right"] = "POST_C",
        ["Top_And_Right"] = "POST_C",
        ["Overstruck"] = "AFTER_MAIN",
        ["Visual_order_left"] = "PRE_M",
    };

    private static readonly Dictionary<int, string> s_categoryOverrides = CategoryOverrides();

    private static readonly Dictionary<int, string> s_positionOverrides = new()
    {
        [0x0A51] = "BELOW_C", // https://github.com/harfbuzz/harfbuzz/issues/524
        [0x0B01] = "BEFORE_SUB", // Oriya Bindu is BeforeSub in the spec.
    };

    private static Dictionary<int, string> CategoryOverrides()
    {
        var overrides = new Dictionary<int, string>();
        void Set(string category, params int[] characters)
        {
            foreach (var u in characters) overrides[u] = category;
        }
        static int[] Range(int first, int end) => [.. Enumerable.Range(first, end - first)];

        // The variation selectors. They only appear in the Myanmar grammar but are not Myanmar-specific.
        Set("VS", Range(0xFE00, 0xFE10));
        // These appear in the OT Myanmar spec, but are not Myanmar-specific.
        Set("PLACEHOLDER", 0x2015, 0x2022, 0x25FB, 0x25FC, 0x25FD, 0x25FE);

        // Indic
        Set("Ra", 0x0930); // Devanagari
        Set("Ra", 0x09B0); // Bengali
        Set("Ra", 0x09F0); // Bengali
        Set("Ra", 0x0A30); // Gurmukhi: no reph
        Set("Ra", 0x0AB0); // Gujarati
        Set("Ra", 0x0B30); // Oriya
        Set("Ra", 0x0BB0); // Tamil: no reph
        Set("Ra", 0x0C30); // Telugu: reph formed only with ZWJ
        Set("Ra", 0x0CB0); // Kannada
        Set("Ra", 0x0D30); // Malayalam: no reph, logical repha
        // The following act more like the bindus.
        Set("SM", 0x0953, 0x0954);
        // U+0A40 GURMUKHI VOWEL SIGN II may be preceded by U+0A02 GURMUKHI SIGN BINDI.
        Set("MPst", 0x0A40);
        // The following act like consonants.
        Set("C", 0x0A72, 0x0A73);
        // TODO: The following should only be allowed after a visarga. For now, just treat them like regular tone marks.
        Set("A", Range(0x1CE2, 0x1CE9));
        // TODO: The following should only be allowed after some of the nasalization marks, maybe only for
        // U+1CE9..U+1CF1. For now, just treat them like tone marks.
        Set("A", 0x1CED);
        // The following take marks in standalone clusters, similar to avagraha.
        Set("Symbol", 0xA8F2, 0xA8F3, 0xA8F4, 0xA8F5, 0xA8F6, 0xA8F7, 0x1CE9, 0x1CEA, 0x1CEB, 0x1CEC, 0x1CEE, 0x1CEF, 0x1CF0, 0x1CF1);
        Set("M", 0x0A51); // https://github.com/harfbuzz/harfbuzz/issues/524
        // According to ScriptExtensions.txt, these Grantha marks may also be used in Tamil, so the Indic shaper needs to
        // know their categories.
        Set("SM", 0x11301, 0x11302, 0x11303);
        Set("N", 0x1133B, 0x1133C);
        Set("N", 0x0AFB); // https://github.com/harfbuzz/harfbuzz/issues/552
        Set("N", 0x0B55); // https://github.com/harfbuzz/harfbuzz/issues/2849
        Set("PLACEHOLDER", 0x09FC); // https://github.com/harfbuzz/harfbuzz/pull/1613
        Set("PLACEHOLDER", 0x0C80); // https://github.com/harfbuzz/harfbuzz/pull/623
        Set("PLACEHOLDER", 0x0D04); // https://github.com/harfbuzz/harfbuzz/pull/3511
        Set("DOTTEDCIRCLE", 0x25CC);

        // Khmer
        Set("Ra", 0x179A);
        Set("Robatic", 0x17CC, 0x17C9, 0x17CA);
        Set("Xgroup", 0x17C6, 0x17CB, 0x17CD, 0x17CE, 0x17CF, 0x17D0, 0x17D1);
        Set("Ygroup", 0x17C7, 0x17C8, 0x17DD);
        Set("Ygroup", 0x17D3); // Just guessing. Uniscribe doesn't categorize it.
        Set("PLACEHOLDER", 0x17D9); // https://github.com/harfbuzz/harfbuzz/issues/2384

        // Myanmar (https://docs.microsoft.com/en-us/typography/script-development/myanmar#analyze)
        Set("C", 0x104E); // The spec says C, IndicSyllableCategory says Consonant_Placeholder
        Set("Ra", 0x1004, 0x101B, 0x105A);
        Set("A", 0x1032, 0x1036);
        Set("As", 0x103A);
        Set("MH", 0x103E);
        Set("ML", 0x1060);
        Set("MR", 0x103C);
        Set("MW", 0x103D, 0x1082);
        Set("MY", 0x103B, 0x105E, 0x105F);
        Set("PT", 0x1063, 0x1064, 0x1069, 0x106A, 0x106B, 0x106C, 0x106D, 0xAA7B);
        Set("SM", 0x1038, 0x1087, 0x1088, 0x1089, 0x108A, 0x108B, 0x108C, 0x108D, 0x108F, 0x109A, 0x109B, 0x109C);
        Set("PLACEHOLDER", 0x104A);
        return overrides;
    }

    private static string MatraPositionRight(int u, string block) => block switch
    {
        "Devanagari" => "AFTER_SUB",
        "Bengali" or "Gurmukhi" or "Gujarati" or "Oriya" or "Tamil" or "Malayalam" => "AFTER_POST",
        "Telugu" => u <= 0x0C42 ? "BEFORE_SUB" : "AFTER_SUB",
        "Kannada" => u is < 0x0CC3 or > 0x0CD6 ? "BEFORE_SUB" : "AFTER_SUB",
        _ => "AFTER_SUB",
    };

    // BENG and MLYM don't have top matras.
    private static string MatraPositionTop(string block) => block switch
    {
        "Devanagari" or "Gujarati" or "Tamil" => "AFTER_SUB",
        "Gurmukhi" => "AFTER_POST", // Deviate from spec
        "Oriya" => "AFTER_MAIN",
        "Telugu" or "Kannada" => "BEFORE_SUB",
        _ => "AFTER_SUB",
    };

    private static string MatraPositionBottom(string block) => block switch
    {
        "Devanagari" or "Bengali" or "Oriya" => "AFTER_SUB",
        "Gurmukhi" or "Gujarati" or "Tamil" or "Malayalam" => "AFTER_POST",
        "Telugu" or "Kannada" => "BEFORE_SUB",
        _ => "AFTER_SUB",
    };

    private static string MatraPosition(int u, string position, string block) => position switch
    {
        "PRE_C" => "PRE_M",
        "POST_C" => MatraPositionRight(u, block),
        "ABOVE_C" => MatraPositionTop(block),
        "BELOW_C" => MatraPositionBottom(block),
        _ => throw new GeneratorException($"U+{u:X4}: a matra at {position}"),
    };

    private static string PositionToCategory(string position) => position switch
    {
        "PRE_C" => "VPre",
        "ABOVE_C" => "VAbv",
        "BELOW_C" => "VBlw",
        "POST_C" => "VPst",
        _ => throw new GeneratorException($"no category for a vowel at {position}"),
    };

    private static Dictionary<int, string> ReadProperty(string ucd, string name)
    {
        var lines = Sources.UcdLines(ucd, name);
        Sources.CheckUcdHeader(name, lines[0].Trim());
        var data = new Dictionary<int, string>();
        foreach (var line in lines.Skip(1))
        {
            var fields = Sources.Fields(line.Split('#')[0]);
            if (fields.Length == 1) continue;
            var (first, last) = Sources.CodeRange(fields[0]);
            for (var u = first; u <= last; u++) data[u] = fields[1];
        }
        return data;
    }

    /// <summary>Each code point's category and position, as gen-indic-table.py computes them, and those of the rest.</summary>
    private static (Dictionary<int, (string Category, string Position)> Data, (string Category, string Position) Default) IndicData(string ucd)
    {
        Dictionary<int, string>[] unicodeData =
        [
            ReadProperty(ucd, "IndicSyllabicCategory.txt"),
            ReadProperty(ucd, "IndicPositionalCategory.txt"),
            ReadProperty(ucd, "Blocks.txt"),
        ];
        string[] defaults = ["Other", "Not_Applicable", "No_Block"];
        var combined = new Dictionary<int, string[]>();
        for (var i = 0; i < unicodeData.Length; i++)
        {
            foreach (var (u, v) in unicodeData[i])
            {
                if (i == 2 && !combined.ContainsKey(u)) continue;
                if (!combined.TryGetValue(u, out var values)) combined[u] = values = [.. defaults];
                values[i] = v;
            }
        }

        var data = new Dictionary<int, (string Category, string Position, string Block)>();
        foreach (var (u, (category, position, block)) in combined.Select(p => (p.Key, (p.Value[0], p.Value[1], p.Value[2]))))
        {
            if (!s_allowedSingles.Contains(u) && !s_allowedBlocks.Contains(block)) continue;
            var mapped = s_categoryMap[category];
            if (mapped == "SM" && position == "Not_Applicable") mapped = "SMPst";
            data[u] = (mapped, s_positionMap[position], block);
        }
        var mappedDefaults = (s_categoryMap[defaults[0]], s_positionMap[defaults[1]], defaults[2]);
        foreach (var (u, category) in s_categoryOverrides)
        {
            var (_, position, _) = data.GetValueOrDefault(u, mappedDefaults);
            data[u] = (category, position, unicodeData[2][u]);
        }

        foreach (var u in data.Keys.ToList())
        {
            var (category, position, block) = data[u];
            // Positions only for some categories.
            if (category is not ("CM" or "SM" or "RS" or "H" or "M" or "MPst")) position = "END";
            // Keep in sync with CONSONANT_FLAGS in the shaper.
            if (category is "C" or "CS" or "Ra" or "CM" or "V" or "PLACEHOLDER" or "DOTTEDCIRCLE")
            {
                position = "BASE_C";
            }
            else if (category is "M" or "MPst")
            {
                if (block.StartsWith("Khmer", StringComparison.Ordinal) || block.StartsWith("Myanmar", StringComparison.Ordinal))
                    category = PositionToCategory(position);
                else
                    position = MatraPosition(u, position, block);
            }
            else if (category is "SM" or "SMPst" or "VD" or "A" or "Symbol")
            {
                position = "SMVD";
            }
            data[u] = (category, position, block);
        }
        foreach (var (u, position) in s_positionOverrides)
        {
            var (category, _, _) = data.GetValueOrDefault(u, mappedDefaults);
            data[u] = (category, position, unicodeData[2][u]);
        }
        return (data.ToDictionary(p => p.Key, p => (p.Value.Category, p.Value.Position)), (mappedDefaults.Item1, mappedDefaults.Item2));
    }

    // --- The numbers HarfBuzz gives the categories and positions ---

    /// <summary>Each category's number from the exports of the machines that use it, names in first-listed order.</summary>
    private static List<(string Name, int Number)> CategoryNumbers(string src)
    {
        var numbers = new List<(string Name, int Number)>();
        foreach (var (machine, names) in s_categories)
        {
            var text = Sources.HarfBuzzFile(src, $"hb-ot-shaper-{machine}-machine.hh");
            var exports = Regex.Matches(text, $@"#define {machine}_syllable_machine_ex_(\w+) (\d+)u")
                .ToDictionary(m => m.Groups[1].Value, m => Sources.Integer(m.Groups[2].Value));
            foreach (var name in names)
            {
                if (!exports.TryGetValue(name, out var number)) throw new GeneratorException($"{machine} has no category {name}");
                var known = numbers.FindIndex(n => n.Name == name);
                if (known < 0) numbers.Add((name, number));
                else if (numbers[known].Number != number)
                    throw new GeneratorException($"{name} is {number} in {machine} but {numbers[known].Number} before");
            }
        }
        return numbers;
    }

    private static List<(string Name, int Number)> PositionNumbers(string src) =>
        [.. PositionValue().Matches(Sources.HarfBuzzFile(src, "hb-ot-shaper-indic.hh")).Select(m => (m.Groups[1].Value, Sources.Integer(m.Groups[2].Value)))];

    // --- C# ---

    private static string CSharpName(string name) => name switch
    {
        "ZWNJ" => "Zwnj",
        "ZWJ" => "Zwj",
        "PLACEHOLDER" => "Placeholder",
        "DOTTEDCIRCLE" => "DottedCircle",
        _ => name,
    };

    private static string PositionName(string name) =>
        string.Concat(name.Split('_').Select(part => part is "C" or "M" ? part : char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant())).Replace("Smvd", "SmVd", StringComparison.Ordinal);

    public static string Run(string[] args)
    {
        if (args.Length is not (2 or 3)) throw GeneratorException.Usage();
        var src = args[0];
        Sources.CheckHarfBuzz(src);
        var (data, defaults) = IndicData(args[1]);
        var categories = CategoryNumbers(src);
        var positions = PositionNumbers(src);
        static int Number(List<(string Name, int Number)> numbers, string name)
        {
            var i = numbers.FindIndex(n => n.Name == name);
            return i >= 0 ? numbers[i].Number : throw new GeneratorException("no number for " + name);
        }
        var packed = data.ToDictionary(p => p.Key, p => Number(categories, p.Value.Category) | (Number(positions, p.Value.Position) << 8));
        var @default = Number(categories, defaults.Category) | (Number(positions, defaults.Position) << 8);

        if (args.Length == 3)
        {
            var expected = new Dictionary<int, int>();
            foreach (var line in File.ReadAllLines(args[2]))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                expected[Sources.Hex(parts[0])] = Sources.Hex(parts[1]);
            }
            var wrong = Enumerable.Range(0, 0x110000).Where(u => packed.GetValueOrDefault(u, @default) != expected.GetValueOrDefault(u, @default)).ToList();
            if (wrong.Count > 0) throw new GeneratorException($"{wrong.Count} code points differ from HarfBuzz's table, the first U+{wrong[0]:X4}");
            return "all code points match HarfBuzz's table";
        }

        // Two stages: each block of 2^BlockBits code points names one of the distinct blocks, whose bytes name values.
        var values = packed.Values.Append(@default).Distinct().Order().ToList();
        var valueIndex = values.Select((v, i) => (v, i)).ToDictionary(p => p.v, p => p.i);
        const int Size = 1 << BlockBits;
        var limit = ((packed.Keys.Max() / Size) + 1) * Size;
        var blocks = new List<int[]>();
        var blockIndex = new Dictionary<string, int>();
        var index = new List<int>();
        for (var start = 0; start < limit; start += Size)
        {
            int[] block = [.. Enumerable.Range(start, Size).Select(u => valueIndex[packed.GetValueOrDefault(u, @default)])];
            var key = string.Join(",", block);
            if (!blockIndex.TryGetValue(key, out var number))
            {
                blockIndex[key] = number = blocks.Count;
                blocks.Add(block);
            }
            index.Add(number);
        }
        if (blocks.Count > 256 || values.Count > 256) throw new GeneratorException("the table doesn't fit in bytes");

        var categoryLines = new List<string>();
        foreach (var group in categories.GroupBy(c => c.Number).OrderBy(g => g.Key))
        {
            var first = group.First().Name;
            categoryLines.Add($"    {CSharpName(first)} = {group.Key},");
            foreach (var (alias, _) in group.Skip(1)) categoryLines.Add($"    {CSharpName(alias)} = {CSharpName(first)},");
        }
        var positionLines = positions.OrderBy(p => p.Number).Select(p => $"    {PositionName(p.Name)} = {p.Number},");

        var text = $$"""
            // <auto-generated>
            // Generated by Cis.Generators indic-tables from the Unicode Character Database {{Sources.UcdVersion}} and HarfBuzz {{Sources.HarfBuzzVersion}}, as
            // HarfBuzz's gen-indic-table.py makes its table. Do not edit.
            // Unicode data: Copyright © 1991-2026 Unicode, Inc. Distributed under the Unicode License v3 (see ../Unicode/UNICODE-LICENSE).
            // HarfBuzz: see HARFBUZZ-LICENSE.
            // </auto-generated>

            namespace Cis.Text;

            /// <summary>
            /// The category of a character in the syllable machines of the Indic, Khmer and Myanmar shapers (HarfBuzz's
            /// <c>ot_category_t</c>, numbered as the machines number them). Some names are the same number under another
            /// shaper's name.
            /// </summary>
            internal enum IndicCategory : byte
            {
            {{string.Join("\n", categoryLines)}}
            }

            /// <summary>Where a character goes in an Indic syllable, from left to right (HarfBuzz's <c>ot_position_t</c>).</summary>
            internal enum IndicPosition : byte
            {
            {{string.Join("\n", positionLines)}}
            }

            internal static class IndicCharacters
            {
                private const int BlockBits = {{BlockBits}};
                private const int Limit = 0x{{limit:X}};
                private const ushort Default = 0x{{@default:X4}};

                /// <summary>The category (low byte) and position (high byte) HarfBuzz gives <paramref name="u"/> (its <c>hb_indic_get_categories</c>).</summary>
                public static ushort Get(int u) =>
                    (uint)u < Limit ? Values[Blocks[(BlockIndex[u >> BlockBits] << BlockBits) + (u & ((1 << BlockBits) - 1))]] : Default;

                public static IndicCategory CategoryOf(int u) => (IndicCategory)(Get(u) & 0xFF);

                /// <summary>The distinct values, category | position &lt;&lt; 8.</summary>
                private static ReadOnlySpan<ushort> Values =>
                [
            {{Sources.Rows(values, 12, v => $"0x{v:X4}")}}
                ];

                /// <summary>The block of <see cref="Blocks"/> each run of 2^<see cref="BlockBits"/> code points takes.</summary>
                private static ReadOnlySpan<byte> BlockIndex =>
                [
            {{Sources.Rows(index, 32, v => v.ToString(CultureInfo.InvariantCulture))}}
                ];

                /// <summary>The index in <see cref="Values"/> of each code point of each distinct block.</summary>
                private static ReadOnlySpan<byte> Blocks =>
                [
            {{Sources.Rows([.. blocks.SelectMany(b => b)], 32, v => v.ToString(CultureInfo.InvariantCulture))}}
                ];
            }

            """;
        Sources.Write(Output, text);
        return $"{Output}: {values.Count} values, {blocks.Count} blocks of {Size}, {limit} code points indexed";
    }

    [GeneratedRegex(@"POS_(\w+) = (\d+)")]
    private static partial Regex PositionValue();
}
