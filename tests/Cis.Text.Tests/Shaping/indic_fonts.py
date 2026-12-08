"""Builds IndicTest-New.ttf and IndicTest-Old.ttf, for make_shaping_reference.py: fonts for the nine scripts of the
Indic shaper whose lookups reach the steps of the shaper that real fonts leave alone.

The fonts are made here from nothing, so they carry no one else's license: a rectangle for each glyph, of a width of
its own. Both have the same glyphs and lookups; IndicTest-New.ttf files them under the new script tags (dev2) and
IndicTest-Old.ttf under the old ones (deva). Neither has GDEF or GPOS, nor U+25CC (so a broken syllable gets no
dotted circle and its matra is its first glyph), nor U+0931 (which the shaper doesn't decompose, though the font has
Ra and nukta). The joiners aren't mapped either: they shape as HarfBuzz's invisible space.

Each script has the same letters, in ROLES: some consonants, a virama, matras (the left one where the script has one,
an above one in Oriya), an anusvara, and Malayalam's dot reph. Every script's lookups, in LOOKUPS, make the forms below.
Those of a consonant and the virama have them in the order of the tags: virama first with the new ones, the consonant
first with the old (the shaper moves a halant after the base there).
* rphf: a reph of Ra and virama.
* akhn: a ligature of Ga and virama, which rkrf multiplies back into the two (so the virama glyph is ligated and
  multiplied, and the shaper must take it for a halant again).
* blwf: a below-base Ya of the virama and Ya, but only before the anusvara (a context, which the shaper heeds when it
  asks the font where Ya goes only with the old tags and in Malayalam); and a below-base form of Ca alone (so of Ca
  before the base only).
* pref: a pre-base-reordering La of the virama and La, except before the anusvara.
* half: a half form of Ka and virama, and of Kha alone.
* pstf: a post-base Va of the virama and Va. vatu: a Ra of the virama and Ra.
* cjct: a ligature of Ta, virama and Kha. init: a form of the left matra. liga: a ligature of Ka and Ka (which the
  shaper turns off).
"""

import os

NEW = "IndicTest-New.ttf"
OLD = "IndicTest-Old.ttf"

# Script: (new tag, old tag, the start of its block, its overrides of BLOCK_ROLES' offsets; None leaves a role out).
SCRIPTS = {
    "Deva": ("dev2", "deva", 0x0900, {"e": None, "nukta": 0x3C}),
    "Beng": ("bng2", "beng", 0x0980, {"e": None, "va": 0x2C}),
    "Guru": ("gur2", "guru", 0x0A00, {"e": None}),
    "Gujr": ("gjr2", "gujr", 0x0A80, {"e": None}),
    "Orya": ("ory2", "orya", 0x0B00, {"i": 0x47, "e": 0x3F}),
    # Tamil has no Kha or Ga: Nga and Ja stand in.
    "Taml": ("tml2", "taml", 0x0B80, {"kha": 0x19, "ga": 0x1C, "i": 0x46, "e": None}),
    "Telu": ("tel2", "telu", 0x0C00, {"i": None, "e": None}),
    "Knda": ("knd2", "knda", 0x0C80, {"i": None, "e": None}),
    "Mlym": ("mlm2", "mlym", 0x0D00, {"i": 0x46, "e": None, "dotreph": 0x4E}),
}

# Each role's offset in its block, the same in most of the blocks.
BLOCK_ROLES = {
    "ka": 0x15, "kha": 0x16, "ga": 0x17, "ca": 0x1A, "ta": 0x24, "ya": 0x2F, "ra": 0x30, "la": 0x32, "va": 0x35,
    "virama": 0x4D, "i": 0x3F, "e": None, "aa": 0x3E, "anusvara": 0x02,
}


def roles(script):
    """The roles the script has, and their characters."""
    _, _, block, overrides = SCRIPTS[script]
    offsets = dict(BLOCK_ROLES, **overrides)
    return {role: block + offset for role, offset in offsets.items() if offset is not None}


# The glyphs the lookups make, beyond the characters' own.
FORMS = ["reph", "ga_virama", "ya.blwf", "ca.blwf", "la.pref", "ka.half", "kha.half", "va.pstf", "ra.vatu",
         "ta_virama_kha", "i.init", "ka_ka"]

# The lookups of one script, with each glyph name prefixed by the script (Deva's Ka is deva.ka). The lookups
# applied only from within others are declared outside any feature, so that no feature applies them directly.
LOOKUPS = """
lookup {s}_BLWF_YA {{ sub {ya} by {s}.ya.blwf; }} {s}_BLWF_YA;
lookup {s}_PREF_LA {{ sub {la} by {s}.la.pref; }} {s}_PREF_LA;
feature rphf {{ sub {s}.ra {s}.virama by {s}.reph; }} rphf;
feature akhn {{ sub {s}.ga {s}.virama by {s}.ga_virama; }} akhn;
feature rkrf {{ sub {s}.ga_virama by {s}.ga {s}.virama; }} rkrf;
feature blwf {{
    lookup {s}_BLWF_CONTEXT {{ sub {ya_marked} {s}.anusvara; }} {s}_BLWF_CONTEXT;
    lookup {s}_BLWF_CA {{ sub {s}.ca by {s}.ca.blwf; }} {s}_BLWF_CA;
}} blwf;
feature pref {{
    lookup {s}_PREF {{
        ignore sub {la_ignored} {s}.anusvara;
        sub {la_marked};
    }} {s}_PREF;
}} pref;
feature half {{
    lookup {s}_HALF_KA {{ sub {s}.ka {s}.virama by {s}.ka.half; }} {s}_HALF_KA;
    lookup {s}_HALF_KHA {{ sub {s}.kha by {s}.kha.half; }} {s}_HALF_KHA;
}} half;
feature pstf {{ sub {va} by {s}.va.pstf; }} pstf;
feature vatu {{ sub {ra} by {s}.ra.vatu; }} vatu;
feature cjct {{ sub {s}.ta {s}.virama {s}.kha by {s}.ta_virama_kha; }} cjct;
feature liga {{ sub {s}.ka {s}.ka by {s}.ka_ka; }} liga;
"""


def script_lookups(prefix, old):
    """LOOKUPS for a script, its below-base, pre-base-reordering, post-base and vatu forms made of the virama and the
    consonant in the order of the tags: after it with the old ones (the shaper moves a halant after the base there),
    before it with the new."""
    def pair(consonant):
        return ("{s}.%s {s}.virama" if old else "{s}.virama {s}.%s") % consonant

    def marked(consonant, lookup):
        first, second = pair(consonant).split()
        return "%s' lookup {s}_%s %s'" % (first, lookup, second)

    fields = dict(ya=pair("ya"), la=pair("la"), va=pair("va"), ra=pair("ra"), ya_marked=marked("ya", "BLWF_YA"),
                  la_marked=marked("la", "PREF_LA"), la_ignored=" ".join(g + "'" for g in pair("la").split()))
    fields = {key: value.format(s=prefix) for key, value in fields.items()}
    return LOOKUPS.format(s=prefix, **fields)


INIT_LOOKUP = "feature init {{ sub {s}.i by {s}.i.init; }} init;\n"


def glyph_names():
    names = [".notdef", "space"]
    for script in SCRIPTS:
        prefix = script.lower()
        names += ["%s.%s" % (prefix, role) for role in roles(script)]
        names += ["%s.%s" % (prefix, form) for form in FORMS if form != "i.init" or "i" in roles(script)]
    return names


def fea(old):
    """The feature file: every script's lookups, filed under every script's tag (each script's glyphs are its own)."""
    tags = [SCRIPTS[s][1 if old else 0] for s in SCRIPTS]
    lines = ["languagesystem DFLT dflt;"] + ["languagesystem %s dflt;" % tag for tag in tags]
    for script in SCRIPTS:
        prefix = script.lower()
        lines.append(script_lookups(prefix, old))
        if "i" in roles(script):
            lines.append(INIT_LOOKUP.format(s=prefix))
    return "\n".join(lines)


def build_font(old):
    from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
    from fontTools.fontBuilder import FontBuilder
    from fontTools.pens.ttGlyphPen import TTGlyphPen

    names = glyph_names()
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(names)
    cmap = {0x20: "space"}
    for script in SCRIPTS:
        cmap.update({u: "%s.%s" % (script.lower(), role) for role, u in roles(script).items()})
    fb.setupCharacterMap(cmap)
    # A width of each glyph's own, so that a glyph in the wrong place moves the others.
    advances = {name: 260 if name == "space" else 300 + 7 * (i % 61) for i, name in enumerate(names)}
    glyphs = {}
    for name in names:
        pen = TTGlyphPen(None)
        if name != "space":
            pen.moveTo((40, 0))
            pen.lineTo((40, 600))
            pen.lineTo((advances[name] - 40, 600))
            pen.lineTo((advances[name] - 40, 0))
            pen.closePath()
        glyphs[name] = pen.glyph()
    fb.setupGlyf(glyphs)
    fb.setupHorizontalMetrics({name: (advances[name], 0 if name == "space" else 40) for name in names})
    fb.setupHorizontalHeader(ascent=900, descent=-200)
    # Fixed timestamps keep the files the same from build to build.
    fb.setupHead(created=3880000000, modified=3880000000)
    fb.font.recalcTimestamp = False
    fb.setupNameTable({"familyName": "Cis Indic Test", "styleName": "Old" if old else "New"})
    fb.setupOS2(sTypoAscender=900, sTypoDescender=-200, usWinAscent=900, usWinDescent=200)
    fb.setupPost()
    addOpenTypeFeaturesFromString(fb.font, fea(old), tables=["GSUB"])
    return fb.font


def build(font_dir):
    for name, old in ((NEW, False), (OLD, True)):
        build_font(old).save(os.path.join(font_dir, name))
    return [NEW, OLD]


def texts(script):
    """
    The texts for a script, written in roles (K Ka, X Kha, G Ga, C Ca, T Ta, Y Ya, R Ra, L La, V Va, H virama, I the left
    matra, E the above one, A Aa, M the anusvara, F the dot reph, Z ZWJ, W ZWNJ); those with a role the script
    lacks are left out.
    """
    letters = {"K": "ka", "X": "kha", "G": "ga", "C": "ca", "T": "ta", "Y": "ya", "R": "ra", "L": "la", "V": "va",
               "H": "virama", "I": "i", "E": "e", "A": "aa", "M": "anusvara", "F": "dotreph"}
    joiners = {"Z": "‍", "W": "‌"}
    templates = [
        # Ya below the base only where its lookup is asked with its context; and when it doesn't form.
        "KHYM", "KHY", "KHYI", "KHYMA",
        # A reph, written with a ZWJ (which Telugu asks for) and without; Ra alone.
        "RHK", "RHZK", "RHKA", "RHKE", "RHKHLA", "RHKHZK", "RH", "RHKM",
        # Ca's below-base form before the base (with the new tags, in scripts where below-base forms apply there).
        "CHK", "CHKI",
        # A ZWNJ stops Kha's half form.
        "XWHK", "XHK", "XHZK",
        # A left matra alone, and with a vowel sign after it: no base.
        "I", "IA",
        # The virama multiplied out of a ligature is a halant again, and the left matra moves after it.
        "GHKI", "GHK",
        # La's pre-base-reordering form, formed and not (before the anusvara); moved after a halant and a joiner.
        "KHLA", "KHLIA", "KHLIM", "KHLM", "XHZKHLA", "XHKHLA", "KHXHLA", "KHXHLIA",
        # A half form the left matra moves after (or doesn't, in Malayalam and Tamil).
        "KHXI", "KHXIA",
        # A conjunct eating the base.
        "THXIA", "THXA", "THX",
        # Below-base Ra (vatu), post-base Va.
        "KHR", "KHRI", "KHV", "KHVHR", "KHVA",
        # Liga, which the shaper turns off.
        "KK",
        # Malayalam's dot reph.
        "FKHLA", "FKA", "FKHYA", "FK",
    ]
    have = roles(script)
    out = []
    for template in templates:
        if any(c in letters and letters[c] not in have for c in template):
            continue
        out.append("".join(joiners[c] if c in joiners else chr(have[letters[c]]) for c in template))
    if script == "Deva":
        # RRA, which the font lacks and the shaper doesn't decompose.
        out += ["ऱ", "ऱ्क"]
    return out
