"""Generates IndicCharacters.g.cs, the categories and positions the Indic, Khmer and Myanmar shapers give characters.

Run from the repository root with the src directory of an unpacked HarfBuzz source and the path of an unpacked UCD.zip,
of the versions named below:

    python3 -I src/Cis.Text/Shaping/make_indic_tables.py /path/to/harfbuzz/src /path/to/ucd

The data is what HarfBuzz's gen-indic-table.py makes of IndicSyllabicCategory.txt, IndicPositionalCategory.txt and
Blocks.txt, ported line for line below; the category numbers are those of the syllable machines
(hb-ot-shaper-*-machine.hh) and the positions those of hb-ot-shaper-indic.hh, read from the HarfBuzz source. To check
the port, compile HarfBuzz's own table and compare every code point:

    printf '#include "hb-ot-shaper-indic-table.cc"\\n#include <cstdio>\\nint main() { for (unsigned u = 0; u < 0x110000; u++)
      printf("%X %X\\\\n", u, hb_indic_get_categories(u)); }' > dump.cc
    clang++ -std=c++17 -I /path/to/harfbuzz/src dump.cc -o dump && ./dump > harfbuzz.txt
    python3 -I src/Cis.Text/Shaping/make_indic_tables.py /path/to/harfbuzz/src /path/to/ucd harfbuzz.txt
"""

import os
import re
import sys

HARFBUZZ_VERSION = "14.6.0"
UCD_VERSION = "18.0.0"
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "IndicCharacters.g.cs")
BLOCK_BITS = 6

# --- gen-indic-table.py, as HarfBuzz has it ---

ALLOWED_SINGLES = [0x00A0, 0x25CC]
ALLOWED_BLOCKS = [
    'Basic Latin', 'Latin-1 Supplement', 'Devanagari', 'Bengali', 'Gurmukhi', 'Gujarati', 'Oriya', 'Tamil', 'Telugu',
    'Kannada', 'Malayalam', 'Myanmar', 'Khmer', 'Vedic Extensions', 'General Punctuation', 'Superscripts and Subscripts',
    'Devanagari Extended', 'Myanmar Extended-B', 'Myanmar Extended-A', 'Myanmar Extended-C',
]

CATEGORIES = {
    'indic': ['X', 'C', 'V', 'N', 'H', 'ZWNJ', 'ZWJ', 'M', 'SM', 'A', 'VD', 'PLACEHOLDER', 'DOTTEDCIRCLE', 'RS', 'MPst',
              'Repha', 'Ra', 'CM', 'Symbol', 'CS', 'SMPst'],
    'khmer': ['VAbv', 'VBlw', 'VPre', 'VPst', 'Robatic', 'Xgroup', 'Ygroup'],
    'myanmar': ['VAbv', 'VBlw', 'VPre', 'VPst', 'IV', 'As', 'DB', 'GB', 'MH', 'MR', 'MW', 'MY', 'PT', 'VS', 'ML'],
}

CATEGORY_MAP = {
    'Other': 'X',
    'Avagraha': 'Symbol',
    'Bindu': 'SM',
    'Brahmi_Joining_Number': 'PLACEHOLDER',  # Don't care.
    'Cantillation_Mark': 'A',
    'Consonant': 'C',
    'Consonant_Dead': 'C',
    'Consonant_Final': 'CM',
    'Consonant_Head_Letter': 'C',
    'Consonant_Initial_Postfixed': 'C',  # TODO
    'Consonant_Killer': 'M',  # U+17CD only.
    'Consonant_Medial': 'CM',
    'Consonant_Placeholder': 'PLACEHOLDER',
    'Consonant_Preceding_Repha': 'Repha',
    'Consonant_Prefixed': 'X',  # Don't care.
    'Consonant_Subjoined': 'CM',
    'Consonant_Succeeding_Repha': 'CM',
    'Consonant_With_Stacker': 'CS',
    'Gemination_Mark': 'SM',  # https://github.com/harfbuzz/harfbuzz/issues/552
    'Invisible_Stacker': 'H',
    'Joiner': 'ZWJ',
    'Modifying_Letter': 'X',
    'Non_Joiner': 'ZWNJ',
    'Nukta': 'N',
    'Number': 'PLACEHOLDER',
    'Number_Joiner': 'PLACEHOLDER',  # Don't care.
    'Pure_Killer': 'M',  # Is like a vowel matra.
    'Register_Shifter': 'RS',
    'Syllable_Modifier': 'SM',
    'Tone_Letter': 'X',
    'Tone_Mark': 'N',
    'Virama': 'H',
    'Visarga': 'SM',
    'Vowel': 'V',
    'Vowel_Dependent': 'M',
    'Vowel_Independent': 'V',
}
POSITION_MAP = {
    'Not_Applicable': 'END',
    'Left': 'PRE_C',
    'Top': 'ABOVE_C',
    'Bottom': 'BELOW_C',
    'Right': 'POST_C',
    # These should resolve to the position of the last part of the split sequence.
    'Bottom_And_Right': 'POST_C',
    'Left_And_Right': 'POST_C',
    'Top_And_Bottom': 'BELOW_C',
    'Top_And_Bottom_And_Left': 'BELOW_C',
    'Top_And_Bottom_And_Right': 'POST_C',
    'Top_And_Left': 'ABOVE_C',
    'Top_And_Left_And_Right': 'POST_C',
    'Top_And_Right': 'POST_C',
    'Overstruck': 'AFTER_MAIN',
    'Visual_order_left': 'PRE_M',
}

CATEGORY_OVERRIDES = {
    # The variation selectors. They only appear in the Myanmar grammar but are not Myanmar-specific.
    **{u: 'VS' for u in range(0xFE00, 0xFE10)},
    # These appear in the OT Myanmar spec, but are not Myanmar-specific.
    0x2015: 'PLACEHOLDER', 0x2022: 'PLACEHOLDER', 0x25FB: 'PLACEHOLDER', 0x25FC: 'PLACEHOLDER', 0x25FD: 'PLACEHOLDER',
    0x25FE: 'PLACEHOLDER',

    # Indic
    0x0930: 'Ra',  # Devanagari
    0x09B0: 'Ra',  # Bengali
    0x09F0: 'Ra',  # Bengali
    0x0A30: 'Ra',  # Gurmukhi: no reph
    0x0AB0: 'Ra',  # Gujarati
    0x0B30: 'Ra',  # Oriya
    0x0BB0: 'Ra',  # Tamil: no reph
    0x0C30: 'Ra',  # Telugu: reph formed only with ZWJ
    0x0CB0: 'Ra',  # Kannada
    0x0D30: 'Ra',  # Malayalam: no reph, logical repha
    # The following act more like the bindus.
    0x0953: 'SM', 0x0954: 'SM',
    # U+0A40 GURMUKHI VOWEL SIGN II may be preceded by U+0A02 GURMUKHI SIGN BINDI.
    0x0A40: 'MPst',
    # The following act like consonants.
    0x0A72: 'C', 0x0A73: 'C',
    # TODO: The following should only be allowed after a visarga. For now, just treat them like regular tone marks.
    **{u: 'A' for u in range(0x1CE2, 0x1CE9)},
    # TODO: The following should only be allowed after some of the nasalization marks, maybe only for U+1CE9..U+1CF1.
    # For now, just treat them like tone marks.
    0x1CED: 'A',
    # The following take marks in standalone clusters, similar to avagraha.
    **{u: 'Symbol' for u in (0xA8F2, 0xA8F3, 0xA8F4, 0xA8F5, 0xA8F6, 0xA8F7, 0x1CE9, 0x1CEA, 0x1CEB, 0x1CEC, 0x1CEE, 0x1CEF,
                             0x1CF0, 0x1CF1)},
    0x0A51: 'M',  # https://github.com/harfbuzz/harfbuzz/issues/524
    # According to ScriptExtensions.txt, these Grantha marks may also be used in Tamil, so the Indic shaper needs to
    # know their categories.
    0x11301: 'SM', 0x11302: 'SM', 0x11303: 'SM', 0x1133B: 'N', 0x1133C: 'N',
    0x0AFB: 'N',  # https://github.com/harfbuzz/harfbuzz/issues/552
    0x0B55: 'N',  # https://github.com/harfbuzz/harfbuzz/issues/2849
    0x09FC: 'PLACEHOLDER',  # https://github.com/harfbuzz/harfbuzz/pull/1613
    0x0C80: 'PLACEHOLDER',  # https://github.com/harfbuzz/harfbuzz/pull/623
    0x0D04: 'PLACEHOLDER',  # https://github.com/harfbuzz/harfbuzz/pull/3511
    0x25CC: 'DOTTEDCIRCLE',

    # Khmer
    0x179A: 'Ra',
    0x17CC: 'Robatic', 0x17C9: 'Robatic', 0x17CA: 'Robatic',
    0x17C6: 'Xgroup', 0x17CB: 'Xgroup', 0x17CD: 'Xgroup', 0x17CE: 'Xgroup', 0x17CF: 'Xgroup', 0x17D0: 'Xgroup',
    0x17D1: 'Xgroup',
    0x17C7: 'Ygroup', 0x17C8: 'Ygroup', 0x17DD: 'Ygroup',
    0x17D3: 'Ygroup',  # Just guessing. Uniscribe doesn't categorize it.
    0x17D9: 'PLACEHOLDER',  # https://github.com/harfbuzz/harfbuzz/issues/2384

    # Myanmar (https://docs.microsoft.com/en-us/typography/script-development/myanmar#analyze)
    0x104E: 'C',  # The spec says C, IndicSyllableCategory says Consonant_Placeholder
    0x1004: 'Ra', 0x101B: 'Ra', 0x105A: 'Ra',
    0x1032: 'A', 0x1036: 'A',
    0x103A: 'As',
    0x103E: 'MH',
    0x1060: 'ML',
    0x103C: 'MR',
    0x103D: 'MW', 0x1082: 'MW',
    0x103B: 'MY', 0x105E: 'MY', 0x105F: 'MY',
    0x1063: 'PT', 0x1064: 'PT', 0x1069: 'PT', 0x106A: 'PT', 0x106B: 'PT', 0x106C: 'PT', 0x106D: 'PT', 0xAA7B: 'PT',
    0x1038: 'SM', 0x1087: 'SM', 0x1088: 'SM', 0x1089: 'SM', 0x108A: 'SM', 0x108B: 'SM', 0x108C: 'SM', 0x108D: 'SM',
    0x108F: 'SM', 0x109A: 'SM', 0x109B: 'SM', 0x109C: 'SM',
    0x104A: 'PLACEHOLDER',
}
POSITION_OVERRIDES = {
    0x0A51: 'BELOW_C',  # https://github.com/harfbuzz/harfbuzz/issues/524
    0x0B01: 'BEFORE_SUB',  # Oriya Bindu is BeforeSub in the spec.
}


def matra_pos_left(u, block):
    return 'PRE_M'


def matra_pos_right(u, block):
    if block == 'Devanagari': return 'AFTER_SUB'
    if block == 'Bengali': return 'AFTER_POST'
    if block == 'Gurmukhi': return 'AFTER_POST'
    if block == 'Gujarati': return 'AFTER_POST'
    if block == 'Oriya': return 'AFTER_POST'
    if block == 'Tamil': return 'AFTER_POST'
    if block == 'Telugu': return 'BEFORE_SUB' if u <= 0x0C42 else 'AFTER_SUB'
    if block == 'Kannada': return 'BEFORE_SUB' if u < 0x0CC3 or u > 0x0CD6 else 'AFTER_SUB'
    if block == 'Malayalam': return 'AFTER_POST'
    return 'AFTER_SUB'


def matra_pos_top(u, block):
    # BENG and MLYM don't have top matras.
    if block == 'Devanagari': return 'AFTER_SUB'
    if block == 'Gurmukhi': return 'AFTER_POST'  # Deviate from spec
    if block == 'Gujarati': return 'AFTER_SUB'
    if block == 'Oriya': return 'AFTER_MAIN'
    if block == 'Tamil': return 'AFTER_SUB'
    if block == 'Telugu': return 'BEFORE_SUB'
    if block == 'Kannada': return 'BEFORE_SUB'
    return 'AFTER_SUB'


def matra_pos_bottom(u, block):
    if block == 'Devanagari': return 'AFTER_SUB'
    if block == 'Bengali': return 'AFTER_SUB'
    if block == 'Gurmukhi': return 'AFTER_POST'
    if block == 'Gujarati': return 'AFTER_POST'
    if block == 'Oriya': return 'AFTER_SUB'
    if block == 'Tamil': return 'AFTER_POST'
    if block == 'Telugu': return 'BEFORE_SUB'
    if block == 'Kannada': return 'BEFORE_SUB'
    if block == 'Malayalam': return 'AFTER_POST'
    return 'AFTER_SUB'


def indic_matra_position(u, pos, block):
    if pos == 'PRE_C': return matra_pos_left(u, block)
    if pos == 'POST_C': return matra_pos_right(u, block)
    if pos == 'ABOVE_C': return matra_pos_top(u, block)
    if pos == 'BELOW_C': return matra_pos_bottom(u, block)
    raise AssertionError


def position_to_category(pos):
    return {'PRE_C': 'VPre', 'ABOVE_C': 'VAbv', 'BELOW_C': 'VBlw', 'POST_C': 'VPst'}[pos]


def read_property(path):
    data = {}
    with open(path, encoding="utf-8") as f:
        header = f.readline().strip()
        for line in f:
            line = line.split("#")[0]
            fields = [x.strip() for x in line.split(";")]
            if len(fields) == 1:
                continue
            first, _, last = fields[0].partition("..")
            for u in range(int(first, 16), int(last or first, 16) + 1):
                data[u] = fields[1]
    return header, data


def indic_data(ucd):
    """Each code point's (category, position), as gen-indic-table.py computes them."""
    headers = []
    unicode_data = []
    for name in ("IndicSyllabicCategory.txt", "IndicPositionalCategory.txt", "Blocks.txt"):
        header, data = read_property(os.path.join(ucd, name))
        if UCD_VERSION not in header:
            raise SystemExit("%s is not of Unicode %s: %s" % (name, UCD_VERSION, header))
        headers.append(header)
        unicode_data.append(data)

    defaults = ('Other', 'Not_Applicable', 'No_Block')
    combined = {}
    for i, d in enumerate(unicode_data):
        for u, v in d.items():
            if i == 2 and u not in combined:
                continue
            if u not in combined:
                combined[u] = list(defaults)
            combined[u][i] = v
    combined = {k: v for k, v in combined.items() if k in ALLOWED_SINGLES or v[2] in ALLOWED_BLOCKS}

    defaults = (CATEGORY_MAP[defaults[0]], POSITION_MAP[defaults[1]], defaults[2])
    data = {}
    for k, (cat, pos, block) in combined.items():
        cat = CATEGORY_MAP[cat]
        if cat == 'SM' and pos == 'Not_Applicable':
            cat = 'SMPst'
        data[k] = (cat, POSITION_MAP[pos], block)
    for k, new_cat in CATEGORY_OVERRIDES.items():
        (cat, pos, _) = data.get(k, defaults)
        data[k] = (new_cat, pos, unicode_data[2][k])

    # Positions only for some categories.
    for k, (cat, pos, block) in data.items():
        if cat not in ('CM', 'SM', 'RS', 'H', 'M', 'MPst'):
            data[k] = (cat, 'END', block)

    # Keep in sync with CONSONANT_FLAGS in the shaper.
    for k, (cat, pos, block) in data.items():
        if cat in ('C', 'CS', 'Ra', 'CM', 'V', 'PLACEHOLDER', 'DOTTEDCIRCLE'):
            pos = 'BASE_C'
        elif cat in ('M', 'MPst'):
            if block.startswith('Khmer') or block.startswith('Myanmar'):
                cat = position_to_category(pos)
            else:
                pos = indic_matra_position(k, pos, block)
        elif cat in ('SM', 'SMPst', 'VD', 'A', 'Symbol'):
            pos = 'SMVD'
        data[k] = (cat, pos, block)
    for k, new_pos in POSITION_OVERRIDES.items():
        (cat, pos, _) = data.get(k, defaults)
        data[k] = (cat, new_pos, unicode_data[2][k])
    return headers, {k: (cat, pos) for k, (cat, pos, _) in data.items()}, defaults[:2]

# --- The numbers HarfBuzz gives the categories and positions ---


def category_numbers(src):
    """Each category's number, from the exports of the machines that use it."""
    numbers = {}
    for machine, names in CATEGORIES.items():
        with open(os.path.join(src, "hb-ot-shaper-%s-machine.hh" % machine), encoding="utf-8") as f:
            exports = dict((n, int(v)) for n, v in re.findall(r"#define %s_syllable_machine_ex_(\w+) (\d+)u" % machine, f.read()))
        for name in names:
            if name in numbers and numbers[name] != exports[name]:
                raise SystemExit("%s is %d in %s but %d before" % (name, exports[name], machine, numbers[name]))
            numbers[name] = exports[name]
    return numbers


def position_numbers(src):
    with open(os.path.join(src, "hb-ot-shaper-indic.hh"), encoding="utf-8") as f:
        return dict((n, int(v)) for n, v in re.findall(r"POS_(\w+) = (\d+)", f.read()))

# --- C# ---


def csharp_name(name):
    return {'ZWNJ': 'Zwnj', 'ZWJ': 'Zwj', 'PLACEHOLDER': 'Placeholder', 'DOTTEDCIRCLE': 'DottedCircle'}.get(name, name)


def position_name(name):
    return "".join(part.capitalize() if part not in ("C", "M") else part for part in name.split("_")).replace("Smvd", "SmVd")


def main():
    if len(sys.argv) not in (3, 4):
        raise SystemExit(__doc__)
    src, ucd = sys.argv[1], sys.argv[2]
    with open(os.path.join(src, "hb-version.h"), encoding="utf-8") as f:
        version = re.search(r'#define HB_VERSION_STRING "([^"]+)"', f.read()).group(1)
    if version != HARFBUZZ_VERSION:
        raise SystemExit("HarfBuzz %s, not %s" % (version, HARFBUZZ_VERSION))

    _, data, defaults = indic_data(ucd)
    categories = category_numbers(src)
    positions = position_numbers(src)
    packed = {u: categories[cat] | positions[pos] << 8 for u, (cat, pos) in data.items()}
    default = categories[defaults[0]] | positions[defaults[1]] << 8

    if len(sys.argv) == 4:
        expected = {}
        with open(sys.argv[3], encoding="utf-8") as f:
            for line in f:
                u, v = line.split()
                expected[int(u, 16)] = int(v, 16)
        wrong = [u for u in range(0x110000) if packed.get(u, default) != expected.get(u, default)]
        if wrong:
            raise SystemExit("%d code points differ from HarfBuzz's table, the first U+%04X" % (len(wrong), wrong[0]))
        print("all code points match HarfBuzz's table")
        return 0

    # Two stages: each block of 2^BLOCK_BITS code points names one of the distinct blocks, whose bytes name values.
    values = sorted(set(packed.values()) | {default})
    value_index = {v: i for i, v in enumerate(values)}
    size = 1 << BLOCK_BITS
    limit = (max(packed) // size + 1) * size
    blocks = []
    block_index = {}
    index = []
    for start in range(0, limit, size):
        block = tuple(value_index[packed.get(u, default)] for u in range(start, start + size))
        if block not in block_index:
            block_index[block] = len(blocks)
            blocks.append(block)
        index.append(block_index[block])
    if len(blocks) > 256 or len(values) > 256:
        raise SystemExit("the table doesn't fit in bytes")

    def rows(items, per_row, fmt):
        return "\n".join("        " + ", ".join(fmt(v) for v in items[i:i + per_row]) + "," for i in range(0, len(items), per_row))

    category_members = {}
    for name, number in categories.items():
        category_members.setdefault(number, []).append(name)
    category_lines = []
    for number in sorted(category_members):
        names = category_members[number]
        category_lines.append("    %s = %d," % (csharp_name(names[0]), number))
        for alias in names[1:]:
            category_lines.append("    %s = %s," % (csharp_name(alias), csharp_name(names[0])))
    position_lines = ["    %s = %d," % (position_name(name), number) for name, number in sorted(positions.items(), key=lambda p: p[1])]

    text = f"""// <auto-generated>
// Generated by make_indic_tables.py from the Unicode Character Database {UCD_VERSION} and HarfBuzz {HARFBUZZ_VERSION}, as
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
{{
{chr(10).join(category_lines)}
}}

/// <summary>Where a character goes in an Indic syllable, from left to right (HarfBuzz's <c>ot_position_t</c>).</summary>
internal enum IndicPosition : byte
{{
{chr(10).join(position_lines)}
}}

internal static class IndicCharacters
{{
    private const int BlockBits = {BLOCK_BITS};
    private const int Limit = 0x{limit:X};
    private const ushort Default = 0x{default:04X};

    /// <summary>The category (low byte) and position (high byte) HarfBuzz gives <paramref name="u"/> (its <c>hb_indic_get_categories</c>).</summary>
    public static ushort Get(int u) =>
        (uint)u < Limit ? Values[Blocks[(BlockIndex[u >> BlockBits] << BlockBits) + (u & ((1 << BlockBits) - 1))]] : Default;

    public static IndicCategory CategoryOf(int u) => (IndicCategory)(Get(u) & 0xFF);

    /// <summary>The distinct values, category | position &lt;&lt; 8.</summary>
    private static ReadOnlySpan<ushort> Values =>
    [
{rows(values, 12, lambda v: "0x%04X" % v)}
    ];

    /// <summary>The block of <see cref="Blocks"/> each run of 2^<see cref="BlockBits"/> code points takes.</summary>
    private static ReadOnlySpan<byte> BlockIndex =>
    [
{rows(index, 32, str)}
    ];

    /// <summary>The index in <see cref="Values"/> of each code point of each distinct block.</summary>
    private static ReadOnlySpan<byte> Blocks =>
    [
{rows([v for block in blocks for v in block], 32, str)}
    ];
}}
"""
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print("%d values, %d blocks of %d, %d code points indexed" % (len(values), len(blocks), size, limit))
    return 0


if __name__ == "__main__":
    sys.exit(main())
