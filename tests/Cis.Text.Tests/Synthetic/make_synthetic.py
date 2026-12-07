"""Builds the small synthetic fonts that reach what the real test fonts never use.

Run from the repository root after changing it (then regenerate the reference data):

    python3 -I tests/Cis.Text.Tests/Synthetic/make_synthetic.py
    python3 -I tests/Cis.Text.Tests/Reference/make_reference.py

Valid fonts (checked against fontTools through the reference data):
  composites.ttf        components scaled, scaled per axis, by a 2x2 matrix, with scaled offsets, placed by point
                        matching, and nested
  cff-operators.otf     every path operator: flex and its variants, curve/line combinations with odd argument
                        counts, hint masks after implicit stems, a seac accent, div
  cff-seac-charset0.otf a seac accent resolved through charset format 0
  cff-seac-isoadobe.otf a seac accent resolved through the predefined ISOAdobe charset
  cid-fdselect0.otf     CID-keyed CFF with FDSelect format 0
  cff2-fdselect4.otf    CFF2 with FDSelect format 4
  cff2-vsindex.otf      CFF2 with two sets of variation data: a private DICT selecting one with vsindex and blending
                        its hint values, and charstrings that blend through it or switch with vsindex
  gvar-long.ttf         gvar deltas too large for 16 bits
  names-legacy.ttf      names only in Macintosh Roman and Unicode-platform records
  collection.ttc        two faces sharing tables
Fonts whose expected results the tests state themselves (fontTools cannot draw or map them):
  cff-arithmetic.otf    the Type 2 arithmetic and storage operators, random, and glyphs using reserved operators
  cff-fontmatrix.otf    a font matrix other than 1/unitsPerEm
  cmap-*.ttf            character maps in formats 0, 6 and 13, a symbol font, format 14 variation sequences, and
                        a face with only a Macintosh subtable
Malformed fonts, each aimed at one of the reader's limits:
  composite-cycle.ttf   composites that reference themselves and each other, and a chain nested too deep
  cff-recursion.otf     a subroutine that calls itself, and subroutines that fan out past the operation budget
  gvar-work.ttf         a composite whose components each apply thousands of variation tuples
  too-many-axes.ttf     129 variation axes
  fdselect-unknown.otf  an FDSelect in a format that does not exist
  cff2-no-fdselect.otf  a CFF2 font with several font dicts and no FDSelect
"""

import os
import sys

from fontTools.fontBuilder import FontBuilder
from fontTools.misc.psCharStrings import T2CharString
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTCollection, TTFont, newTable
from fontTools.ttLib.tables import otTables
from fontTools.ttLib.tables._c_m_a_p import CmapSubtable, cmap_format_14
from fontTools.ttLib.tables._g_l_y_f import GlyphComponent, Glyph
from fontTools.ttLib.tables.TupleVariation import TupleVariation

# fontTools stamps head.created and head.modified with this instead of the current time, so regenerating unchanged
# fonts changes no bytes.
os.environ["SOURCE_DATE_EPOCH"] = "0"

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "Cis.Testing", "Fonts")


def square(x0, y0, size):
    pen = TTGlyphPen(None)
    pen.moveTo((x0, y0))
    pen.lineTo((x0, y0 + size))
    pen.lineTo((x0 + size, y0 + size))
    pen.lineTo((x0 + size, y0))
    pen.closePath()
    return pen.glyph()


def blob():
    """A quadratic contour with consecutive off-curve points and one with no on-curve point at all."""
    pen = TTGlyphPen(None)
    pen.moveTo((100, 0))
    pen.qCurveTo((300, 0), (400, 200), (300, 400), (100, 400))
    pen.lineTo((50, 200))
    pen.closePath()
    pen.qCurveTo((500, 100), (600, 200), (500, 300), (400, 200), None)
    pen.closePath()
    return pen.glyph()


def component(name, x=0, y=0, transform=None, flags=0, points=None):
    c = GlyphComponent()
    c.glyphName = name
    c.flags = flags
    if points is not None:
        c.firstPt, c.secondPt = points
    else:
        c.x, c.y = x, y
    if transform is not None:
        c.transform = transform
    return c


def composite(*components):
    g = Glyph()
    g.numberOfContours = -1
    g.components = list(components)
    return g


def truetype(path, family, glyphs, cmap, metrics=None, post=True, measure=True):
    """Builds a TrueType font. Without measure, composites keep zero bounds (cycles cannot be measured)."""
    order = list(glyphs)
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap(cmap)
    if not measure:
        for glyph in glyphs.values():
            if glyph.isComposite():
                glyph.xMin = glyph.yMin = glyph.xMax = glyph.yMax = 0
            elif glyph.numberOfContours > 0:
                glyph.recalcBounds(None)
        fb.font.recalcBBoxes = False
    fb.setupGlyf(glyphs, calcGlyphBounds=measure)
    glyf = fb.font["glyf"]
    fb.setupHorizontalMetrics(metrics or {n: (600, getattr(glyf[n], "xMin", 0)) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": family, "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    if post:
        fb.setupPost()
    fb.save(path)
    return fb.font


def write_composites():
    glyphs = {
        ".notdef": Glyph(),
        "square": square(0, 0, 200),
        "blob": blob(),
        "scaled": composite(component("square", 50, 60, transform=[[0.5, 0], [0, 0.5]])),
        "scaledxy": composite(component("blob", 10, 20, transform=[[1.5, 0], [0, 0.75]])),
        "twobytwo": composite(component("square", 100, 0, transform=[[0.8, 0.3], [-0.2, 0.9]])),
        # ARGS_ARE_XY_VALUES plus SCALED_COMPONENT_OFFSET: the offset goes through the matrix too.
        "scaledoffset": composite(component("square", 100, 100, transform=[[0.5, 0], [0, 0.5]], flags=0x0800)),
        "nested": composite(component("scaled", 0, 0), component("twobytwo", 300, 50)),
        # The second square placed by point matching: its point 0 lands on the first one's point 2.
        "matched": composite(component("square", 0, 0, flags=0x0002), component("square", points=(2, 0))),
    }
    cmap = {ord("A") + i: n for i, n in enumerate(list(glyphs)[1:])}
    truetype(os.path.join(HERE, "composites.ttf"), "Cis Composites", glyphs, cmap)


def charstring(program, private=None, subrs=None):
    return T2CharString(program=program, private=private, globalSubrs=subrs or [])


def write_cff_operators():
    order = [".notdef", "flex", "hflex", "hflex1", "flex1", "curvelines", "linecurves", "vvhh", "alternating",
             "hinted", "divided", "A", "acute", "Aacute"]
    programs = {
        ".notdef": ["endchar"],
        "flex": [100, 100, "rmoveto", 50, 20, 50, 20, 50, 0, 50, -20, 50, -20, 50, 0, 50, "flex", 0, 100, "rlineto", "endchar"],
        "hflex": [100, 100, "rmoveto", 50, 60, 30, 60, 50, 60, 70, "hflex", 0, 100, "rlineto", "endchar"],
        "hflex1": [100, 100, "rmoveto", 50, 20, 60, 30, 70, 60, 50, -25, 40, "hflex1", 0, 100, "rlineto", "endchar"],
        "flex1": [100, 100, "rmoveto", 20, 50, 30, 60, 10, 70, 10, -70, 30, -60, 20, "flex1", -100, 0, "rlineto", "endchar"],
        "curvelines": [100, 100, "rmoveto", 10, 50, 40, 60, 50, 10, 10, -50, 40, -60, 50, -10, 30, 40, "rcurveline", "endchar"],
        "linecurves": [100, 100, "rmoveto", 50, 0, 0, 50, 30, 20, 40, 40, 10, 50, "rlinecurve", "endchar"],
        # Odd counts: vvcurveto and hhcurveto take a leading delta.
        "vvhh": [100, 100, "rmoveto", 15, 50, 30, 40, 60, 50, 20, 30, 40, "vvcurveto",
                 25, 40, 30, -20, 50, 40, 10, 20, 30, "hhcurveto", "endchar"],
        # Alternating curves with a final extra delta.
        "alternating": [100, 100, "rmoveto", 50, 30, 40, 60, 40, 50, -30, -40, 10, "hvcurveto",
                        60, 30, 40, 50, 20, "vhcurveto", "endchar"],
        # Stems, a hint mask that also declares implicit vertical stems, then a counter mask.
        "hinted": [10, 20, 100, 30, "hstemhm", 40, 50, "hintmask", bytes([0b11100000]), 100, 100, "rmoveto",
                   200, 0, "rlineto", 0, 200, "rlineto", "cntrmask", bytes([0b11000000]), -200, 0, "rlineto", "endchar"],
        "divided": [700, 7, "div", 100, "rmoveto", 300, 3, "div", 0, "rlineto", 0, 150, "rlineto", "endchar"],
        "A": [100, 0, "rmoveto", 200, 600, "rlineto", 200, -600, "rlineto", "endchar"],
        "acute": [250, 650, "rmoveto", 80, 120, "rlineto", -40, 10, "rlineto", "endchar"],
        # seac: base character A (standard code 65) with acute (code 194) offset by (50, 30).
        "Aacute": [50, 30, 65, 194, "endchar"],
    }
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord("a") + i: n for i, n in enumerate(order[1:])})
    fb.setupCFF("CisCffOperators", {"FullName": "Cis CFF Operators"}, {n: charstring(p) for n, p in programs.items()}, {})
    fb.setupHorizontalMetrics({n: (700, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "Cis CFF Operators", "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    fb.save(os.path.join(HERE, "cff-operators.otf"))


def write_cff_arithmetic():
    """Each glyph draws a 100-unit square whose position comes from an arithmetic operator (see the tests)."""
    tail = [0, 100, "rlineto", 100, 0, "rlineto", 0, -100, "rlineto", "endchar"]
    programs = {
        ".notdef": ["endchar"],
        "add": [30, 70, "add", 0, "rmoveto"] + tail,                           # x 100
        "sub": [300, 100, "sub", 0, "rmoveto"] + tail,                         # x 200
        "mul": [7, 30, "mul", 0, "rmoveto"] + tail,                            # x 210
        "neg": [-150, "neg", 0, "rmoveto"] + tail,                             # x 150
        "abs": [-120, "abs", 0, "rmoveto"] + tail,                             # x 120
        "sqrt": [10000, "sqrt", 0, "rmoveto"] + tail,                          # x 100
        "dup": [60, "dup", "rmoveto"] + tail,                                  # (60, 60)
        "exch": [10, 90, "exch", "rmoveto"] + tail,                            # (90, 10)
        "index": [30, 70, 1, "index", "add", "exch", "drop", 0, "rmoveto"] + tail,  # 30 70 30 → 30 100 → x 100
        "roll": [100, 200, 300, 3, 1, "roll", "drop", "drop", 0, "rmoveto"] + tail,  # 300 100 200 → x 300
        "ifelse": [111, 222, 5, 9, "ifelse", 0, "rmoveto"] + tail,             # 5 <= 9 → x 111
        "eq": [7, 7, "eq", 100, "mul", 0, "rmoveto"] + tail,                   # x 100
        "and": [1, 0, "and", 1, "or", 50, "mul", 0, "rmoveto"] + tail,         # (1 and 0) or 1 = 1 → x 50
        "not": [0, "not", 80, "mul", 0, "rmoveto"] + tail,                     # x 80
        "putget": [70, 3, "put", 3, "get", 0, "rmoveto"] + tail,               # x 70
        "drop": [10, 20, 30, "drop", "rmoveto"] + tail,                        # (10, 20)
        "random": ["random", 100, "mul", 0, "rmoveto"] + tail,                 # x in (0, 100]
    }
    # Glyphs that use reserved operators: plain 0, escaped 12 1 (vstem3 in Type 1), and CFF2's vsindex in CFF.
    raw = {"reserved": bytes([239, 0]), "reservedescape": bytes([239, 12, 1]), "vsindex": bytes([139, 15])}
    order = list(programs) + list(raw)
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord("a") + i: n for i, n in enumerate(order[1:])})
    charstrings = {n: charstring(p) for n, p in programs.items()}
    charstrings.update({n: T2CharString(bytecode=b) for n, b in raw.items()})
    fb.setupCFF("CisCffArithmetic", {"FullName": "Cis CFF Arithmetic"}, charstrings, {})
    fb.setupHorizontalMetrics({n: (500, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "Cis CFF Arithmetic", "styleName": "Regular"})
    fb.setupOS2()
    fb.setupPost()
    # fontTools cannot run these operators, so it must not measure the glyphs.
    fb.font.recalcBBoxes = False
    fb.save(os.path.join(HERE, "cff-arithmetic.otf"))


def write_cff_fontmatrix():
    """Charstrings in units of 1/20000 em in a 1000-unit font: outlines come out at 1/20 of their charstring size.

    The matrix entries are written as reals with negative exponents (5E-05), and the private DICT holds one with a
    positive exponent (2E3).
    """
    order = [".notdef", "square"]
    programs = {".notdef": ["endchar"], "square": [1000, 1000, "rmoveto", 0, 4000, "rlineto", 4000, 0, "rlineto", 0, -4000, "rlineto", "endchar"]}
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord("a"): "square"})
    fb.setupCFF("CisCffMatrix", {"FullName": "Cis CFF Matrix", "FontMatrix": [0.00005, 0, 0, 0.00005, 0, 0]},
                {n: charstring(p) for n, p in programs.items()}, {"BlueShift": 2000.0})
    fb.setupHorizontalMetrics({n: (500, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "Cis CFF Matrix", "styleName": "Regular"})
    fb.setupOS2()
    fb.setupPost()
    fb.save(os.path.join(HERE, "cff-fontmatrix.otf"))


def raw_top_dict_offset(path, tag, key):
    """The offset a top DICT operator holds, and the table's position in the file, read back from the saved font."""
    font = TTFont(path)
    top = font[tag].cff.topDictIndex[0]
    return top.rawDict.get(key), font.reader.tables[tag].offset


def cff_font(path, family, order, programs, cmap, private=None):
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap(cmap)
    fb.setupCFF(family.replace(" ", ""), {"FullName": family}, {n: charstring(p) for n, p in programs.items()}, private or {})
    fb.setupHorizontalMetrics({n: (700, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": family, "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    fb.save(path)


SEAC_PROGRAMS = {
    "A": [100, 0, "rmoveto", 200, 600, "rlineto", 200, -600, "rlineto", "endchar"],
    "acute": [250, 650, "rmoveto", 80, 120, "rlineto", -40, 10, "rlineto", "endchar"],
    # Base A (standard code 65) with the acute (code 194) moved by (50, 30).
    "Aacute": [50, 30, 65, 194, "endchar"],
}


def write_cff_seac_charsets():
    # Glyphs out of SID order, so no range is shorter than listing each glyph: fontTools writes format 0.
    order = [".notdef", "Aacute", "acute", "A"]
    path = os.path.join(HERE, "cff-seac-charset0.otf")
    cff_font(path, "Cis Seac Charset0", order, {".notdef": ["endchar"], **SEAC_PROGRAMS}, {0xC1: "Aacute", 0xB4: "acute", 0x41: "A"})
    offset, table = raw_top_dict_offset(path, "CFF ", "charset")
    with open(path, "rb") as file:
        data = file.read()
    assert offset > 2 and data[table + offset] == 0, "cff-seac-charset0.otf has no format 0 charset"

    # The first glyphs of the ISOAdobe charset in its own order: fontTools writes the predefined charset (offset 0).
    from fontTools.cffLib import cffISOAdobeStrings
    order = list(cffISOAdobeStrings[: cffISOAdobeStrings.index("Aacute") + 1])
    programs = {name: ["endchar"] for name in order}
    programs.update(SEAC_PROGRAMS)
    path = os.path.join(HERE, "cff-seac-isoadobe.otf")
    cff_font(path, "Cis Seac ISOAdobe", order, programs, {0xC1: "Aacute", 0xB4: "acute", 0x41: "A"})
    offset, _ = raw_top_dict_offset(path, "CFF ", "charset")
    assert offset == 0, "cff-seac-isoadobe.otf does not use the predefined charset"


def weight_axis(font, minimum=100, default=400, maximum=900):
    from fontTools.ttLib.tables._f_v_a_r import Axis
    fvar = newTable("fvar")
    axis = Axis()
    axis.axisTag, axis.minValue, axis.defaultValue, axis.maxValue, axis.axisNameID = "wght", minimum, default, maximum, 256
    fvar.axes, fvar.instances = [axis], []
    font["fvar"] = fvar
    font["name"].setName("Weight", 256, 3, 1, 0x409)


def write_cff2_vsindex():
    from fontTools.cffLib import VarStoreData
    from fontTools.varLib.builder import buildVarData, buildVarRegionList, buildVarStore

    tail = [0, 100, "rlineto", 100, 0, "rlineto", 0, -100, "rlineto"]
    programs = {
        ".notdef": [],
        # The private DICT selects data 1 (regions heavy and light): x = 100 + 50 heavy - 30 light.
        "inherited": [100, 50, -30, 1, "blend", 100, "rmoveto"] + tail,
        # Switches to data 0 (heavy only): y = 100 + 80 heavy.
        "switched": [0, "vsindex", 100, 100, 80, 1, "blend", "rmoveto"] + tail,
        "plain": [200, 200, "rmoveto"] + tail,
    }
    order = list(programs)
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord("a") + i: n for i, n in enumerate(order[1:])})
    fb.setupCFF2({n: charstring(p) for n, p in programs.items()},
                 fdArrayList=[{"vsindex": 1, "BlueValues": [[-10, 2, 1], [0, 0, 0], [500, 10, -5], [510, 10, -5]]}])
    fb.setupHorizontalMetrics({n: (500, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "Cis CFF2 VsIndex", "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    weight_axis(fb.font)
    regions = buildVarRegionList([{"wght": (0, 1, 1)}, {"wght": (-1, -1, 0)}], ["wght"])
    store = VarStoreData(otVarStore=buildVarStore(regions, [buildVarData([0], None, optimize=False), buildVarData([0, 1], None, optimize=False)]))
    top = fb.font["CFF2"].cff.topDictIndex[0]
    top.VarStore = store
    for font_dict in top.FDArray:
        font_dict.Private.vstore = store
    fb.font.recalcBBoxes = False
    fb.save(os.path.join(HERE, "cff2-vsindex.otf"))


def write_gvar_long():
    """A square whose far corner and advance move by 40000 units at the heaviest weight: 32-bit deltas."""
    glyphs = {".notdef": Glyph(), "square": square(0, 0, 100)}
    font = truetype(os.path.join(HERE, "gvar-long.ttf"), "Cis Gvar Long", glyphs, {0x41: "square"})
    weight_axis(font)
    gvar = newTable("gvar")
    gvar.version, gvar.reserved = 1, 0
    deltas = [(0, 0), (0, 0), (40000, 40000), (0, 0), (0, 0), (40000, 0), (0, 0), (0, 0)]
    gvar.variations = {".notdef": [], "square": [TupleVariation({"wght": (0, 1, 1)}, deltas)]}
    font["gvar"] = gvar
    path = os.path.join(HERE, "gvar-long.ttf")
    font.save(path)
    data = TTFont(path).reader["gvar"]
    assert any(b & 0xC0 == 0xC0 for b in data), "gvar-long.ttf has no 32-bit delta run"


def write_names_legacy():
    """Names only on the Macintosh (Roman, with accented letters) and Unicode platforms, none on Windows."""
    glyphs = {".notdef": Glyph(), "square": square(0, 0, 100)}
    path = os.path.join(HERE, "names-legacy.ttf")
    font = truetype(path, "Cis Legacy", glyphs, {0x41: "square"})
    name = newTable("name")
    name.names = []
    name.setName("Cis Légère", 1, 1, 0, 0)
    name.setName("Cis Légère Régulier", 4, 1, 0, 0)
    name.setName("CisLegere-Regular", 6, 1, 0, 0)
    name.setName("Régulier", 2, 0, 3, 0)
    font["name"] = name
    font.save(path)


def write_fdselect_unknown():
    """cid-fdselect0.otf with its FDSelect format byte changed to 5."""
    source = os.path.join(HERE, "cid-fdselect0.otf")
    offset, table = raw_top_dict_offset(source, "CFF ", "FDSelect")
    with open(source, "rb") as file:
        data = bytearray(file.read())
    assert data[table + offset] == 0
    data[table + offset] = 5
    with open(os.path.join(HERE, "fdselect-unknown.otf"), "wb") as file:
        file.write(data)


def write_cff2_no_fdselect():
    font = TTFont(os.path.join(HERE, "cff2-fdselect4.otf"))
    top = font["CFF2"].cff.topDictIndex[0]
    assert len(top.FDArray) > 1, "cff2-fdselect4.otf has a single font dict"
    # Attributes decompile lazily from rawDict: load it, then drop both.
    _ = top.FDSelect
    del top.FDSelect
    del top.rawDict["FDSelect"]
    font.recalcBBoxes = False
    path = os.path.join(HERE, "cff2-no-fdselect.otf")
    font.save(path)
    offset, _ = raw_top_dict_offset(path, "CFF2", "FDSelect")
    assert offset is None, "cff2-no-fdselect.otf kept its FDSelect"


def subset(source, text, path, fdselect_format):
    options = Options()
    options.layout_features = []
    options.notdef_outline = True
    font = TTFont(os.path.join(FONTS, source))
    subsetter = Subsetter(options)
    subsetter.populate(text=text)
    subsetter.subset(font)
    tag = "CFF2" if "CFF2" in font else "CFF "
    top = font[tag].cff.topDictIndex[0]
    top.FDSelect.format = fdselect_format
    font.save(path)
    check = TTFont(path)
    assert check[tag].cff.topDictIndex[0].FDSelect.format == fdselect_format, f"{path} kept another FDSelect format"


def write_cmaps():
    glyphs = {".notdef": Glyph(), "a": square(0, 0, 100), "b": square(0, 0, 200), "c": square(0, 0, 300)}
    order = list(glyphs)

    def build(name, subtables):
        font = truetype(os.path.join(HERE, name), "Cis " + name, glyphs, {0x41: "a"})
        table = newTable("cmap")
        table.tableVersion = 0
        table.tables = subtables
        font["cmap"] = table
        font.save(os.path.join(HERE, name))

    def subtable(fmt, platform, encoding, mapping):
        sub = CmapSubtable.newSubtable(fmt)
        sub.platformID, sub.platEncID, sub.language = platform, encoding, 0
        sub.cmap = mapping
        return sub

    build("cmap-format0.ttf", [subtable(0, 3, 1, {0x41: "a", 0x42: "b", 0xE9: "c"})])
    build("cmap-format6.ttf", [subtable(6, 3, 1, {0x30: "a", 0x31: "b", 0x33: "c"})])
    build("cmap-format13.ttf", [subtable(13, 3, 10, {**{c: "a" for c in range(0x4E00, 0x4E10)}, **{c: "b" for c in range(0x1F600, 0x1F608)}})])
    build("cmap-symbol.ttf", [subtable(4, 3, 0, {0xF041: "a", 0xF042: "b"})])
    variations = cmap_format_14(14)
    variations.platformID, variations.platEncID, variations.language = 0, 5, 0xFF
    # U+845B with VS17 has its own glyph; with VS18 it uses the default mapping.
    variations.cmap = {}
    # U+8FBA with VS17 has one too, after U+845B in the same list.
    variations.uvsDict = {0xE0100: [(0x845B, "c"), (0x8FBA, "a")], 0xE0101: [(0x845B, None)]}
    build("cmap-format14.ttf", [subtable(4, 3, 1, {0x845B: "a", 0x8FBA: "b", 0x41: "b"}), variations])
    # Only a Macintosh subtable, which the reader does not use: the face maps nothing.
    build("cmap-mac-only.ttf", [subtable(6, 1, 0, {0x41: "a", 0x42: "b"})])
    _ = order


def write_collection():
    first = TTFont(os.path.join(HERE, "composites.ttf"))
    second = TTFont(os.path.join(HERE, "cmap-format6.ttf"))
    collection = TTCollection()
    collection.fonts = [first, second]
    collection.save(os.path.join(HERE, "collection.ttc"), shareTables=True)


def write_composite_cycle():
    glyphs = {
        ".notdef": Glyph(),
        "square": square(0, 0, 100),
        "self": composite(component("self", 10, 0)),
        "ping": composite(component("pong", 10, 0)),
        "pong": composite(component("ping", 10, 0)),
    }
    # A chain of composites, each wrapping the previous: level 1 wraps the square.
    previous = "square"
    for level in range(1, 19):
        name = f"level{level}"
        glyphs[name] = composite(component(previous, 1, 0))
        previous = name
    font = truetype(os.path.join(HERE, "composite-cycle.ttf"), "Cis Composite Cycle", glyphs, {0x41: "square"}, post=False, measure=False)
    _ = font


def write_cff_recursion():
    # Local subroutines are called with a bias of 107: index i is called as i - 107.
    subrs = [
        T2CharString(program=[-107, "callsubr", "return"]),               # 0 calls itself
        T2CharString(program=[-105, "callsubr", -105, "callsubr", -105, "callsubr", -105, "callsubr", "return"]),  # 1 fans out to 2
    ]
    # 2..10 each call the next four times; 11 returns.
    for level in range(2, 11):
        nxt = level + 1 - 107
        subrs.append(T2CharString(program=[nxt, "callsubr"] * 4 + ["return"]))
    subrs.append(T2CharString(program=["return"]))
    programs = {
        ".notdef": ["endchar"],
        "square": [100, 100, "rmoveto", 0, 100, "rlineto", 100, 0, "rlineto", "endchar"],
        "recursive": [100, 100, "rmoveto", -107, "callsubr", "endchar"],
        "fanout": [100, 100, "rmoveto", -106, "callsubr", "endchar"],
    }
    order = list(programs)
    fb = FontBuilder(1000, isTTF=False)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({ord("a") + i: n for i, n in enumerate(order[1:])})
    fb.setupCFF("CisCffRecursion", {"FullName": "Cis CFF Recursion"}, {n: charstring(p) for n, p in programs.items()}, {})
    private = fb.font["CFF "].cff.topDictIndex[0].Private
    from fontTools.cffLib import SubrsIndex
    index = SubrsIndex()
    for s in subrs:
        index.append(s)
    private.Subrs = index
    for cs in fb.font["CFF "].cff.topDictIndex[0].CharStrings.values():
        cs.private = private
    fb.setupHorizontalMetrics({n: (500, 0) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "Cis CFF Recursion", "styleName": "Regular"})
    fb.setupOS2()
    fb.setupPost()
    # Measuring would run the recursion.
    fb.font.recalcBBoxes = False
    fb.save(os.path.join(HERE, "cff-recursion.otf"))


def write_gvar_work():
    """A composite of 1024 copies of a small glyph that has 2000 variation tuples on one axis.

    The small glyph alone is well within the budget; the composite would apply its tuples 1024 times over.
    """
    pen = TTGlyphPen(None)
    pen.moveTo((0, 0))
    for i in range(1, 12):
        pen.lineTo((i * 10, (i % 2) * 10))
    pen.closePath()
    small = pen.glyph()
    copies = composite(*[component("small", 0, 0) for _ in range(1024)])
    glyphs = {".notdef": Glyph(), "small": small, "copies": composite(component("small", 0, 0))}
    font = truetype(os.path.join(HERE, "gvar-work.ttf"), "Cis Gvar Work", glyphs, {0x41: "small", 0x42: "copies"})
    font["glyf"]["copies"] = copies
    fvar = newTable("fvar")
    axis = otTables.Axis() if hasattr(otTables, "Axis") else None
    from fontTools.ttLib.tables._f_v_a_r import Axis
    axis = Axis()
    axis.axisTag, axis.minValue, axis.defaultValue, axis.maxValue, axis.axisNameID = "wght", 100, 400, 900, 256
    fvar.axes, fvar.instances = [axis], []
    font["fvar"] = fvar
    font["name"].setName("Weight", 256, 3, 1, 0x409)
    gvar = newTable("gvar")
    gvar.version, gvar.reserved = 1, 0
    count = len(small.coordinates) + 4
    # Tuples peak at distinct positions so none can be merged; zero deltas keep the file small.
    tuples = [TupleVariation({"wght": (0, (i + 1) / 2001, 1)}, [(0, 0)] * count) for i in range(2000)]
    gvar.variations = {".notdef": [], "small": tuples, "copies": []}
    font["gvar"] = gvar
    font.save(os.path.join(HERE, "gvar-work.ttf"))


def write_too_many_axes():
    """A variable font with one axis more than the reader accepts."""
    from fontTools.ttLib.tables._f_v_a_r import Axis
    font = TTFont(os.path.join(HERE, "composites.ttf"))
    fvar = newTable("fvar")
    fvar.axes, fvar.instances = [], []
    for i in range(129):
        axis = Axis()
        axis.axisTag, axis.minValue, axis.defaultValue, axis.maxValue, axis.axisNameID = f"X{i:03d}", 0, 0, 1, 256
        fvar.axes.append(axis)
    font["fvar"] = fvar
    font["name"].setName("Axis", 256, 3, 1, 0x409)
    font.save(os.path.join(HERE, "too-many-axes.ttf"))


def main():
    write_composites()
    write_cff_operators()
    write_cff_arithmetic()
    write_cff_fontmatrix()
    write_cff_seac_charsets()
    write_cff2_vsindex()
    write_gvar_long()
    write_names_legacy()
    subset("NotoSansCJKsc-Subset.otf", "永国A", os.path.join(HERE, "cid-fdselect0.otf"), 0)
    subset("NotoSansCJKsc-VF-Subset.otf", "永国A", os.path.join(HERE, "cff2-fdselect4.otf"), 4)
    write_cmaps()
    write_collection()
    write_composite_cycle()
    write_cff_recursion()
    write_gvar_work()
    write_too_many_axes()
    write_fdselect_unknown()
    write_cff2_no_fdselect()
    for name in sorted(os.listdir(HERE)):
        if name.endswith((".ttf", ".otf", ".ttc")):
            print(f"{name}: {os.path.getsize(os.path.join(HERE, name))} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
