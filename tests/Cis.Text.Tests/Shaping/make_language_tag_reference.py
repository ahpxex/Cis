"""Writes language-tags.txt, the OpenType language systems HarfBuzz gives BCP 47 language tags, from the release
LanguageTags.g.cs was generated from:

    python3 -I tests/Cis.Text.Tests/Shaping/make_language_tag_reference.py /path/to/harfbuzz

The first part is what HarfBuzz's own tests expect (test/api/test-ot-tag.c): one tag asked for, or dflt where the test
accepts no tag (as its test_tag_from_language does), and the language side of its test_tags (layout takes the script
from the text, not from a private-use -hbsc subtag). The second part is what HarfBuzz itself gives, three tags asked
for, for every subtag of its tables, each of its rules for tags of several subtags matched and just missed, and
tags that probe how a tag is read: built and run against the HarfBuzz library of the same release (found with
pkg-config, compiled with clang).

Each line is a language tag, how many tags were asked for, and the tags, comma-separated (- for none).
"""

import os
import re
import subprocess
import sys
import tempfile

VERSION = "14.6.0"
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "language-tags.txt")

ONE = re.compile(r'^\s*test_(?:language_two_way|tag_from_language) \("([^"]*)", "([^"]*)"\);', re.M)
MANY = re.compile(r'^\s*test_tags \((\w+(?: \("\w+", -1\))?), "([^"]*)", (\w+), (\w+), (\d+), (\d+)((?:, "[^"]*")*)\);', re.M)
KEY = re.compile(r"\{HB_TAG\('(.)','(.)','(.)','(.)'\)")
SINGLE = re.compile(r"^\s*HB_TAG\('(.)','(.)','(.)','(.)'\),", re.M)
RULE_TEXTS = re.compile(r'(subtag_matches|lang_matches|strcmp|strncmp) \(([^,]+), (?:limit, )?"([^"]+)"')

ORACLE = r"""
#include <hb.h>
#include <hb-ot.h>
#include <stdio.h>
#include <string.h>
int main(void) {
  char line[512];
  while (fgets(line, sizeof line, stdin)) {
    line[strcspn(line, "\n")] = 0;
    hb_tag_t tags[3]; unsigned count = 3;
    hb_ot_tags_from_script_and_language(HB_SCRIPT_INVALID, hb_language_from_string(line, -1), NULL, NULL, &count, tags);
    printf("%s\t3\t", line);
    if (!count) printf("-");
    for (unsigned i = 0; i < count; i++) {
      char s[5]; hb_tag_to_string(tags[i], s); s[4] = 0;
      for (int j = 3; j >= 0 && s[j] == ' '; j--) s[j] = 0;
      printf("%s%s", i ? "," : "", s);
    }
    printf("\n");
  }
  return 0;
}
"""

# How a tag is read: case and underscores, characters that end it, private use, extended language subtags,
# singletons, and subtags that only look like those of a rule.
PROBES = [
    "", "@", "@ja", "en@x-hbotjan", "ZH_tw", "Zh-Hant_HK", "JA", "ja-JP", "x-foo", "x-hbotjan", "x-hbot-4a414e20",
    "x-hbotDFLT", "x-hbot-64666c74", "x-hbot", "x-hbot-4a414e", "x-hbot-4a414e2g", "en-x-hbot", "en-hbotjan-x-foo",
    "en-x-foo-hbotjan", "en-u-hbotjan", "en-u-x-hbotjan", "en-a-bc-x-hbotjan", "zh-yue", "zh-yue-hk", "zh-yu",
    "zh-yuee", "zh-1ue", "ab-cde", "abc-def", "q-abc", "qq", "qqq", "qqqq", "qqqqq", "en-gb-oed", "i-navajo",
    "art-lojban", "sgn-be-fr", "zh-min-nan-x-foo", "zh-hantx", "zh-hant-x-hk", "zh-abc-x-hk", "zh-x-hk", "zh-hk-x",
    "a-geok", "en-geok", "abc-defgh-x-geok", "abcdefg-x-geok", "abc-de-x-polyton", "el-polyton", "el-polytonx",
    "el-x-polyton", "und-fonipa-x-foo", "und-x-fonipa", "sr-Latn-RS-x-0123456789012345678901234567890123456789",
    "en-" + "a" * 70, "x-" + "b" * 70,
]


def tag_text(m):
    return "".join(m).rstrip()


def oracle(cases):
    version = subprocess.run(["pkg-config", "--modversion", "harfbuzz"], check=True, capture_output=True, text=True).stdout.strip()
    if version != VERSION:
        sys.exit("The HarfBuzz library is %s, not %s." % (version, VERSION))
    flags = subprocess.run(["pkg-config", "--cflags", "--libs", "harfbuzz"], check=True, capture_output=True, text=True).stdout.split()
    with tempfile.TemporaryDirectory() as directory:
        source = os.path.join(directory, "oracle.c")
        binary = os.path.join(directory, "oracle")
        with open(source, "w", encoding="utf-8") as f:
            f.write(ORACLE)
        subprocess.run(["/usr/bin/clang", "-O1", "-o", binary, source] + flags, check=True)
        output = subprocess.run([binary], input="\n".join(cases) + "\n", check=True, capture_output=True, text=True).stdout
    lines = output.splitlines()
    if len(lines) != len(cases):
        sys.exit("The oracle answered %d of %d tags." % (len(lines), len(cases)))
    return lines


def table_cases(table):
    cases = []
    for name in ("ot_languages2", "ot_languages3", "ot_languages3_multi"):
        start = table.index(name + "[] = {")
        cases += sorted({tag_text(m) for m in KEY.findall(table[start:table.index("};", start)])})
    start = table.index("ot_languages3_blocked[] = {")
    cases += [tag_text(m) for m in SINGLE.findall(table[start:table.index("};", start)])]
    # Each rule's strings, matched exactly and with a subtag or a letter after them.
    start = table.index("hb_ot_tags_from_complex_language (const char")
    function = table[start:table.index("\n}\n", start)]
    first = "und"
    for line in function.splitlines():
        case = re.match(r"^\s*case '(.)':$", line)
        if case:
            first = case.group(1)
        for kind, where, text in RULE_TEXTS.findall(line):
            if where == "p":
                cases += ["und" + text, "en" + text, "abcd" + text + "x", "und" + text + "-x-foo"]
            elif kind == "subtag_matches":
                cases += [first + "h" + text, first + "h-abc" + text, first + "h-abc-x" + text, first + "h-abc" + text + "x"]
            else:
                cases += [first + text, first + text + "-xx", first + text + "x", first + text + "-x-foo"]
    return cases


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    root = sys.argv[1]
    with open(os.path.join(root, "test", "api", "test-ot-tag.c"), encoding="utf-8") as f:
        tests = f.read()
    with open(os.path.join(root, "src", "hb-ot-tag-table.hh"), encoding="utf-8") as f:
        table = f.read()

    lines = ["# Generated by make_language_tag_reference.py from HarfBuzz %s. Do not edit." % VERSION,
             "# language<TAB>tags asked for<TAB>tags (-: none; dflt: none, or dflt)",
             "# What HarfBuzz's tests (test-ot-tag.c) expect."]
    for tag, language in ONE.findall(tests):
        lines.append("%s\t1\t%s" % (language, tag))
    for _, language, _, asked, scripts, languages, tags in MANY.findall(tests):
        asked = {"HB_OT_MAX_TAGS_PER_LANGUAGE": 3}.get(asked) or int(asked)
        if asked == 0:
            continue
        expected = re.findall(r'"([^"]*)"', tags)[int(scripts):]
        if len(expected) != int(languages):
            sys.exit("Miscounted tags: " + language)
        lines.append("%s\t%d\t%s" % (language, asked, ",".join(expected) or "-"))
    tested = len(lines) - 3

    lines.append("# What HarfBuzz gives.")
    seen = set()
    cases = [c for c in table_cases(table) + PROBES if not (c in seen or seen.add(c))]
    if any("\t" in c or "\n" in c for c in cases):
        sys.exit("A tag holds a tab or a newline.")
    lines += oracle(cases)
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    print("%s: %d from HarfBuzz's tests, %d from HarfBuzz" % (os.path.basename(OUTPUT), tested, len(cases)))


if __name__ == "__main__":
    main()
