"""Writes the shaping reference data Cis.Text's shaper is checked against, using HarfBuzz's hb-shape as the oracle.

Run from the repository root after changing a test font or the cases below:

    python3 -I tests/Cis.Text.Tests/Shaping/make_shaping_reference.py

hb-shape runs with HarfBuzz's own OpenType font functions and shaper (`--font-funcs=ot --shapers=ot`), never
CoreText. It reports clusters as character (code point) indices; this script turns them, and feature ranges, into
the UTF-16 offsets Cis uses.

Each case group is written as a header line:

    @ <font> script=<ISO 15924> direction=<ltr|rtl> language=<OpenType tag or -> features=<list or -> \
      variations=<list or -> bot=<0|1> eot=<0|1> before=<escaped> after=<escaped>

followed by one line per text: the text (UTF-16 code units outside printable ASCII, and # and @, which start comment and
header lines, escaped as \\uXXXX; a backslash as \\\\), a tab, and the glyphs as `gid,cluster,x_advance,x_offset,y_offset,flags` separated by spaces. Features are
`tag=value` or `tag=value@start:end` (UTF-16 offsets). The file is gzipped deterministically.

A second argument writes the data for other fonts instead: a JSON file listing case groups in the form of
LOCAL_EXAMPLE below. That is how fonts that can't be committed (the system's) are checked locally; see
ShapingReferenceTests.
"""

import gzip
import json
import os
import random
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "Cis.Testing", "Fonts")
HB_SHAPE = "hb-shape"

LATIN_WORDS = [
    "Hello, World!", "office affluent", "fi fl ffi ffl ff", "The quick brown fox jumps over the lazy dog.",
    "AVATAR Typography WAVE", "Tr Ty Te To LT", "1234567890", "1/2 3/4", "(a) [b] {c}", "naïve café résumé",
    "Ærøskøbing Œuvre straße", "\"quoted\" 'single' «guillemets»", "a­b", "a​b", "a‍b", "a‌b",
    "é", "äöü", "Å", "ñ Ñ", "ç", "ì́",
    "x́", "́abc", " em en thin hair narrow fig punct math",
    "a‑b", "a︀b", "é️", "", " ", "  double  spaces  ", "tab\tseparated",
]

CJK_TEXT = ["汉字排版测试", "中文日本語한국어", "「永国体」，。、", "汉字 ABC 123", "日本語のテキスト", "한국어"]


def _cases():
    sans = "SourceSans3-Subset.otf"
    noto = "NotoSans-VF-Subset.ttf"
    cjk = "NotoSansCJKsc-Subset.otf"
    cjk_vf = "NotoSansCJKsc-VF-Subset.otf"
    emoji = "NotoColorEmoji-Subset.ttf"
    cases = []
    for font in (sans, noto):
        cases.append(dict(font=font, texts=LATIN_WORDS))
        cases.append(dict(font=font, texts=LATIN_WORDS, direction="rtl"))
        cases.append(dict(font=font, texts=LATIN_WORDS, bot=True, eot=True))
        cases.append(dict(font=font, texts=["fi", "ff", "1/2"], before="o", after="i"))
        for features in ["smcp", "c2sc,smcp", "-liga", "-kern", "onum,pnum", "frac", "aalt=2", "salt", "ss01",
                         "ss04", "case", "sups", "subs", "ordn", "zero", "liga=0,kern=0", "smcp[1:3]", "liga[0:2]=0",
                         "aalt[2:4]=3", "dlig", "rand"]:
            cases.append(dict(font=font, features=features, texts=LATIN_WORDS[:12]))
        cases.append(dict(font=font, script="Cyrl", texts=["abc", "Hello"]))
        cases.append(dict(font=font, script="Zyyy", texts=["1/2 (x)", "...", "a b c"]))
        cases.append(dict(font=font, language="TRK", texts=["fi fl ijk İi", "office"]))
        cases.append(dict(font=font, language="NLD", texts=["IJ ij fijn"]))
        cases.append(dict(font=font, script="Grek", texts=["abc"]))
    for location in [{"wght": 900}, {"wght": 100, "wdth": 62.5}, {"wght": 550, "wdth": 80}, {"wght": 367}]:
        cases.append(dict(font=noto, variations=location, texts=LATIN_WORDS))
        cases.append(dict(font=noto, variations=location, features="smcp,onum", texts=LATIN_WORDS[:10]))
    for font in (cjk, cjk_vf):
        for language in [None, "JAN", "KOR", "ZHT", "ZHH", "ZHS"]:
            for script in ["Hani", "Kana", "Hang", "Latn"]:
                cases.append(dict(font=font, script=script, language=language, texts=CJK_TEXT))
        for features in ["palt", "halt", "fwid", "hwid", "pwid", "dlig", "aalt=2", "-kern", "kern,palt[0:3]"]:
            cases.append(dict(font=font, script="Hani", features=features, texts=CJK_TEXT + LATIN_WORDS[:6]))
        cases.append(dict(font=font, script="Hani", direction="rtl", texts=CJK_TEXT))
    for location in [{"wght": 400}, {"wght": 900}, {"wght": 550}]:
        cases.append(dict(font=cjk_vf, script="Hani", variations=location, texts=CJK_TEXT + LATIN_WORDS[:6]))
        cases.append(dict(font=cjk_vf, script="Hani", variations=location, features="palt", texts=CJK_TEXT))
    emoji_texts = ["😀👍🏽❤️🎉🌈🔥✨", "👍🏽", "❤️", "❤︎", "👍‍🔥", "a😀b", "✨✨"]
    cases.append(dict(font=emoji, script="Zyyy", texts=emoji_texts))
    cases.append(dict(font=emoji, script="Zyyy", direction="rtl", texts=emoji_texts))
    cases.extend(_random_cases([sans, noto, cjk, emoji]))
    return cases


def _random_cases(fonts):
    """Random strings over each font's characters, with marks, joiners and spaces mixed in, for broad coverage."""
    from fontTools.ttLib import TTFont

    rng = random.Random(20261208)
    extras = [0x0300, 0x0301, 0x0302, 0x0303, 0x0308, 0x030A, 0x0327, 0x0328, 0x0331, 0x200C, 0x200D, 0x200B,
              0x00AD, 0x2003, 0x2009, 0x2044, 0xFE0F, 0x034F, 0x2060, 0x0020]
    cases = []
    for font in fonts:
        cmap = sorted(TTFont(os.path.join(FONTS, font)).getBestCmap())
        pool = [c for c in cmap if 0x20 <= c < 0x7F or c >= 0xA0]
        for direction in ("ltr", "rtl"):
            texts = []
            for _ in range(120):
                length = rng.randint(1, 12)
                chars = [rng.choice(pool) if rng.random() < 0.8 else rng.choice(extras) for _ in range(length)]
                texts.append("".join(chr(c) for c in chars))
            script = "Hani" if "CJK" in font else "Zyyy" if "Emoji" in font else "Latn"
            cases.append(dict(font=font, script=script, direction=direction, texts=texts))
            cases.append(dict(font=font, script=script, direction=direction, features="smcp,-liga,onum", texts=texts[:40]))
    return cases


def escape(text):
    out = []
    for unit in _utf16_units(text):
        if unit == 0x5C:
            out.append("\\\\")
        elif 0x20 <= unit < 0x7F and unit not in (0x23, 0x40):
            out.append(chr(unit))
        else:
            out.append("\\u%04X" % unit)
    return "".join(out)


def _utf16_units(text):
    data = text.encode("utf-16-le", "surrogatepass")
    return [data[i] | (data[i + 1] << 8) for i in range(0, len(data), 2)]


def _utf16_offsets(text):
    """The UTF-16 offset of each character index (and of the end)."""
    offsets = [0]
    for c in text:
        offsets.append(offsets[-1] + (2 if ord(c) > 0xFFFF else 1))
    return offsets


def _parse_features(spec):
    """hb-shape feature strings: tag, +tag, -tag, tag=value, tag[start:end], tag[start:end]=value."""
    features = []
    for item in [s for s in spec.split(",") if s]:
        value = 1
        if item[0] == "-":
            value, item = 0, item[1:]
        elif item[0] == "+":
            item = item[1:]
        start, end = 0, None
        if "=" in item:
            item, value = item.split("=")
            value = int(value)
        if "[" in item:
            item, bounds = item[:-1].split("[")
            if ":" in bounds:
                lo, hi = bounds.split(":")
                start, end = int(lo or 0), (int(hi) if hi else None)
            elif bounds:
                # tag[n] is the one character n.
                start, end = int(bounds), int(bounds) + 1
        features.append((item, value, start, end))
    return features


def _features_for(spec, text):
    if not spec:
        return "-"
    offsets = _utf16_offsets(text)
    out = []
    for tag, value, start, end in _parse_features(spec):
        if start == 0 and end is None:
            out.append("%s=%d" % (tag, value))
        else:
            lo = offsets[min(start, len(text))]
            hi = offsets[min(end, len(text))] if end is not None else 0x7FFFFFFF
            out.append("%s=%d@%d:%d" % (tag, value, lo, hi))
    return ",".join(out)


def shape_group(case, font_path):
    script = case.get("script", "Latn")
    direction = case.get("direction", "ltr")
    language = case.get("language")
    features = case.get("features", "")
    variations = case.get("variations", {})
    command = [HB_SHAPE, "--font-funcs=ot", "--shapers=ot", "--no-glyph-names", "--show-flags", "--output-format=json",
               "--script=" + script, "--direction=" + direction,
               "--language=x-hbot" + (language or "dflt").ljust(4)]
    if features:
        command.append("--features=" + features)
    if variations:
        command.append("--variations=" + ",".join("%s=%g" % kv for kv in sorted(variations.items())))
    if case.get("bot"):
        command.append("--bot")
    if case.get("eot"):
        command.append("--eot")
    if case.get("before"):
        command.append("--text-before=" + case["before"])
    if case.get("after"):
        command.append("--text-after=" + case["after"])
    texts = case["texts"]
    # hb-shape shapes a file line by line; an empty line comes out as [].
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".txt", delete=False) as f:
        f.write("\n".join(texts) + "\n")
        path = f.name
    try:
        output = subprocess.run(command + ["--text-file=" + path, font_path], check=True, capture_output=True,
                                text=True).stdout.splitlines()
    finally:
        os.unlink(path)
    if len(output) != len(texts):
        raise SystemExit("hb-shape returned %d lines for %d texts: %s" % (len(output), len(texts), " ".join(command)))
    lines = []
    for text, line in zip(texts, output):
        offsets = _utf16_offsets(text)
        glyphs = " ".join("%d,%d,%d,%d,%d,%d" % (g["g"], offsets[g["cl"]], g["ax"], g["dx"], g["dy"], g.get("fl", 0))
                          for g in (json.loads(line) if line.strip() else []))
        lines.append((text, glyphs))
    return command, lines


def header(case, font_name, text):
    variations = case.get("variations", {})
    return "@ %s script=%s direction=%s language=%s features=%s variations=%s bot=%d eot=%d before=%s after=%s" % (
        font_name, case.get("script", "Latn"), case.get("direction", "ltr"), case.get("language") or "-",
        _features_for(case.get("features", ""), text),
        ",".join("%s=%g" % kv for kv in sorted(variations.items())) or "-",
        1 if case.get("bot") else 0, 1 if case.get("eot") else 0,
        escape(case.get("before", "")) or "-", escape(case.get("after", "")) or "-")


def write(cases, font_dir, out_path):
    version = subprocess.run([HB_SHAPE, "--version"], check=True, capture_output=True, text=True).stdout.splitlines()[0]
    body = ["# Generated by make_shaping_reference.py with %s." % version,
            "# hb-shape --font-funcs=ot --shapers=ot --no-glyph-names --show-flags --output-format=json, per group."]
    for case in cases:
        font_path = os.path.join(font_dir, case["font"])
        _, lines = shape_group(case, font_path)
        # Features with ranges depend on the text (UTF-16 offsets), so each text gets its own header when they do.
        ranged = "[" in case.get("features", "")
        last = None
        for text, glyphs in lines:
            h = header(case, case["font"], text)
            if h != last or ranged:
                body.append(h)
                last = h
            body.append("%s\t%s" % (escape(text), glyphs))
    data = ("\n".join(body) + "\n").encode("utf-8")
    with open(out_path, "wb") as f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=f, mtime=0) as z:
            z.write(data)
    print("wrote %s (%d groups)" % (out_path, len(cases)))


LOCAL_EXAMPLE = [{"font": "/System/Library/Fonts/Supplemental/Arial.ttf", "script": "Latn", "texts": ["office"]}]


def main():
    if len(sys.argv) == 3:
        with open(sys.argv[1], encoding="utf-8") as f:
            cases = json.load(f)
        write(cases, "/", sys.argv[2])
        return
    write(_cases(), FONTS, os.path.join(HERE, "shaping-reference.txt.gz"))


if __name__ == "__main__":
    main()
