"""Generates CharacterData.g.cs, the Unicode character properties the text engine needs, from the UCD.

Run from the repository root with the path of an unpacked UCD.zip of the version named below:

    python3 -I src/Cis.Text/Unicode/make_character_data.py /path/to/ucd

Every code point gets one packed 64-bit record of its enumerated and binary properties (general category, bidi
class, grapheme and line break classes, East Asian width, script, joining type, combining class, emoji properties
and a few flags), plus the word break class. Records are deduplicated and found through a two-stage index. Mappings that only a few code points
have (paired brackets, mirrored glyphs, canonical decompositions and compositions, script extensions) are sorted
tables searched by binary search.

Values a file leaves unlisted take the defaults from its @missing lines, applied in file order (later lines override
earlier ones for their range) before the listed values, as the UCD specifies.
"""

import os
import re
import sys

VERSION = "18.0.0"
MAX = 0x110000
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "CharacterData.g.cs")

# Record layout: (name, bit offset, bit count). Kept in one place so the C# accessors are generated from it.
FIELDS = [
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
]
FLAGS = [
    ("IsExtendedPictographic", 46),
    ("IsDefaultIgnorable", 47),
    ("IsEmoji", 48),
    ("IsEmojiPresentation", 49),
    ("IsEmojiModifier", 50),
    ("IsEmojiModifierBase", 51),
    ("IsBidiMirrored", 52),
    ("HasScriptExtensions", 53),
    ("HasDecomposition", 54),
]


def read(ucd, name):
    with open(os.path.join(ucd, name), encoding="utf-8") as f:
        return f.read().splitlines()


def code_range(text):
    text = text.strip()
    if ".." in text:
        a, b = text.split("..")
        return int(a, 16), int(b, 16)
    return int(text, 16), int(text, 16)


def property_values(ucd):
    """Short name and long name of each value of each property, in file order: {property: [(short, long)]}."""
    values = {}
    for line in read(ucd, "PropertyValueAliases.txt"):
        line = line.split("#")[0].strip()
        if not line:
            continue
        parts = [p.strip() for p in line.split(";")]
        values.setdefault(parts[0], []).append(tuple(parts[1:]))
    return values


def resolver(values):
    """Maps any alias of a value to its short name."""
    names = {}
    for short, *aliases in values:
        for alias in (short, *aliases):
            names[alias] = short
    return names


def assign(ucd, name, field, default, aliases=None, column=1):
    """Values per code point from a UCD file: defaults, @missing lines in order, then the listed values."""
    values = [default] * MAX
    data = []
    for line in read(ucd, name):
        missing = re.match(r"#\s*@missing:\s*([0-9A-F.]+)\s*;\s*([^;#]+?)\s*$", line)
        if missing:
            low, high = code_range(missing.group(1))
            value = missing.group(2).strip()
            value = aliases[value] if aliases else value
            values[low:high + 1] = [value] * (high - low + 1)
            continue
        line = line.split("#")[0].strip()
        if not line:
            continue
        parts = [p.strip() for p in line.split(";")]
        if field is not None and parts[1] != field:
            continue
        data.append((code_range(parts[0]), parts[column]))
    assert data, f"{name} lists no {field or 'values'}"
    for (low, high), value in data:
        value = aliases[value] if aliases else value
        values[low:high + 1] = [value] * (high - low + 1)
    return values


def binary(ucd, name, field):
    flags = [False] * MAX
    for line in read(ucd, name):
        line = line.split("#")[0].strip()
        if not line:
            continue
        parts = [p.strip() for p in line.split(";")]
        if parts[1] != field:
            continue
        low, high = code_range(parts[0])
        flags[low:high + 1] = [True] * (high - low + 1)
    assert any(flags), f"{name} lists no {field}"
    return flags


def pascal(name):
    return "".join(part[:1].upper() + part[1:] for part in re.split(r"[_ ]", name) if part)


def main():
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    ucd = sys.argv[1]
    readme = "\n".join(read(ucd, "ReadMe.txt"))
    if f"version {VERSION}" not in readme:
        print(f"{ucd} is not the UCD {VERSION}")
        return 1

    pva = property_values(ucd)
    pairs = {prop: [(v[0], v[1]) for v in values] for prop, values in pva.items() if prop != "ccc"}
    gc_values = [v for v in pairs["gc"] if "#" not in v[1] and v[0] not in ("C", "L", "LC", "M", "N", "P", "S", "Z")]
    bc_values = pairs["bc"]
    gcb_values = [v for v in pairs["GCB"] if v[0] not in ("EB", "EBG", "EM", "GAZ")]  # obsolete since Unicode 11
    wb_values = [v for v in pairs["WB"] if v[0] not in ("EB", "EBG", "EM", "GAZ")]  # obsolete since Unicode 11
    incb_values = pairs["InCB"]
    lb_values = pairs["lb"]
    ea_values = pairs["ea"]
    sc_values = pairs["sc"]
    jt_values = pairs["jt"]
    bpt_values = pairs["bpt"]

    gc = assign(ucd, "extracted/DerivedGeneralCategory.txt", None, "Cn", resolver(gc_values))
    bc = assign(ucd, "extracted/DerivedBidiClass.txt", None, "L", resolver(bc_values))
    gcb = assign(ucd, "auxiliary/GraphemeBreakProperty.txt", None, "XX", resolver(gcb_values))
    wb = assign(ucd, "auxiliary/WordBreakProperty.txt", None, "XX", resolver(wb_values))
    incb = assign(ucd, "DerivedCoreProperties.txt", "InCB", "None", resolver(incb_values), column=2)
    lb = assign(ucd, "LineBreak.txt", None, "XX", resolver(lb_values))
    ea = assign(ucd, "EastAsianWidth.txt", None, "N", resolver(ea_values))
    sc = assign(ucd, "Scripts.txt", None, "Zzzz", resolver(sc_values))
    jt = assign(ucd, "extracted/DerivedJoiningType.txt", None, "U", resolver(jt_values))
    # Combining classes are numbers; their aliases (ccc; 0; NR; Not_Reordered) name some of them.
    ccc_names = {}
    for number, *names in pva["ccc"]:
        for n in (number, *names):
            ccc_names[n] = number
    ccc = [int(v) for v in assign(ucd, "extracted/DerivedCombiningClass.txt", None, "0", ccc_names)]
    ext_pict = binary(ucd, "emoji/emoji-data.txt", "Extended_Pictographic")
    emoji = binary(ucd, "emoji/emoji-data.txt", "Emoji")
    emoji_presentation = binary(ucd, "emoji/emoji-data.txt", "Emoji_Presentation")
    emoji_modifier = binary(ucd, "emoji/emoji-data.txt", "Emoji_Modifier")
    emoji_modifier_base = binary(ucd, "emoji/emoji-data.txt", "Emoji_Modifier_Base")
    default_ignorable = binary(ucd, "DerivedCoreProperties.txt", "Default_Ignorable_Code_Point")
    mirrored = binary(ucd, "extracted/DerivedBinaryProperties.txt", "Bidi_Mirrored")
    composition_exclusion = binary(ucd, "DerivedNormalizationProps.txt", "Full_Composition_Exclusion")

    # Paired brackets and mirrored glyphs.
    bpt = ["n"] * MAX
    brackets = []
    for line in read(ucd, "BidiBrackets.txt"):
        line = line.split("#")[0].strip()
        if not line:
            continue
        cp, pair, kind = [p.strip() for p in line.split(";")]
        bpt[int(cp, 16)] = kind
        brackets.append((int(cp, 16), int(pair, 16)))
    mirrors = []
    for line in read(ucd, "BidiMirroring.txt"):
        line = line.split("#")[0].strip()
        if not line:
            continue
        cp, pair = [int(p.strip(), 16) for p in line.split(";")]
        mirrors.append((cp, pair))

    # Canonical decompositions (one or two code points) and the primary composites they recompose to.
    decompositions = []
    for line in read(ucd, "UnicodeData.txt"):
        parts = line.split(";")
        mapping = parts[5]
        if not mapping or mapping.startswith("<"):
            continue
        cp = int(parts[0], 16)
        target = [int(x, 16) for x in mapping.split()]
        assert len(target) in (1, 2), parts[0]
        decompositions.append((cp, target[0], target[1] if len(target) == 2 else 0))
    compositions = sorted(((first << 21) | second, cp) for cp, first, second in decompositions
                          if second != 0 and not composition_exclusion[cp])
    decomposed = set(cp for cp, _, _ in decompositions)

    # Script extensions: sets of scripts, as indices into the script value list.
    script_index = {short: i for i, (short, _) in enumerate(sc_values)}
    extension_sets = []
    extensions = []
    for line in read(ucd, "ScriptExtensions.txt"):
        line = line.split("#")[0].strip()
        if not line:
            continue
        cps, names = [p.strip() for p in line.split(";")]
        members = tuple(sorted(script_index[n] for n in names.split()))
        if members not in extension_sets:
            extension_sets.append(members)
        low, high = code_range(cps)
        extensions.append((low, high, extension_sets.index(members)))
    extensions.sort()
    has_extensions = [False] * MAX
    for low, high, _ in extensions:
        has_extensions[low:high + 1] = [True] * (high - low + 1)

    index = {
        "GeneralCategory": {s: i for i, (s, _) in enumerate(gc_values)},
        "BidiClass": {s: i for i, (s, _) in enumerate(bc_values)},
        "GraphemeClusterBreak": {s: i for i, (s, _) in enumerate(gcb_values)},
        "IndicConjunctBreak": {s: i for i, (s, _) in enumerate(incb_values)},
        "LineBreakClass": {s: i for i, (s, _) in enumerate(lb_values)},
        "EastAsianWidth": {s: i for i, (s, _) in enumerate(ea_values)},
        "Script": script_index,
        "JoiningType": {s: i for i, (s, _) in enumerate(jt_values)},
        "BidiPairedBracketType": {s: i for i, (s, _) in enumerate(bpt_values)},
        "WordBreak": {s: i for i, (s, _) in enumerate(wb_values)},
    }
    for name, offset, bits in FIELDS:
        if name in index:
            assert len(index[name]) <= (1 << bits), name

    columns = {
        "GeneralCategory": gc, "BidiClass": bc, "GraphemeClusterBreak": gcb, "IndicConjunctBreak": incb,
        "LineBreakClass": lb, "EastAsianWidth": ea, "Script": sc, "JoiningType": jt, "BidiPairedBracketType": bpt,
        "WordBreak": wb,
    }
    flags = {
        "IsExtendedPictographic": ext_pict, "IsDefaultIgnorable": default_ignorable, "IsEmoji": emoji,
        "IsEmojiPresentation": emoji_presentation, "IsEmojiModifier": emoji_modifier,
        "IsEmojiModifierBase": emoji_modifier_base, "IsBidiMirrored": mirrored, "HasScriptExtensions": has_extensions,
    }
    records = []
    record_index = {}
    per_cp = [0] * MAX
    for cp in range(MAX):
        r = 0
        for name, offset, bits in FIELDS:
            value = ccc[cp] if name == "CombiningClass" else index[name][columns[name][cp]]
            r |= value << offset
        for name, bit in FLAGS:
            on = (cp in decomposed) if name == "HasDecomposition" else flags[name][cp]
            if on:
                r |= 1 << bit
        if r not in record_index:
            record_index[r] = len(records)
            records.append(r)
        per_cp[cp] = record_index[r]
    assert len(records) < 65536

    # Pick the block size with the smallest index.
    best = None
    for shift in range(4, 10):
        size = 1 << shift
        blocks = {}
        stage1 = []
        stage2 = []
        for start in range(0, MAX, size):
            block = tuple(per_cp[start:start + size])
            if block not in blocks:
                blocks[block] = len(stage2) // size
                stage2.extend(block)
            stage1.append(blocks[block])
        total = 2 * len(stage1) + 2 * len(stage2)
        if best is None or total < best[0]:
            best = (total, shift, stage1, stage2)
    _, shift, stage1, stage2 = best
    assert max(stage1) < 65536

    write(shift, stage1, stage2, records, gc_values, bc_values, gcb_values, incb_values, lb_values, ea_values,
          sc_values, jt_values, bpt_values, wb_values, sorted(brackets), sorted(mirrors), sorted(decompositions), compositions,
          extensions, extension_sets)
    print(f"{len(records)} records, block size {1 << shift}, {len(stage1)} + {len(stage2)} index entries, "
          f"{os.path.getsize(OUTPUT)} bytes of source")
    return 0


def numbers(values, per_line=24):
    lines = []
    for i in range(0, len(values), per_line):
        lines.append("        " + ", ".join(str(v) for v in values[i:i + per_line]) + ",")
    return "\n".join(lines)


def enum(name, summary, values, member=lambda s, l: s):
    out = [f"/// <summary>{summary}</summary>", f"internal enum {name} : byte", "{"]
    for i, (short, long) in enumerate(values):
        out.append(f"    /// <summary>{long.replace('_', ' ')} ({short}).</summary>")
        out.append(f"    {member(short, long)} = {i},")
    out.append("}")
    return "\n".join(out)


def write(shift, stage1, stage2, records, gc, bc, gcb, incb, lb, ea, sc, jt, bpt, wb, brackets, mirrors, decompositions,
          compositions, extensions, extension_sets):
    accessors = []
    for name, offset, bits in FIELDS:
        type_name = "byte" if name == "CombiningClass" else name
        accessors.append(f"    public {type_name} {name} => ({type_name})((_record >> {offset}) & 0x{(1 << bits) - 1:X});")
        accessors.append("")
    for name, bit in FLAGS:
        accessors.append(f"    public bool {name} => (_record & (1UL << {bit})) != 0;")
        accessors.append("")

    script_codes = ", ".join(f'"{s}"' for s, _ in sc)
    extension_members = [m for members in extension_sets for m in members]
    extension_starts = [0]
    for members in extension_sets:
        extension_starts.append(extension_starts[-1] + len(members))

    text = f"""// <auto-generated>
// Generated by make_character_data.py from the Unicode Character Database {VERSION}. Do not edit.
// Unicode data: Copyright © 1991-2026 Unicode, Inc. Distributed under the Unicode License v3 (see UNICODE-LICENSE).
// </auto-generated>

namespace Cis.Text;

{enum("GeneralCategory", "The Unicode General_Category of a code point.", gc, lambda s, l: pascal(l))}

{enum("BidiClass", "The Unicode Bidi_Class of a code point, by the short names UAX #9 uses.", bc)}

{enum("GraphemeClusterBreak", "The Unicode Grapheme_Cluster_Break of a code point (UAX #29).", gcb, lambda s, l: pascal(l))}

{enum("IndicConjunctBreak", "The Unicode Indic_Conjunct_Break of a code point (UAX #29).", incb, lambda s, l: pascal(l))}

{enum("WordBreak", "The Unicode Word_Break of a code point (UAX #29).", wb, lambda s, l: pascal(l))}

{enum("LineBreakClass", "The Unicode Line_Break class of a code point, by the short names UAX #14 uses.", lb)}

{enum("EastAsianWidth", "The Unicode East_Asian_Width of a code point.", ea, lambda s, l: pascal(l))}

{enum("Script", "The Unicode Script of a code point (ISO 15924 codes in <see cref=\"CharacterData.ScriptCode\"/>).", sc, lambda s, l: pascal(l))}

{enum("JoiningType", "The Unicode Joining_Type of a code point.", jt, lambda s, l: pascal(l))}

{enum("BidiPairedBracketType", "The Unicode Bidi_Paired_Bracket_Type of a code point.", bpt, lambda s, l: pascal(l))}

/// <summary>The properties of one code point, read from a packed record.</summary>
internal readonly struct CharacterProperties(ulong record)
{{
    private readonly ulong _record = record;

{chr(10).join(accessors).rstrip()}
}}

internal static partial class CharacterData
{{
    /// <summary>The version of the Unicode Character Database the tables come from.</summary>
    public const string UnicodeVersion = "{VERSION}";

    private const int BlockShift = {shift};

    /// <summary>For each block of code points, where its record indices start in <see cref="BlockRecords"/> (in blocks).</summary>
    private static ReadOnlySpan<ushort> Blocks =>
    [
{numbers(stage1)}
    ];

    /// <summary>Record indices, block after block.</summary>
    private static ReadOnlySpan<ushort> BlockRecords =>
    [
{numbers(stage2)}
    ];

    private static ReadOnlySpan<ulong> Records =>
    [
{numbers(records, 8)}
    ];

    /// <summary>ISO 15924 codes of the scripts, in the order of <see cref="Script"/>.</summary>
    private static readonly string[] s_scriptCodes = [{script_codes}];

    /// <summary>Code points with a paired bracket (sorted) and their pairs.</summary>
    private static ReadOnlySpan<int> BracketKeys => [{", ".join(str(a) for a, _ in brackets)}];

    private static ReadOnlySpan<int> BracketValues => [{", ".join(str(b) for _, b in brackets)}];

    /// <summary>Code points with a mirrored glyph (sorted) and their mirrors.</summary>
    private static ReadOnlySpan<int> MirrorKeys => [{", ".join(str(a) for a, _ in mirrors)}];

    private static ReadOnlySpan<int> MirrorValues => [{", ".join(str(b) for _, b in mirrors)}];

    /// <summary>Code points with a canonical decomposition (sorted), and its first and second code points (0: none).</summary>
    private static ReadOnlySpan<int> DecompositionKeys =>
    [
{numbers([d[0] for d in decompositions])}
    ];

    private static ReadOnlySpan<int> DecompositionFirst =>
    [
{numbers([d[1] for d in decompositions])}
    ];

    private static ReadOnlySpan<int> DecompositionSecond =>
    [
{numbers([d[2] for d in decompositions])}
    ];

    /// <summary>Pairs that compose canonically, as first &lt;&lt; 21 | second (sorted), and their primary composites.</summary>
    private static ReadOnlySpan<long> CompositionKeys =>
    [
{numbers([c[0] for c in compositions], 12)}
    ];

    private static ReadOnlySpan<int> CompositionValues =>
    [
{numbers([c[1] for c in compositions])}
    ];

    /// <summary>Ranges of code points with script extensions (sorted, disjoint): starts, ends and their sets.</summary>
    private static ReadOnlySpan<int> ExtensionStarts => [{", ".join(str(e[0]) for e in extensions)}];

    private static ReadOnlySpan<int> ExtensionEnds => [{", ".join(str(e[1]) for e in extensions)}];

    private static ReadOnlySpan<ushort> ExtensionSets => [{", ".join(str(e[2]) for e in extensions)}];

    /// <summary>Each set's members are <see cref="ExtensionMembers"/>[starts[i]..starts[i + 1]].</summary>
    private static ReadOnlySpan<ushort> ExtensionSetStarts => [{", ".join(str(s) for s in extension_starts)}];

    private static ReadOnlySpan<byte> ExtensionMembers => [{", ".join(str(m) for m in extension_members)}];
}}
"""
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


if __name__ == "__main__":
    sys.exit(main())
