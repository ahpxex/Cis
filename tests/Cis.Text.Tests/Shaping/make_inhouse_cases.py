"""Turns HarfBuzz's in-house shaping tests into case groups for make_shaping_reference.py's local mode.

Run from the repository root with an unpacked HarfBuzz source of the version hb-shape is, an unpacked UCD.zip of the
version Cis.Text's character data is, and the JSON file to write:

    python3 -I tests/Cis.Text.Tests/Shaping/make_inhouse_cases.py /path/to/harfbuzz /path/to/ucd cases.json
    python3 -I tests/Cis.Text.Tests/Shaping/make_shaping_reference.py cases.json inhouse.txt.gz
    CIS_SHAPING_REFERENCE=$PWD/inhouse.txt.gz dotnet test tests/Cis.Text.Tests -- --filter-method '*local_fonts'

The tests' fonts are HarfBuzz's to distribute, not ours, so the data is made and checked locally like the system's
fonts. The expected glyphs come from hb-shape run the way make_shaping_reference.py runs it, not from the tests' own
expectations: those name glyphs and leave out what the test doesn't check, while the reference has every glyph's id,
cluster, advance, offsets and unsafe-to-break flag.

Settings a test doesn't give are guessed as hb_buffer_guess_segment_properties does: the script of the first character
whose script isn't Common, Inherited or Unknown (the Script property, not Script_Extensions), and the direction the
script is written in horizontally (left to right where HarfBuzz has none). Tests whose options shape with something
Cis doesn't have (other shapers, cluster levels, synthetic bold and slant, faces of collections past the first,
vertical text, and the Zawgyi encoding, which HarfBuzz shapes as a script of its own, Qaag, that Cis's scripts,
taken from the text, never are) are left out, and so are texts hb-shape can't take from a text file (line and
paragraph separators). Tests of system fonts are left out, as run-tests.py skips them, when the font isn't installed
or is another version than the SHA-1 after the path's @ names (most of macos.tests is for fonts of older macOS
releases). The script reports how many it left out and why.
"""

import glob
import hashlib
import json
import os
import sys

# hb_script_get_horizontal_direction in hb-common.cc: the scripts written right to left. Old Hungarian, Old Italic,
# Runic and Tifinagh have no direction there, which hb_buffer_guess_segment_properties takes as left to right.
RTL = {
    "Arab", "Hebr", "Syrc", "Thaa", "Cprt", "Khar", "Phnx", "Nkoo", "Lydi", "Avst", "Armi", "Phli", "Prti", "Sarb",
    "Orkh", "Samr", "Mand", "Merc", "Mero", "Mani", "Mend", "Nbat", "Narb", "Palm", "Phlp", "Hatr", "Adlm", "Rohg",
    "Sogo", "Sogd", "Elym", "Chrs", "Yezi", "Ougr", "Gara", "Sidt",
}

# hb-shape's options that take a value, which may follow as the next word instead of after "=".
WITH_VALUE = {"--features", "--variations", "--font-ptem", "--direction", "--script", "--language", "--unicodes-before",
              "--unicodes-after", "--cluster-level", "--face-index", "--font-size", "--font-slant", "--font-bold",
              "--shaper", "--shapers", "--font-funcs", "--not-found-variation-selector-glyph"}

# Options that only change what hb-shape prints, or that make_shaping_reference.py always sets.
OUTPUT_ONLY = {"--font-funcs", "--no-glyph-names", "--no-positions", "--no-clusters", "--ned", "--show-flags",
               "--show-extents", "--unsafe-to-concat"}

# Options that shape with something Cis doesn't have, or that make_shaping_reference.py can't pass on.
UNSUPPORTED = {"--cluster-level", "--face-index", "--font-slant", "--font-bold", "--font-size",
               "--remove-default-ignorables", "--not-found-variation-selector-glyph"}

# Characters hb-shape's --text-file takes as the end of a line.
LINE_BREAKS = {0x0A, 0x0B, 0x0C, 0x0D, 0x1C, 0x1D, 0x1E, 0x85, 0x2028, 0x2029}


def scripts(ucd):
    """The four-letter code of each code point's Script property value, for those Scripts.txt lists."""
    codes = {}
    with open(os.path.join(ucd, "PropertyValueAliases.txt"), encoding="utf-8") as f:
        for line in f:
            parts = [p.strip() for p in line.split("#")[0].split(";")]
            if parts[0] == "sc":
                codes[parts[2]] = parts[1]
    table = {}
    with open(os.path.join(ucd, "Scripts.txt"), encoding="utf-8") as f:
        for line in f:
            line = line.split("#")[0].strip()
            if not line:
                continue
            span, name = [p.strip() for p in line.split(";")]
            first, _, last = span.partition("..")
            for c in range(int(first, 16), int(last or first, 16) + 1):
                table[c] = codes[name]
    return table


def options_of(words):
    """The options of a test as {option: value}, split on white space as HarfBuzz's run-tests.py splits them."""
    values = {}
    words = iter(words)
    for word in words:
        key, equals, value = word.partition("=")
        if not equals and key in WITH_VALUE:
            value = next(words)
        values[key] = value
    return values


def font_of(tests_dir, font):
    """
    The test's font file, or None with the reason it is left out. As in run-tests.py, an absolute path is a system
    font, which may name the SHA-1 of the version the test expects after an @.
    """
    if not font.startswith("/"):
        path = os.path.normpath(os.path.join(tests_dir, font))
        return (path, None) if os.path.isfile(path) else (None, "font missing")
    path, _, expected = font.partition("@")
    if not os.path.isfile(path):
        return None, "system font missing"
    if expected:
        with open(path, "rb") as f:
            if hashlib.sha1(f.read()).hexdigest() != expected:
                return None, "other version of a system font"
    return path, None


def unicodes(spec):
    return "".join(chr(int(u.strip()[2:] if u.strip()[:2] in ("U+", "u+") else u.strip(), 16)) for u in spec.split(","))


def convert(harfbuzz, ucd):
    script_of = scripts(ucd)
    tests_dir = os.path.join(harfbuzz, "test", "shape", "data", "in-house", "tests")
    groups = {}
    left_out = {}

    def leave_out(reason):
        left_out[reason] = left_out.get(reason, 0) + 1

    for path in sorted(glob.glob(os.path.join(tests_dir, "*.tests"))):
        with open(path, encoding="utf-8") as f:
            lines = f.read().splitlines()
        for line in lines:
            line = line.strip()
            if not line or line[0] in "#@":
                continue
            font, options, text = line.split(";")[:3]
            font, missing = font_of(tests_dir, font)
            if missing:
                leave_out(missing)
                continue
            values = options_of(options.split())
            unsupported = next((key for key, value in values.items() if key in UNSUPPORTED
                                or (key in ("--shaper", "--shapers") and value != "ot")), None)
            if unsupported:
                leave_out(unsupported)
                continue
            if not text:
                leave_out("no text")
                continue
            text = unicodes(text)
            if any(ord(c) in LINE_BREAKS for c in text):
                leave_out("line break in the text")
                continue

            # hb_script_from_string reads the first four letters as an ISO 15924 code ("hebrew" is Hebr).
            script = values.get("--script")
            if script:
                script = script[0].upper() + script[1:4].lower()
            else:
                script = next((s for s in (script_of.get(ord(c), "Zzzz") for c in text) if s not in ("Zyyy", "Zinh", "Zzzz")),
                              "Zyyy")
            if script == "Qaag":
                leave_out("Zawgyi, not a Unicode script")
                continue
            direction = values.get("--direction", "rtl" if script in RTL else "ltr")
            direction = {"l": "ltr", "r": "rtl"}.get(direction[:1].lower())
            if direction is None:
                leave_out("vertical text")
                continue

            case = dict(font=font, script=script, direction=direction)
            if "--language" in values:
                case["bcp47"] = values["--language"]
            if "--features" in values:
                case["features"] = values["--features"]
            if "--variations" in values:
                case["variations"] = {k: float(v) for k, v in (p.split("=") for p in values["--variations"].split(","))}
            if "--font-ptem" in values:
                case["ptem"] = float(values["--font-ptem"])
            if "--bot" in values:
                case["bot"] = True
            if "--eot" in values:
                case["eot"] = True
            if "--unicodes-before" in values:
                case["before"] = unicodes(values["--unicodes-before"])
            if "--unicodes-after" in values:
                case["after"] = unicodes(values["--unicodes-after"])
            for key in values:
                known = OUTPUT_ONLY | {"--shaper", "--shapers", "--script", "--direction", "--language", "--features",
                                       "--variations", "--font-ptem", "--bot", "--eot", "--unicodes-before",
                                       "--unicodes-after"}
                if key not in known:
                    raise SystemExit("%s: unknown option %s" % (os.path.basename(path), key))
            groups.setdefault(json.dumps(case, sort_keys=True), (case, []))[1].append(text)

    cases = []
    for case, texts in groups.values():
        case["texts"] = texts
        cases.append(case)
    return cases, left_out


def main():
    if len(sys.argv) != 4:
        raise SystemExit(__doc__)
    cases, left_out = convert(sys.argv[1], sys.argv[2])
    with open(sys.argv[3], "w", encoding="utf-8") as f:
        json.dump(cases, f, ensure_ascii=False, indent=0)
    print("%d groups, %d texts; left out: %s" % (
        len(cases), sum(len(c["texts"]) for c in cases),
        ", ".join("%d (%s)" % (n, reason) for reason, n in sorted(left_out.items())) or "none"))


if __name__ == "__main__":
    main()
