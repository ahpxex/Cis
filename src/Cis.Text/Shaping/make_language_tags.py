"""Generates LanguageTags.g.cs, HarfBuzz's tables for choosing the OpenType language systems a BCP 47 language tag
stands for, which OpenTypeLanguage.FromBcp47 reads.

Run from the repository root with the src directory of the HarfBuzz release named below:

    python3 -I src/Cis.Text/Shaping/make_language_tags.py /path/to/harfbuzz/src

The tables are those of hb-ot-tag-table.hh (which HarfBuzz generates from the OpenType language system registry and
the IANA language subtag registry): two- and three-letter language subtags with their tags, three-letter subtags
that are not the OpenType tag spelled the same, and those with several tags. The function there for tags of several
subtags (hb_ot_tags_from_complex_language) is a list of tests, each a fixed shape, which become data: a subtag
anywhere (for variants such as -polyton), the whole tag, the first subtag, or a prefix and a subtag. Any other shape
stops the script, so a release that changes them can't be read wrongly.
"""

import os
import re
import sys

VERSION = "14.6.0"
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "LanguageTags.g.cs")

TAG = r"HB_TAG\('(.)','(.)','(.)','(.)'\)"
PAIR = re.compile(r"\{" + TAG + r",\s*" + TAG + r"\}")
SINGLE = re.compile(r"^\s*" + TAG + r",", re.M)
RANGE = re.compile(r"\{" + TAG + r",\s*(\d+),\s*(\d+)\}")
BODY_TAG = re.compile(TAG)

ANY_SUBTAG = re.compile(r'^subtag_matches \(p, limit, "([^"]+)", (\d+)\)$')
WHOLE = re.compile(r'^0 == strcmp \(&lang_str\[1\], "([^"]+)"\)$')
PREFIX_SUBTAG = re.compile(
    r'^0 == strncmp \(&lang_str\[1\], "([^"]+)", (\d+)\) && subtag_matches \(lang_str, limit, "([^"]+)", (\d+)\)$')
FIRST = re.compile(r'^lang_matches \(&lang_str\[1\], limit, "([^"]+)", (\d+)\)$')

# The guards the rules sit behind, which LanguageTags.cs codes by hand: checked to be as written there.
GUARDS = [
    "if (limit - lang_str >= 7)",
    "if (!p || p >= limit || limit - p < 5) goto out;",
    "switch (lang_str[0])",
]


def tag(chars):
    return sum(ord(c) << (24 - 8 * i) for i, c in enumerate(chars))


def array(source, name):
    start = source.index(name + "[] = {")
    return source[start:source.index("};", start)]


def rules(source):
    start = source.index("hb_ot_tags_from_complex_language (const char")
    body = source[start:source.index("\n}\n", start)]
    for guard in GUARDS:
        if guard not in body:
            sys.exit("hb_ot_tags_from_complex_language no longer has: " + guard)
    lines = [line.strip() for line in body.splitlines()]
    result = []
    first = ""
    in_prelude = True
    i = 0
    while i < len(lines):
        line = lines[i]
        if line == "out:":
            in_prelude = False
        case = re.match(r"^case '(.)':$", line)
        if case:
            first = case.group(1)
        if line.startswith("if (") and line not in GUARDS:
            condition = line[4:]
            while not lines[i + 1] == "{":
                i += 1
                condition += " " + lines[i]
            condition = condition[:-1]  # the closing parenthesis of the if
            i += 2
            tags = []
            while lines[i] != "return true;":
                tags += [tag(m) for m in BODY_TAG.findall(lines[i])]
                i += 1
            if not tags:
                sys.exit("A rule gives no tags: " + condition)
            result.append((in_prelude, first, parse(condition), tags))
        i += 1
    if any(prelude and f for prelude, f, _, _ in result):
        sys.exit("A rule before out: is inside a case.")
    if any(f == "x" for _, f, _, _ in result):
        sys.exit("A rule starts with x, which LanguageTags.cs doesn't give a limit for.")
    return result


def parse(condition):
    for kind, pattern in (("AnySubtag", ANY_SUBTAG), ("Whole", WHOLE), ("PrefixAndSubtag", PREFIX_SUBTAG), ("First", FIRST)):
        m = pattern.match(condition)
        if not m:
            continue
        groups = m.groups()
        if kind == "PrefixAndSubtag":
            text, n, subtag, m2 = groups
            if len(text) != int(n) or len(subtag) != int(m2):
                sys.exit("A length doesn't match its string: " + condition)
            return kind, text, subtag
        if kind == "Whole":
            return kind, groups[0], ""
        text, n = groups
        if len(text) != int(n):
            sys.exit("A length doesn't match its string: " + condition)
        return kind, text, ""
    sys.exit("A rule of an unknown shape: " + condition)


def hex_tag(value):
    text = "".join(chr((value >> s) & 0xFF) for s in (24, 16, 8, 0))
    return "0x%08X, // %s" % (value, text.rstrip())


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    with open(os.path.join(sys.argv[1], "hb-ot-tag-table.hh"), encoding="utf-8") as f:
        source = f.read()

    two = [(tag(m[:4]), tag(m[4:])) for m in PAIR.findall(array(source, "ot_languages2"))]
    three = [(tag(m[:4]), tag(m[4:])) for m in PAIR.findall(array(source, "ot_languages3"))]
    blocked = [tag(m) for m in SINGLE.findall(array(source, "ot_languages3_blocked"))]
    multi_values = [tag(m) for m in SINGLE.findall(array(source, "ot_languages3_multi_values"))]
    multi = [(tag(m[:4]), int(m[4]), int(m[5])) for m in RANGE.findall(array(source, "ot_languages3_multi"))]
    for name, keys in (("ot_languages2", [k for k, _ in two]), ("ot_languages3", [k for k, _ in three]),
                       ("ot_languages3_blocked", blocked), ("ot_languages3_multi", [k for k, _, _ in multi])):
        if keys != sorted(keys):
            sys.exit(name + " isn't sorted.")
    if any(offset + count > len(multi_values) for _, offset, count in multi):
        sys.exit("A range of ot_languages3_multi is past its values.")
    complex_rules = rules(source)

    out = []
    w = out.append
    w("// <auto-generated>")
    w("// Generated by make_language_tags.py from HarfBuzz %s's hb-ot-tag-table.hh. Do not edit." % VERSION)
    w("// HarfBuzz is under the Old MIT license (see HARFBUZZ-LICENSE).")
    w("// </auto-generated>")
    w("")
    w("namespace Cis.Text;")
    w("")
    w("internal static partial class LanguageTags")
    w("{")

    def tags_array(name, doc, values):
        w("    /// <summary>%s</summary>" % doc)
        w("    private static readonly uint[] %s =" % name)
        w("    [")
        for value in values:
            w("        " + hex_tag(value))
        w("    ];")
        w("")

    tags_array("s_twoLetterLanguages", "Two-letter language subtags, sorted, each once per tag it has.", [k for k, _ in two])
    tags_array("s_twoLetterTags", "The OpenType tag for each of <see cref=\"s_twoLetterLanguages\"/>.", [v for _, v in two])
    tags_array("s_threeLetterLanguages", "Three-letter language subtags with one tag, sorted.", [k for k, _ in three])
    tags_array("s_threeLetterTags", "The OpenType tag for each of <see cref=\"s_threeLetterLanguages\"/>.", [v for _, v in three])
    tags_array("s_blocked", "Three-letter subtags whose OpenType tag spelled the same is another language's, sorted.", blocked)
    tags_array("s_multiLanguages", "Three-letter subtags with several tags, sorted.", [k for k, _, _ in multi])
    w("    /// <summary>Where the tags of each of <see cref=\"s_multiLanguages\"/> start in <see cref=\"s_multiTags\"/>, and how many there are.</summary>")
    w("    private static readonly (ushort Offset, byte Count)[] s_multiRanges =")
    w("    [")
    for _, offset, count in multi:
        w("        (%d, %d)," % (offset, count))
    w("    ];")
    w("")
    tags_array("s_multiTags", "The tags of <see cref=\"s_multiLanguages\"/>, in order of preference.", multi_values)

    rule_tags = []
    w("    /// <summary>")
    w("    /// The rules for tags of several subtags, in the order they are tried: first those of any subtag (<see cref=\"Rule.First\"/>")
    w("    /// is 0), then, by the tag's first character, the rest.")
    w("    /// </summary>")
    w("    private static readonly Rule[] s_rules =")
    w("    [")
    for _, first, (kind, text, subtag), tags in complex_rules:
        first_literal = "'%s'" % first if first else "'\\0'"
        w("        new(%s, RuleKind.%s, \"%s\", \"%s\", %d, %d)," % (first_literal, kind, text, subtag, len(rule_tags), len(tags)))
        rule_tags += tags
    w("    ];")
    w("")
    tags_array("s_ruleTags", "The tags of <see cref=\"s_rules\"/>, in order of preference.", rule_tags)
    out[-1:] = []
    w("}")
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(out) + "\n")
    print("%s: %d two-letter, %d three-letter, %d blocked, %d with several tags, %d rules" % (
        os.path.basename(OUTPUT), len(two), len(three), len(blocked), len(multi), len(complex_rules)))


if __name__ == "__main__":
    main()
