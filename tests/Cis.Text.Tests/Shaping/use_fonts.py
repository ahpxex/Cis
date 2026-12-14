"""Builds UseTest.ttf and UseTest-Dev3.ttf, for make_shaping_reference.py: fonts whose lookups reach the steps of the
Universal Shaping Engine that real fonts leave alone, under the third version of the Indic tags, which sends Devanagari
and Malayalam to it.

The fonts are made here from nothing, so they carry no one else's license: a rectangle for each glyph, of a width of
its own. Both have the same glyphs and lookups; UseTest.ttf files them under dev3, dev2 and mlm3 (dev3 is chosen
over dev2), UseTest-Dev3.ttf under dev3 and mlm3 alone. Neither has GDEF. U+25CC is mapped, so broken syllables get
dotted circles; the joiners, CGJ and the variation selectors aren't, and shape as invisible spaces. Besides Devanagari
and Malayalam letters, the fonts map a character of each category of the shaper's that those scripts lack (finals,
medials, a pre-base vowel modifier, an invisible stacker, the sakot), which a Devanagari run takes all the same: the
categories are the characters', whatever the run's script.

The lookups, by feature (every lookup is filed under every script, but only the Devanagari and Malayalam glyphs have
them):
* ccmp: a form of Kha (so that a glyph is substituted before the reph form is asked for, and the shaper must forget
  that), and two-glyph forms of the prishthamatra (U+094E, a pre-base vowel) and of the pre-base vowel modifier, of
  which only the first piece moves (the modifier's tail also shows that a reph stops before the modifier).
* nukt: Ka and nukta into Qa; and Ca and Ka into a ligature, which can't form, as they are of two syllables.
* akhn: Ga and virama into a ligature, which rkrf multiplies back into the two, and the virama and Ta into a ligature
  (each leaves a virama glyph that is ligated, which the shaper doesn't take for a halant).
* rphf: a reph of Ra and virama, which moves to before the first glyph after the base; a form of the virama after
  Ya, which the shaper then takes for a repha in the middle of the syllable, not a halant; forms of the nukta and of
  a virama after that form (only the first glyph of a syllable that takes the form is a repha, the virama stays a
  halant); of the danda and of the final modifier U+00B2 (rephas of a symbol cluster and of a syllable that is no
  cluster, which stay where they are); and of Malayalam Na (a repha where it starts a syllable, but not after the dot
  reph, which alone takes the form in its syllable).
* pref: a pre-base form of the virama and La, which the shaper moves back as it moves a pre-base vowel (only the
  first of a syllable).
* cjct, before half in the lookup list: Ma, virama and Ba into a ligature, which forms before Ma's half form because
  the basic features apply together, in lookup order; and Ba and Ba into one, which can't form, as they are of two
  syllables.
* half: half forms of Ka and of Ma with virama.
* pres, before the topographical features in the lookup list: a ligature of two Pa, which the forms of their places
  in the run come before, a stage earlier.
* isol, init, medi, fina: forms of Pa, for its place in a run of syllables.
* dist (GPOS): a wider U sign, which the shaper zeroed as a mark before positioning, so it keeps the width dist gives.
"""

import os

FULL = "UseTest.ttf"
DEV3 = "UseTest-Dev3.ttf"

# The characters, by glyph name.
CHARACTERS = {
    "deva.ka": 0x0915, "deva.kha": 0x0916, "deva.ga": 0x0917, "deva.ca": 0x091A, "deva.ta": 0x0924, "deva.pa": 0x092A,
    "deva.ya": 0x092F, "deva.ra": 0x0930, "deva.la": 0x0932, "deva.nukta": 0x093C, "deva.aa": 0x093E, "deva.i": 0x093F,
    "deva.u": 0x0941, "deva.e": 0x0947, "deva.virama": 0x094D, "deva.pe": 0x094E, "deva.anusvara": 0x0902,
    "deva.danda": 0x0964, "deva.ba": 0x092C, "deva.ma": 0x092E, "deva.visarga": 0x0903, "deva.anudatta": 0x0952,
    "mlym.ka": 0x0D15, "mlym.na": 0x0D28, "mlym.aa": 0x0D3E, "mlym.e": 0x0D46, "mlym.virama": 0x0D4D,
    "mlym.dotreph": 0x0D4E,
    # A character of each category Devanagari lacks: final (above, below, post-base), final modifier (above, below,
    # post-base), medial (above, below, post-base, pre-base), pre-base vowel modifier, invisible stacker, sakot.
    "fabv": 0x1B03, "fblw": 0x1939, "fpst": 0x1930, "fmabv": 0x17CB, "fmblw": 0x0F35, "fmpst": 0x00B2,
    "mabv": 0xAA35, "mblw": 0x0A75, "mpst": 0xA9BE, "mpre": 0xAA34, "vmpre": 0x1C34, "stacker": 0x1BAB, "sakot": 0x1A60,
    "dottedcircle": 0x25CC, "space": 0x0020,
}

# The glyphs the lookups make.
FORMS = ["deva.kha.ccmp", "deva.pe.tail", "deva.qa", "deva.ca_ka", "deva.ga_virama", "deva.virama_ta", "deva.reph",
         "deva.virama.rphf", "deva.nukta.rphf", "deva.danda.rphf", "mlym.na.rphf", "deva.la.pref", "deva.ma_virama_ba",
         "deva.ka.half", "deva.ma.half", "deva.pa_pa", "deva.pa.isol", "deva.pa.init", "deva.pa.medi", "deva.pa.fina", "vmpre.tail",
         "fmpst.rphf", "deva.ba_ba"]

FEA = """
feature ccmp {
    sub deva.kha by deva.kha.ccmp;
    sub deva.pe by deva.pe deva.pe.tail;
    sub vmpre by vmpre vmpre.tail;
} ccmp;
feature nukt {
    sub deva.ka deva.nukta by deva.qa;
    sub deva.ca deva.ka by deva.ca_ka;
} nukt;
feature akhn {
    sub deva.ga deva.virama by deva.ga_virama;
    sub deva.virama deva.ta by deva.virama_ta;
} akhn;
feature rphf {
    sub deva.ra deva.virama by deva.reph;
    sub deva.ya deva.virama' by deva.virama.rphf;
    sub deva.nukta by deva.nukta.rphf;
    sub deva.nukta.rphf deva.virama' by deva.virama.rphf;
    sub deva.danda by deva.danda.rphf;
    sub mlym.na by mlym.na.rphf;
    sub fmpst by fmpst.rphf;
} rphf;
feature pref { sub deva.virama deva.la by deva.la.pref; } pref;
feature rkrf { sub deva.ga_virama by deva.ga deva.virama; } rkrf;
feature cjct {
    sub deva.ma deva.virama deva.ba by deva.ma_virama_ba;
    sub deva.ba deva.ba by deva.ba_ba;
} cjct;
feature half {
    sub deva.ka deva.virama by deva.ka.half;
    sub deva.ma deva.virama by deva.ma.half;
} half;
feature pres { sub deva.pa deva.pa by deva.pa_pa; } pres;
feature isol { sub deva.pa by deva.pa.isol; } isol;
feature init { sub deva.pa by deva.pa.init; } init;
feature medi { sub deva.pa by deva.pa.medi; } medi;
feature fina { sub deva.pa by deva.pa.fina; } fina;
feature dist { pos deva.u <0 0 100 0>; } dist;
"""


def fea(tags):
    lines = ["languagesystem DFLT dflt;"] + ["languagesystem %s dflt;" % tag for tag in tags]
    return "\n".join(lines) + FEA


def build_font(tags, style):
    from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
    from fontTools.fontBuilder import FontBuilder
    from fontTools.pens.ttGlyphPen import TTGlyphPen

    names = [".notdef"] + list(CHARACTERS) + FORMS
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(names)
    fb.setupCharacterMap({u: name for name, u in CHARACTERS.items()})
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
    fb.setupNameTable({"familyName": "Cis USE Test", "styleName": style})
    fb.setupOS2(sTypoAscender=900, sTypoDescender=-200, usWinAscent=900, usWinDescent=200)
    fb.setupPost()
    addOpenTypeFeaturesFromString(fb.font, fea(tags), tables=["GSUB", "GPOS"])
    return fb.font


def build(font_dir):
    build_font(["dev3", "dev2", "mlm3"], "Full").save(os.path.join(font_dir, FULL))
    build_font(["dev3", "mlm3"], "Dev3").save(os.path.join(font_dir, DEV3))
    return [FULL, DEV3]

