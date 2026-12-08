using System.Globalization;
using System.Text.RegularExpressions;

namespace Cis.Generators;

/// <summary>
/// Generates <c>src/Cis.Text/Unicode/CharacterData.g.cs</c>, the Unicode character properties the text engine needs,
/// from the UCD.
/// </summary>
/// <remarks>
/// Every code point gets one packed 64-bit record of its enumerated and binary properties (general category, bidi
/// class, grapheme and line break classes, East Asian width, script, joining type, combining class, emoji properties
/// and a few flags), plus the word break class. Records are deduplicated and found through a two-stage index. Mappings
/// that only a few code points have (paired brackets, mirrored glyphs, canonical decompositions and compositions, script
/// extensions) are sorted tables searched by binary search.
/// <para>
/// Values a file leaves unlisted take the defaults from its @missing lines, applied in file order (later lines override
/// earlier ones for their range) before the listed values, as the UCD specifies.
/// </para>
/// </remarks>
internal static partial class CharacterData
{
    private const string Output = "src/Cis.Text/Unicode/CharacterData.g.cs";
    private const int Max = 0x110000;

    /// <summary>Record layout: name, bit offset, bit count. Kept in one place so the C# accessors are generated from it.</summary>
    private static readonly (string Name, int Offset, int Bits)[] s_fields =
    [
        ("GeneralCategory", 0, 5),
        ("BidiClass", 5, 5),
        ("GraphemeClusterBreak", 10, 4),
        ("IndicConjunctBreak", 14, 2),
        ("LineBreakClass", 16, 6),
        ("EastAsianWidth", 22, 3),
        ("Script", 25, 8),
        ("JoiningType", 33, 3),
        ("BidiPairedBracketType", 36, 2),
        ("CombiningClass", 38, 8),
        ("WordBreak", 55, 5),
    ];

    private static readonly (string Name, int Bit)[] s_flags =
    [
        ("IsExtendedPictographic", 46),
        ("IsDefaultIgnorable", 47),
        ("IsEmoji", 48),
        ("IsEmojiPresentation", 49),
        ("IsEmojiModifier", 50),
        ("IsEmojiModifierBase", 51),
        ("IsBidiMirrored", 52),
        ("HasScriptExtensions", 53),
        ("HasDecomposition", 54),
    ];

    /// <summary>A value of a property: its short name and its long name.</summary>
    private readonly record struct Value(string Short, string Long);

    /// <summary>The values of each property, in file order, with all their aliases.</summary>
    private static Dictionary<string, List<string[]>> PropertyValues(string ucd)
    {
        var values = new Dictionary<string, List<string[]>>();
        foreach (var line in Sources.UcdLines(ucd, "PropertyValueAliases.txt"))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            if (!values.TryGetValue(parts[0], out var list)) values[parts[0]] = list = [];
            list.Add(parts[1..]);
        }
        return values;
    }

    /// <summary>Maps any alias of a value to its short name.</summary>
    private static Dictionary<string, string> Resolver(IEnumerable<Value> values)
    {
        var names = new Dictionary<string, string>();
        foreach (var (shortName, longName) in values)
        {
            names[shortName] = shortName;
            names[longName] = shortName;
        }
        return names;
    }

    /// <summary>Values per code point from a UCD file: the default, @missing lines in order, then the listed values.</summary>
    private static string[] Assign(string ucd, string name, string? field, string @default, Dictionary<string, string> aliases, int column = 1)
    {
        var values = new string[Max];
        Array.Fill(values, @default);
        var data = new List<(int First, int Last, string Value)>();
        string Resolve(string value) => aliases.Count > 0 ? aliases[value] : value;
        foreach (var line in Sources.UcdLines(ucd, name))
        {
            var missing = Missing().Match(line);
            if (missing.Success)
            {
                var (low, high) = Sources.CodeRange(missing.Groups[1].Value);
                Array.Fill(values, Resolve(missing.Groups[2].Value.Trim()), low, high - low + 1);
                continue;
            }
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            if (field is not null && parts[1] != field) continue;
            var (first, last) = Sources.CodeRange(parts[0]);
            data.Add((first, last, parts[column]));
        }
        if (data.Count == 0) throw new GeneratorException($"{name} lists no {field ?? "values"}");
        foreach (var (low, high, value) in data) Array.Fill(values, Resolve(value), low, high - low + 1);
        return values;
    }

    private static bool[] Binary(string ucd, string name, string field)
    {
        var flags = new bool[Max];
        foreach (var line in Sources.UcdLines(ucd, name))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            if (parts[1] != field) continue;
            var (low, high) = Sources.CodeRange(parts[0]);
            Array.Fill(flags, true, low, high - low + 1);
        }
        if (!flags.Contains(true)) throw new GeneratorException($"{name} lists no {field}");
        return flags;
    }

    private static string Pascal(string name) =>
        string.Concat(name.Split('_', ' ').Where(part => part.Length > 0).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

    public static string Run(string[] args)
    {
        if (args.Length != 1) throw GeneratorException.Usage();
        var ucd = args[0];
        if (!string.Join("\n", Sources.UcdLines(ucd, "ReadMe.txt")).Contains($"version {Sources.UcdVersion}", StringComparison.Ordinal))
            throw new GeneratorException($"{ucd} is not the UCD {Sources.UcdVersion}");

        var pva = PropertyValues(ucd);
        List<Value> Pairs(string property) => [.. pva[property].Select(v => new Value(v[0], v[1]))];
        string[] obsolete = ["EB", "EBG", "EM", "GAZ"]; // obsolete since Unicode 11
        List<Value> gcValues = [.. Pairs("gc").Where(v => !v.Long.Contains('#', StringComparison.Ordinal) && v.Short is not ("C" or "L" or "LC" or "M" or "N" or "P" or "S" or "Z"))];
        var bcValues = Pairs("bc");
        List<Value> gcbValues = [.. Pairs("GCB").Where(v => !obsolete.Contains(v.Short))];
        List<Value> wbValues = [.. Pairs("WB").Where(v => !obsolete.Contains(v.Short))];
        var incbValues = Pairs("InCB");
        var lbValues = Pairs("lb");
        var eaValues = Pairs("ea");
        var scValues = Pairs("sc");
        var jtValues = Pairs("jt");
        var bptValues = Pairs("bpt");

        var gc = Assign(ucd, "extracted/DerivedGeneralCategory.txt", null, "Cn", Resolver(gcValues));
        var bc = Assign(ucd, "extracted/DerivedBidiClass.txt", null, "L", Resolver(bcValues));
        var gcb = Assign(ucd, "auxiliary/GraphemeBreakProperty.txt", null, "XX", Resolver(gcbValues));
        var wb = Assign(ucd, "auxiliary/WordBreakProperty.txt", null, "XX", Resolver(wbValues));
        var incb = Assign(ucd, "DerivedCoreProperties.txt", "InCB", "None", Resolver(incbValues), column: 2);
        var lb = Assign(ucd, "LineBreak.txt", null, "XX", Resolver(lbValues));
        var ea = Assign(ucd, "EastAsianWidth.txt", null, "N", Resolver(eaValues));
        var sc = Assign(ucd, "Scripts.txt", null, "Zzzz", Resolver(scValues));
        var jt = Assign(ucd, "extracted/DerivedJoiningType.txt", null, "U", Resolver(jtValues));
        // Combining classes are numbers; their aliases (ccc; 0; NR; Not_Reordered) name some of them.
        var cccNames = new Dictionary<string, string>();
        foreach (var names in pva["ccc"])
        {
            foreach (var n in names) cccNames[n] = names[0];
        }
        int[] ccc = [.. Assign(ucd, "extracted/DerivedCombiningClass.txt", null, "0", cccNames).Select(Sources.Integer)];
        var extPict = Binary(ucd, "emoji/emoji-data.txt", "Extended_Pictographic");
        var emoji = Binary(ucd, "emoji/emoji-data.txt", "Emoji");
        var emojiPresentation = Binary(ucd, "emoji/emoji-data.txt", "Emoji_Presentation");
        var emojiModifier = Binary(ucd, "emoji/emoji-data.txt", "Emoji_Modifier");
        var emojiModifierBase = Binary(ucd, "emoji/emoji-data.txt", "Emoji_Modifier_Base");
        var defaultIgnorable = Binary(ucd, "DerivedCoreProperties.txt", "Default_Ignorable_Code_Point");
        var mirrored = Binary(ucd, "extracted/DerivedBinaryProperties.txt", "Bidi_Mirrored");
        var compositionExclusion = Binary(ucd, "DerivedNormalizationProps.txt", "Full_Composition_Exclusion");

        // Paired brackets and mirrored glyphs.
        var bpt = new string[Max];
        Array.Fill(bpt, "n");
        var brackets = new List<(int, int)>();
        foreach (var line in Sources.UcdLines(ucd, "BidiBrackets.txt"))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            if (parts.Length != 3) throw new GeneratorException("BidiBrackets.txt: " + line);
            bpt[Sources.Hex(parts[0])] = parts[2];
            brackets.Add((Sources.Hex(parts[0]), Sources.Hex(parts[1])));
        }
        var mirrors = new List<(int, int)>();
        foreach (var line in Sources.UcdLines(ucd, "BidiMirroring.txt"))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            if (parts.Length != 2) throw new GeneratorException("BidiMirroring.txt: " + line);
            mirrors.Add((Sources.Hex(parts[0]), Sources.Hex(parts[1])));
        }

        // Canonical decompositions (one or two code points) and the primary composites they recompose to.
        var decompositions = new List<(int Code, int First, int Second)>();
        foreach (var line in Sources.UcdLines(ucd, "UnicodeData.txt"))
        {
            var parts = line.Split(';');
            var mapping = parts[5];
            if (mapping.Length == 0 || mapping.StartsWith('<')) continue;
            int[] target = [.. mapping.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Sources.Hex)];
            if (target.Length is not (1 or 2)) throw new GeneratorException("a decomposition of three: " + parts[0]);
            decompositions.Add((Sources.Hex(parts[0]), target[0], target.Length == 2 ? target[1] : 0));
        }
        var compositions = decompositions
            .Where(d => d.Second != 0 && !compositionExclusion[d.Code])
            .Select(d => (Key: ((long)d.First << 21) | (long)d.Second, d.Code))
            .Order()
            .ToList();
        var decomposed = decompositions.Select(d => d.Code).ToHashSet();

        // Script extensions: sets of scripts, as indices into the script value list.
        var scriptIndex = scValues.Select((v, i) => (v.Short, i)).ToDictionary(p => p.Short, p => p.i);
        var extensionSets = new List<int[]>();
        var extensions = new List<(int Low, int High, int Set)>();
        foreach (var line in Sources.UcdLines(ucd, "ScriptExtensions.txt"))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            int[] members = [.. parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => scriptIndex[n]).Order()];
            var set = extensionSets.FindIndex(s => s.SequenceEqual(members));
            if (set < 0)
            {
                set = extensionSets.Count;
                extensionSets.Add(members);
            }
            var (low, high) = Sources.CodeRange(parts[0]);
            extensions.Add((low, high, set));
        }
        extensions.Sort();
        var hasExtensions = new bool[Max];
        foreach (var (low, high, _) in extensions) Array.Fill(hasExtensions, true, low, high - low + 1);

        static Dictionary<string, int> IndexOf(List<Value> values) => values.Select((v, i) => (v.Short, i)).ToDictionary(p => p.Short, p => p.i);
        var index = new Dictionary<string, Dictionary<string, int>>
        {
            ["GeneralCategory"] = IndexOf(gcValues),
            ["BidiClass"] = IndexOf(bcValues),
            ["GraphemeClusterBreak"] = IndexOf(gcbValues),
            ["IndicConjunctBreak"] = IndexOf(incbValues),
            ["LineBreakClass"] = IndexOf(lbValues),
            ["EastAsianWidth"] = IndexOf(eaValues),
            ["Script"] = scriptIndex,
            ["JoiningType"] = IndexOf(jtValues),
            ["BidiPairedBracketType"] = IndexOf(bptValues),
            ["WordBreak"] = IndexOf(wbValues),
        };
        foreach (var (name, _, bits) in s_fields)
        {
            if (index.TryGetValue(name, out var values) && values.Count > 1 << bits) throw new GeneratorException($"{name} has too many values");
        }

        var columns = new Dictionary<string, string[]>
        {
            ["GeneralCategory"] = gc,
            ["BidiClass"] = bc,
            ["GraphemeClusterBreak"] = gcb,
            ["IndicConjunctBreak"] = incb,
            ["LineBreakClass"] = lb,
            ["EastAsianWidth"] = ea,
            ["Script"] = sc,
            ["JoiningType"] = jt,
            ["BidiPairedBracketType"] = bpt,
            ["WordBreak"] = wb,
        };
        var flags = new Dictionary<string, bool[]>
        {
            ["IsExtendedPictographic"] = extPict,
            ["IsDefaultIgnorable"] = defaultIgnorable,
            ["IsEmoji"] = emoji,
            ["IsEmojiPresentation"] = emojiPresentation,
            ["IsEmojiModifier"] = emojiModifier,
            ["IsEmojiModifierBase"] = emojiModifierBase,
            ["IsBidiMirrored"] = mirrored,
            ["HasScriptExtensions"] = hasExtensions,
        };
        var records = new List<ulong>();
        var recordIndex = new Dictionary<ulong, int>();
        var perCodePoint = new int[Max];
        for (var cp = 0; cp < Max; cp++)
        {
            var r = 0UL;
            foreach (var (name, offset, _) in s_fields)
            {
                var value = name == "CombiningClass" ? ccc[cp] : index[name][columns[name][cp]];
                r |= (ulong)value << offset;
            }
            foreach (var (name, bit) in s_flags)
            {
                var on = name == "HasDecomposition" ? decomposed.Contains(cp) : flags[name][cp];
                if (on) r |= 1UL << bit;
            }
            if (!recordIndex.TryGetValue(r, out var number))
            {
                recordIndex[r] = number = records.Count;
                records.Add(r);
            }
            perCodePoint[cp] = number;
        }
        if (records.Count >= 65536) throw new GeneratorException("too many records");

        // Pick the block size with the smallest index.
        (int Total, int Shift, List<int> Stage1, List<int> Stage2)? best = null;
        for (var shift = 4; shift < 10; shift++)
        {
            var size = 1 << shift;
            var blocks = new Dictionary<string, int>();
            var stage1 = new List<int>();
            var stage2 = new List<int>();
            for (var start = 0; start < Max; start += size)
            {
                var block = perCodePoint.AsSpan(start, size).ToArray();
                var key = string.Join(",", block);
                if (!blocks.TryGetValue(key, out var number))
                {
                    blocks[key] = number = stage2.Count / size;
                    stage2.AddRange(block);
                }
                stage1.Add(number);
            }
            var total = (2 * stage1.Count) + (2 * stage2.Count);
            if (best is null || total < best.Value.Total) best = (total, shift, stage1, stage2);
        }
        var (_, bestShift, bestStage1, bestStage2) = best!.Value;
        if (bestStage1.Max() >= 65536) throw new GeneratorException("too many blocks");

        brackets.Sort();
        mirrors.Sort();
        decompositions.Sort();
        var output = Write(bestShift, bestStage1, bestStage2, records, gcValues, bcValues, gcbValues, incbValues, lbValues, eaValues,
            scValues, jtValues, bptValues, wbValues, brackets, mirrors, decompositions, compositions, extensions, extensionSets);
        Sources.Write(Output, output);
        return $"{Output}: {records.Count} records, block size {1 << bestShift}, {bestStage1.Count} + {bestStage2.Count} index entries, " +
            $"{System.Text.Encoding.UTF8.GetByteCount(output)} bytes of source";
    }

    private static string Numbers<T>(IReadOnlyList<T> values, int perLine = 24) => Sources.Rows(values, perLine, v => string.Format(CultureInfo.InvariantCulture, "{0}", v));

    private static string Inline<T>(IEnumerable<T> values) => string.Join(", ", values);

    private static string Enum(string name, string summary, List<Value> values, Func<Value, string>? member = null)
    {
        var lines = new List<string> { $"/// <summary>{summary}</summary>", $"internal enum {name} : byte", "{" };
        for (var i = 0; i < values.Count; i++)
        {
            lines.Add($"    /// <summary>{values[i].Long.Replace('_', ' ')} ({values[i].Short}).</summary>");
            lines.Add($"    {(member is null ? values[i].Short : member(values[i]))} = {i},");
        }
        lines.Add("}");
        return string.Join("\n", lines);
    }

    private static string Write(int shift, List<int> stage1, List<int> stage2, List<ulong> records, List<Value> gc, List<Value> bc, List<Value> gcb,
        List<Value> incb, List<Value> lb, List<Value> ea, List<Value> sc, List<Value> jt, List<Value> bpt, List<Value> wb, List<(int, int)> brackets,
        List<(int, int)> mirrors, List<(int Code, int First, int Second)> decompositions, List<(long Key, int Code)> compositions,
        List<(int Low, int High, int Set)> extensions, List<int[]> extensionSets)
    {
        var accessors = new List<string>();
        foreach (var (name, offset, bits) in s_fields)
        {
            var typeName = name == "CombiningClass" ? "byte" : name;
            accessors.Add($"    public {typeName} {name} => ({typeName})((_record >> {offset}) & 0x{(1L << bits) - 1:X});");
            accessors.Add("");
        }
        foreach (var (name, bit) in s_flags)
        {
            accessors.Add($"    public bool {name} => (_record & (1UL << {bit})) != 0;");
            accessors.Add("");
        }
        var scriptCodes = string.Join(", ", sc.Select(s => $"\"{s.Short}\""));
        var extensionStarts = new List<int> { 0 };
        foreach (var members in extensionSets) extensionStarts.Add(extensionStarts[^1] + members.Length);
        static string LongName(Value v) => Pascal(v.Long);

        return $$"""
            // <auto-generated>
            // Generated by Cis.Generators character-data from the Unicode Character Database {{Sources.UcdVersion}}. Do not edit.
            // Unicode data: Copyright © 1991-2026 Unicode, Inc. Distributed under the Unicode License v3 (see UNICODE-LICENSE).
            // </auto-generated>

            namespace Cis.Text;

            {{Enum("GeneralCategory", "The Unicode General_Category of a code point.", gc, LongName)}}

            {{Enum("BidiClass", "The Unicode Bidi_Class of a code point, by the short names UAX #9 uses.", bc)}}

            {{Enum("GraphemeClusterBreak", "The Unicode Grapheme_Cluster_Break of a code point (UAX #29).", gcb, LongName)}}

            {{Enum("IndicConjunctBreak", "The Unicode Indic_Conjunct_Break of a code point (UAX #29).", incb, LongName)}}

            {{Enum("WordBreak", "The Unicode Word_Break of a code point (UAX #29).", wb, LongName)}}

            {{Enum("LineBreakClass", "The Unicode Line_Break class of a code point, by the short names UAX #14 uses.", lb)}}

            {{Enum("EastAsianWidth", "The Unicode East_Asian_Width of a code point.", ea, LongName)}}

            {{Enum("Script", "The Unicode Script of a code point (ISO 15924 codes in <see cref=\"CharacterData.ScriptCode\"/>).", sc, LongName)}}

            {{Enum("JoiningType", "The Unicode Joining_Type of a code point.", jt, LongName)}}

            {{Enum("BidiPairedBracketType", "The Unicode Bidi_Paired_Bracket_Type of a code point.", bpt, LongName)}}

            /// <summary>The properties of one code point, read from a packed record.</summary>
            internal readonly struct CharacterProperties(ulong record)
            {
                private readonly ulong _record = record;

            {{string.Join("\n", accessors).TrimEnd()}}
            }

            internal static partial class CharacterData
            {
                /// <summary>The version of the Unicode Character Database the tables come from.</summary>
                public const string UnicodeVersion = "{{Sources.UcdVersion}}";

                private const int BlockShift = {{shift}};

                /// <summary>For each block of code points, where its record indices start in <see cref="BlockRecords"/> (in blocks).</summary>
                private static ReadOnlySpan<ushort> Blocks =>
                [
            {{Numbers(stage1)}}
                ];

                /// <summary>Record indices, block after block.</summary>
                private static ReadOnlySpan<ushort> BlockRecords =>
                [
            {{Numbers(stage2)}}
                ];

                private static ReadOnlySpan<ulong> Records =>
                [
            {{Numbers(records, 8)}}
                ];

                /// <summary>ISO 15924 codes of the scripts, in the order of <see cref="Script"/>.</summary>
                private static readonly string[] s_scriptCodes = [{{scriptCodes}}];

                /// <summary>Code points with a paired bracket (sorted) and their pairs.</summary>
                private static ReadOnlySpan<int> BracketKeys => [{{Inline(brackets.Select(b => b.Item1))}}];

                private static ReadOnlySpan<int> BracketValues => [{{Inline(brackets.Select(b => b.Item2))}}];

                /// <summary>Code points with a mirrored glyph (sorted) and their mirrors.</summary>
                private static ReadOnlySpan<int> MirrorKeys => [{{Inline(mirrors.Select(m => m.Item1))}}];

                private static ReadOnlySpan<int> MirrorValues => [{{Inline(mirrors.Select(m => m.Item2))}}];

                /// <summary>Code points with a canonical decomposition (sorted), and its first and second code points (0: none).</summary>
                private static ReadOnlySpan<int> DecompositionKeys =>
                [
            {{Numbers(decompositions.Select(d => d.Code).ToList())}}
                ];

                private static ReadOnlySpan<int> DecompositionFirst =>
                [
            {{Numbers(decompositions.Select(d => d.First).ToList())}}
                ];

                private static ReadOnlySpan<int> DecompositionSecond =>
                [
            {{Numbers(decompositions.Select(d => d.Second).ToList())}}
                ];

                /// <summary>Pairs that compose canonically, as first &lt;&lt; 21 | second (sorted), and their primary composites.</summary>
                private static ReadOnlySpan<long> CompositionKeys =>
                [
            {{Numbers(compositions.Select(c => c.Key).ToList(), 12)}}
                ];

                private static ReadOnlySpan<int> CompositionValues =>
                [
            {{Numbers(compositions.Select(c => c.Code).ToList())}}
                ];

                /// <summary>Ranges of code points with script extensions (sorted, disjoint): starts, ends and their sets.</summary>
                private static ReadOnlySpan<int> ExtensionStarts => [{{Inline(extensions.Select(e => e.Low))}}];

                private static ReadOnlySpan<int> ExtensionEnds => [{{Inline(extensions.Select(e => e.High))}}];

                private static ReadOnlySpan<ushort> ExtensionSets => [{{Inline(extensions.Select(e => e.Set))}}];

                /// <summary>Each set's members are <see cref="ExtensionMembers"/>[starts[i]..starts[i + 1]].</summary>
                private static ReadOnlySpan<ushort> ExtensionSetStarts => [{{Inline(extensionStarts)}}];

                private static ReadOnlySpan<byte> ExtensionMembers => [{{Inline(extensionSets.SelectMany(m => m))}}];
            }

            """;
    }

    [GeneratedRegex(@"\A#\s*@missing:\s*([0-9A-F.]+)\s*;\s*([^;#]+?)\s*$")]
    private static partial Regex Missing();
}
