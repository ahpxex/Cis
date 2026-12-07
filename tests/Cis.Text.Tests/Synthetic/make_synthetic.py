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
  instances.ttc         a static face and two variable ones whose named instances have PostScript names, as system
                        collections hold them (subsets of the test fonts)
  colr.ttf              COLR version 0 layers next to every static version 1 paint: layer lists (shared between
                        glyphs), solid fills, linear, radial and sweep gradients in each extend mode, every transform,
                        all 28 composite modes, color glyphs drawn from others, foreground colors, clip boxes
  colr-variable.ttf     every variable version 1 paint and a variable clip box, through a DeltaSetIndexMap that
                        stores the deltas out of order
  colr-variable-nomap.ttf the same deltas in order, with no map: the paints' indices name the deltas directly
  sbix.ttf              bitmap glyphs in two strikes with different colors: placed by their origin offsets, by the
                        corner of their outline's bounds, through dupe records (chained and cyclic), mirrored
                        through a flip record, in only one strike, and in forms that cannot be drawn (JPEG data, a
                        corrupt PNG, with and without an outline to fall back on)
  match-*.ttf           the faces of two families for font matching: "Cis Match", static faces of several weights,
                        widths and styles, and "Cis Match Variable", a roman with weight, width, optical size and
                        slant axes (and a named instance) and an italic with a weight axis
  symbols.ttf           plain glyphs for emoji (and a text-default heart and smile), to tell emoji presentation from
                        text presentation in fallback
Fonts whose expected results the tests state themselves (fontTools cannot draw or map them):
  cff-arithmetic.otf    the Type 2 arithmetic and storage operators, random, and glyphs using reserved operators
  cff-fontmatrix.otf    a font matrix other than 1/unitsPerEm
  cmap-*.ttf            character maps in formats 0, 6, 10 and 13, symbol fonts (plain and for legacy code pages),
                        format 14 variation sequences, Macintosh subtables, faces with several subtables to choose
                        from or whose preferred ones are malformed, and a version that isn't read
Malformed fonts, each aimed at one of the reader's limits:
  composite-cycle.ttf   composites that reference themselves and each other, and a chain nested too deep
  cff-recursion.otf     a subroutine that calls itself, and subroutines that fan out past the operation budget
  gvar-work.ttf         a composite whose components each apply thousands of variation tuples
  too-many-axes.ttf     129 variation axes
  fdselect-unknown.otf  an FDSelect in a format that does not exist
  cff2-no-fdselect.otf  a CFF2 font with several font dicts and no FDSelect
  colr-malformed.ttf    color glyphs that are malformed one way each (cycles, nesting too deep, paint graphs that
                        fan out past the visit budget, palette indices, offsets and glyph IDs out of range, an
                        unusable clip box) next to ones at the limits that draw, and paints with formats, composite
                        modes and extend modes that do not exist yet, which draw what COLR says they draw
"""

import os
import struct
import sys

from fontTools.fontBuilder import FontBuilder
from fontTools.misc.psCharStrings import T2CharString
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTCollection, TTFont, newTable
from fontTools.ttLib.tables.DefaultTable import DefaultTable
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
    # Only a Mac OS Roman subtable, which maps ASCII as it is.
    build("cmap-mac-only.ttf", [subtable(6, 1, 0, {0x41: "a", 0x42: "b"})])

    def compiled(fmt, platform, encoding, mapping):
        font = TTFont(os.path.join(HERE, "cmap-format0.ttf"))
        return subtable(fmt, platform, encoding, mapping).compile(font)

    def trimmed32(start, gids):
        """Format 10, which fontTools doesn't write."""
        body = struct.pack(">II", start, len(gids)) + b"".join(struct.pack(">H", g) for g in gids)
        return struct.pack(">HHII", 10, 0, 12 + len(body), 0) + body

    def groups(fmt, ranges, count=None):
        body = b"".join(struct.pack(">III", *r) for r in ranges)
        return struct.pack(">HHIII", fmt, 0, 16 + len(body), 0, len(ranges) if count is None else count) + body

    def build_raw(name, records, version=0, page=None):
        """A cmap assembled from subtable bytes, its records sorted as the format requires; an OS/2 table of version 0
        naming a Windows 3.1 code page, if given."""
        font = truetype(os.path.join(HERE, name), "Cis " + name, glyphs, {0x41: "a"})
        records = sorted(records, key=lambda r: r[:2])
        data = struct.pack(">HH", version, len(records))
        offset = 4 + 8 * len(records)
        tail = b""
        for platform, encoding, sub in records:
            # A subtable given as an int is an offset outside the table.
            data += struct.pack(">HHI", platform, encoding, sub if isinstance(sub, int) else offset + len(tail))
            if not isinstance(sub, int):
                tail += sub
        raw = DefaultTable("cmap")
        raw.data = data + tail
        font["cmap"] = raw
        if page is not None:
            font["OS/2"].version = 0
            font["OS/2"].fsSelection = page | 0x40
        font.save(os.path.join(HERE, name))

    # Mac OS Roman: bytes 0xD2 and 0xA5 are U+201C and U+2022.
    build_raw("cmap-macroman.ttf", [(1, 0, compiled(0, 1, 0, {0x41: "a", 0xD2: "b", 0xA5: "c"}))])
    # Another Mac encoding (Turkish), read for ASCII only.
    build_raw("cmap-mac-other.ttf", [(1, 35, compiled(0, 1, 35, {0x41: "a", 0xD2: "b"}))])
    # Symbol fonts for legacy Arabic code pages: Arabic letters at the private-use codes HarfBuzz knows them by.
    build_raw("cmap-symbol-simplified-arabic.ttf", [(3, 0, compiled(4, 3, 0, {0xF141: "a", 0xF14A: "b", 0x41: "c"}))], page=0xB200)
    build_raw("cmap-symbol-traditional-arabic.ttf", [(3, 0, compiled(4, 3, 0, {0xF241: "a", 0xF24C: "b"}))], page=0xB300)
    # A symbol font for another code page (Hebrew): read as it is, without moving bytes to U+F000.
    build_raw("cmap-symbol-other-page.ttf", [(3, 0, compiled(4, 3, 0, {0xF041: "a", 0x42: "b"}))], page=0xB100)
    # A symbol subtable is preferred over Unicode ones; full-repertoire Windows Unicode over the others.
    build_raw("cmap-preference.ttf", [(0, 3, compiled(4, 0, 3, {0x41: "a"})), (3, 0, compiled(4, 3, 0, {0x41: "b"})),
                                      (3, 1, compiled(4, 3, 1, {0x41: "c"}))])
    build_raw("cmap-full-repertoire.ttf", [(0, 4, groups(12, [(0x41, 0x41, 1)])), (3, 1, compiled(4, 3, 1, {0x41: "b"})),
                                           (3, 10, groups(12, [(0x41, 0x41, 3)]))])
    build_raw("cmap-format10.ttf", [(3, 10, trimmed32(0x1F600, [1, 0, 2]))])
    # The preferred subtables don't hold together (groups past the end, an offset outside the table): the next one maps.
    build_raw("cmap-broken.ttf", [(0, 3, compiled(4, 0, 3, {0x41: "a"})), (3, 1, groups(12, [(0x41, 0x41, 2)], count=1000)),
                                  (3, 10, 1 << 20)])
    # A version HarfBuzz doesn't read: nothing maps.
    build_raw("cmap-version1.ttf", [(3, 1, compiled(4, 3, 1, {0x41: "a"}))], version=1)
    _ = order


def write_collection():
    first = TTFont(os.path.join(HERE, "composites.ttf"))
    second = TTFont(os.path.join(HERE, "cmap-format6.ttf"))
    collection = TTCollection()
    collection.fonts = [first, second]
    collection.save(os.path.join(HERE, "collection.ttc"), shareTables=True)


def write_instance_collection():
    def small(source, text):
        options = Options()
        options.layout_features = []
        options.notdef_outline = True
        # Every name, so the named instances keep theirs.
        options.name_IDs = ["*"]
        font = TTFont(os.path.join(FONTS, source))
        subsetter = Subsetter(options)
        subsetter.populate(text=text)
        subsetter.subset(font)
        return font

    collection = TTCollection()
    collection.fonts = [
        small("SourceSans3-Subset.otf", "Aa"),
        small("NotoSans-VF-Subset.ttf", "Aa"),
        small("NotoSansCJKsc-VF-Subset.otf", "永A"),
    ]
    path = os.path.join(HERE, "instances.ttc")
    collection.save(path)
    check = TTCollection(path)
    names = [instance.postscriptNameID for font in check.fonts[1:] for instance in font["fvar"].instances]
    assert names and all(name != 0xFFFF for name in names), "the named instances lost their PostScript names"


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
    # 2..9 each call the next four times; 10 returns. That is ten levels, as deep as charstrings may nest, and 4^9
    # calls of the last one: within the nesting limit but past the operation budget.
    for level in range(2, 10):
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


# ---- COLR ----------------------------------------------------------------------------------------------------

# Palette 0, then palette 1 with the same entries in other colors. Entry 3 is translucent.
COLR_PALETTES = [
    [(0.9, 0.1, 0.1, 1.0), (0.1, 0.7, 0.2, 1.0), (0.1, 0.3, 0.9, 1.0), (1.0, 0.8, 0.0, 0.5)],
    [(0.2, 0.2, 0.2, 1.0), (0.5, 0.5, 0.5, 1.0), (0.8, 0.8, 0.8, 1.0), (0.0, 0.0, 0.0, 0.25)],
]
FOREGROUND = 0xFFFF


def triangle():
    pen = TTGlyphPen(None)
    pen.moveTo((100, 0))
    pen.lineTo((500, 0))
    pen.lineTo((300, 600))
    pen.closePath()
    return pen.glyph()


def colr_font(path, family, color_glyphs, clip_boxes=None, variable=None):
    """A font of three outlines (square, blob, triangle) and the given color glyphs, each drawn from them.

    variable is None for a static font, else (VarStore, DeltaSetIndexMap or None) for a font with a weight axis.
    """
    glyphs = {".notdef": Glyph(), "square": square(100, 0, 500), "blob": blob(), "triangle": triangle()}
    for name in color_glyphs:
        glyphs[name] = Glyph()
    order = list(glyphs)
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({0x41 + i: name for i, name in enumerate(order[1:])})
    fb.setupGlyf(glyphs)
    glyf = fb.font["glyf"]
    fb.setupHorizontalMetrics({n: (600, getattr(glyf[n], "xMin", 0)) for n in order})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": family, "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    fb.setupCPAL(COLR_PALETTES)
    if variable is None:
        fb.setupCOLR(color_glyphs, clipBoxes=clip_boxes, allowLayerReuse=True)
    else:
        weight_axis(fb.font)
        store, index_map = variable
        fb.setupCOLR(color_glyphs, version=1, varStore=store, varIndexMap=index_map, clipBoxes=clip_boxes)
    fb.save(path)


def glyph(name, paint):
    return {"Format": otTables.PaintFormat.PaintGlyph, "Glyph": name, "Paint": paint}


def layers(*paints):
    return {"Format": otTables.PaintFormat.PaintColrLayers, "Layers": list(paints)}


def solid(index, alpha=1.0):
    return {"Format": otTables.PaintFormat.PaintSolid, "PaletteIndex": index, "Alpha": alpha}


def color_line(extend, *stops):
    return {"Extend": extend, "ColorStop": [{"StopOffset": o, "PaletteIndex": i, "Alpha": a} for o, i, a in stops]}


# Stops out of order, outside 0..1, one with the foreground, and two at one offset.
STOPS = [(0.8, 2, 1.0), (0.0, 0, 1.0), (0.4, FOREGROUND, 0.75), (0.4, 1, 1.0), (1.2, 3, 1.0)]


def write_colr():
    F = otTables.PaintFormat
    linear = lambda extend: glyph("square", {
        "Format": F.PaintLinearGradient, "ColorLine": color_line(extend, *STOPS),
        "x0": 100, "y0": 100, "x1": 500, "y1": 300, "x2": 200, "y2": 500})
    radial = lambda extend: glyph("blob", {
        "Format": F.PaintRadialGradient, "ColorLine": color_line(extend, *STOPS),
        "x0": 250, "y0": 200, "r0": 20, "x1": 350, "y1": 250, "r1": 200})
    sweep = lambda extend: glyph("square", {
        "Format": F.PaintSweepGradient, "ColorLine": color_line(extend, *STOPS),
        "centerX": 350, "centerY": 250, "startAngle": 30, "endAngle": 270})
    inner = glyph("triangle", solid(1))
    transforms = {
        "transform": {"Format": F.PaintTransform, "Paint": inner,
                      "Transform": {"xx": 0.5, "yx": 0.25, "xy": -0.125, "yy": 1.5, "dx": 30, "dy": -40}},
        "translate": {"Format": F.PaintTranslate, "Paint": inner, "dx": 120, "dy": -80},
        "scale": {"Format": F.PaintScale, "Paint": inner, "scaleX": 0.5, "scaleY": -1.25},
        "scale_center": {"Format": F.PaintScaleAroundCenter, "Paint": inner, "scaleX": 1.5, "scaleY": 0.75, "centerX": 300, "centerY": 200},
        "scale_uniform": {"Format": F.PaintScaleUniform, "Paint": inner, "scale": 0.625},
        "scale_uniform_center": {"Format": F.PaintScaleUniformAroundCenter, "Paint": inner, "scale": 1.75, "centerX": 300, "centerY": 200},
        "rotate": {"Format": F.PaintRotate, "Paint": inner, "angle": 30},
        "rotate_center": {"Format": F.PaintRotateAroundCenter, "Paint": inner, "angle": -135, "centerX": 300, "centerY": 200},
        "skew": {"Format": F.PaintSkew, "Paint": inner, "xSkewAngle": 20, "ySkewAngle": -10},
        "skew_center": {"Format": F.PaintSkewAroundCenter, "Paint": inner, "xSkewAngle": -30, "ySkewAngle": 15, "centerX": 300, "centerY": 200},
    }
    shared = [glyph("square", solid(0)), glyph("blob", solid(3, 0.5))]
    composites = [
        {"Format": F.PaintComposite, "CompositeMode": mode,
         "SourcePaint": glyph("blob", solid(mode % 4, 0.75)), "BackdropPaint": glyph("square", solid((mode + 1) % 4))}
        for mode in range(28)
    ]
    color_glyphs = {
        # Version 0: layers of outlines, one in the foreground color.
        "v0": [("square", 0), ("blob", 3), ("triangle", FOREGROUND)],
        "v0_single": [("triangle", 2)],
        "v0_last": [("blob", 1), ("square", 2)],
        "solid": glyph("square", solid(2, 0.5)),
        "foreground": glyph("blob", solid(FOREGROUND, 0.6)),
        "linear_pad": linear(0), "linear_repeat": linear(1), "linear_reflect": linear(2),
        "radial_pad": radial(0), "radial_repeat": radial(1), "radial_reflect": radial(2),
        "sweep_pad": sweep(0), "sweep_repeat": sweep(1), "sweep_reflect": sweep(2),
        # Two glyphs whose layer lists share their first two layers.
        "layers": layers(*shared, glyph("triangle", solid(2))),
        "layers_shared": layers(*shared, glyph("triangle", solid(1))),
        "composites": layers(*composites),
        # A color glyph drawn from another, moved; and one drawing a glyph clipped by another glyph's outline.
        "colr_glyph": {"Format": F.PaintTranslate, "dx": 50, "dy": 25, "Paint": {"Format": F.PaintColrGlyph, "Glyph": "solid"}},
        "nested_clip": glyph("triangle", glyph("blob", solid(0))),
    }
    for name, paint in transforms.items():
        color_glyphs[name] = paint

    # Gradients with hard stops between opaque colors (two stops at each offset): what they draw depends on
    # geometry alone, not on the space colors interpolate in, so a renderer that interpolates differently still
    # draws the same picture (Reference/render_colr.py compares them with a browser's).
    hard = lambda extend: color_line(extend, (0, 0, 1.0), (0.25, 0, 1.0), (0.25, 1, 1.0), (0.6, 1, 1.0), (0.6, 2, 1.0), (1, 2, 1.0))
    for extend, extend_name in ((0, "pad"), (1, "repeat"), (2, "reflect")):
        color_glyphs[f"hard_linear_{extend_name}"] = glyph("square", {
            "Format": F.PaintLinearGradient, "ColorLine": hard(extend),
            "x0": 250, "y0": 150, "x1": 400, "y1": 250, "x2": 200, "y2": 400})
        # Concentric, a focal point inside the outer circle, and circles apart (a cone, transparent outside it).
        for kind, (x0, y0, r0, x1, y1, r1) in (("concentric", (350, 250, 40, 350, 250, 160)),
                                                ("focal", (280, 200, 0, 350, 250, 180)),
                                                ("cone", (200, 150, 30, 450, 300, 90))):
            color_glyphs[f"hard_radial_{kind}_{extend_name}"] = glyph("square", {
                "Format": F.PaintRadialGradient, "ColorLine": hard(extend),
                "x0": x0, "y0": y0, "r0": r0, "x1": x1, "y1": y1, "r1": r1})
        color_glyphs[f"hard_sweep_{extend_name}"] = glyph("square", {
            "Format": F.PaintSweepGradient, "ColorLine": hard(extend),
            "centerX": 330, "centerY": 230, "startAngle": 30, "endAngle": 200})
    # Porter-Duff operators on opaque shapes: what is left of each depends on geometry alone.
    color_glyphs["porter_duff"] = layers(*[
        {"Format": F.PaintComposite, "CompositeMode": mode,
         "SourcePaint": {"Format": F.PaintTranslate, "dx": dx, "dy": 0, "Paint": glyph("triangle", solid(1))},
         "BackdropPaint": {"Format": F.PaintTranslate, "dx": dx, "dy": 0, "Paint": glyph("blob", solid(2))}}
        for mode, dx in ((5, 0), (8, 250), (11, 500), (10, 750))])
    clip_boxes = {"solid": (100, 0, 600, 500), "radial_reflect": (0, -100, 700, 600), "colr_glyph": (0, 0, 650, 550)}
    colr_font(os.path.join(HERE, "colr.ttf"), "Cis COLR", color_glyphs, clip_boxes)


class DeltaSets:
    """Hands out delta-set indices for variable paints, each set holding deltas for the heavy and light regions."""

    def __init__(self):
        self.sets = []

    def base(self, *deltas):
        """Allocates one delta set per field, each given as (heavy, light); returns the first set's index."""
        first = len(self.sets)
        self.sets.extend(deltas)
        return first

    def build(self, mapped):
        """The store, and a map when mapped: then the store holds the sets in reverse and the map undoes it."""
        from fontTools.varLib.builder import buildDeltaSetIndexMap, buildVarData, buildVarRegionList, buildVarStore
        regions = buildVarRegionList([{"wght": (0, 1, 1)}, {"wght": (-1, -1, 0)}], ["wght"])
        count = len(self.sets)
        items = [list(d) for d in (reversed(self.sets) if mapped else self.sets)]
        store = buildVarStore(regions, [buildVarData([0, 1], items, optimize=False)])
        index_map = buildDeltaSetIndexMap([count - 1 - i for i in range(count)]) if mapped else None
        return store, index_map


def write_colr_variable():
    F = otTables.PaintFormat
    for mapped, file_name in ((True, "colr-variable.ttf"), (False, "colr-variable-nomap.ttf")):
        d = DeltaSets()
        # F2Dot14 fields (alpha, offsets, scales, angles) take deltas in 1/16384; coordinates in font units; the
        # affine matrix in 16.16 fixed point.
        var_solid = lambda index, alpha: {"Format": F.PaintVarSolid, "PaletteIndex": index, "Alpha": alpha,
                                          "VarIndexBase": d.base((-4096, 2048))}

        def var_line(extend):
            return {"Extend": extend, "ColorStop": [
                {"StopOffset": o, "PaletteIndex": i, "Alpha": a, "VarIndexBase": d.base((1638, -819), (-2048, 0))}
                for o, i, a in STOPS]}

        def inner():
            return glyph("triangle", var_solid(1, 0.75))

        color_glyphs = {
            "var_solid": glyph("square", var_solid(2, 0.5)),
            "var_linear": glyph("square", {
                "Format": F.PaintVarLinearGradient, "ColorLine": var_line(1),
                "x0": 100, "y0": 100, "x1": 500, "y1": 300, "x2": 200, "y2": 500,
                "VarIndexBase": d.base((40, -20), (0, 10), (-30, 0), (25, 25), (0, -15), (60, 5))}),
            "var_radial": glyph("blob", {
                "Format": F.PaintVarRadialGradient, "ColorLine": var_line(2),
                "x0": 250, "y0": 200, "r0": 20, "x1": 350, "y1": 250, "r1": 200,
                "VarIndexBase": d.base((10, -5), (20, 0), (15, -10), (-40, 30), (0, 8), (100, -50))}),
            "var_sweep": glyph("square", {
                "Format": F.PaintVarSweepGradient, "ColorLine": var_line(0),
                "centerX": 350, "centerY": 250, "startAngle": 30, "endAngle": 270,
                "VarIndexBase": d.base((12, -6), (-8, 4), (1820, -910), (-3641, 0))}),
            "var_transform": {"Format": F.PaintVarTransform, "Paint": inner(), "Transform": {
                "xx": 0.5, "yx": 0.25, "xy": -0.125, "yy": 1.5, "dx": 30, "dy": -40,
                "VarIndexBase": d.base((6554, -3277), (0, 1311), (-655, 0), (13107, 6554), (65536 * 20, -65536 * 10), (0, 65536 * 5))}},
            "var_translate": {"Format": F.PaintVarTranslate, "Paint": inner(), "dx": 120, "dy": -80,
                              "VarIndexBase": d.base((40, -40), (-25, 30))},
            "var_scale": {"Format": F.PaintVarScale, "Paint": inner(), "scaleX": 0.5, "scaleY": -1.25,
                          "VarIndexBase": d.base((4096, -2048), (1024, 512))},
            "var_scale_center": {"Format": F.PaintVarScaleAroundCenter, "Paint": inner(), "scaleX": 1.5, "scaleY": 0.75,
                                 "centerX": 300, "centerY": 200, "VarIndexBase": d.base((-4096, 0), (2048, -1024), (50, -50), (0, 30))},
            "var_scale_uniform": {"Format": F.PaintVarScaleUniform, "Paint": inner(), "scale": 0.625,
                                  "VarIndexBase": d.base((3072, -1536))},
            "var_scale_uniform_center": {"Format": F.PaintVarScaleUniformAroundCenter, "Paint": inner(), "scale": 1.75,
                                         "centerX": 300, "centerY": 200, "VarIndexBase": d.base((-2048, 1024), (20, 0), (0, -20))},
            "var_rotate": {"Format": F.PaintVarRotate, "Paint": inner(), "angle": 30,
                           "VarIndexBase": d.base((2731, -1365))},
            "var_rotate_center": {"Format": F.PaintVarRotateAroundCenter, "Paint": inner(), "angle": -135,
                                  "centerX": 300, "centerY": 200, "VarIndexBase": d.base((-1365, 910), (35, 0), (0, -35))},
            "var_skew": {"Format": F.PaintVarSkew, "Paint": inner(), "xSkewAngle": 20, "ySkewAngle": -10,
                         "VarIndexBase": d.base((910, -455), (-455, 910))},
            "var_skew_center": {"Format": F.PaintVarSkewAroundCenter, "Paint": inner(), "xSkewAngle": -30, "ySkewAngle": 15,
                                "centerX": 300, "centerY": 200, "VarIndexBase": d.base((455, 0), (0, -910), (-10, 10), (25, -5))},
            # A delta-free paint in a variable font, with no variation index.
            "plain": glyph("square", solid(0)),
        }
        clip_boxes = {"var_solid": (100, 0, 600, 500, d.base((-20, 10), (0, -30), (50, 0), (40, 20))),
                      "plain": (100, 0, 600, 500)}
        family = "Cis COLR Variable" + ("" if mapped else " No Map")
        colr_font(os.path.join(HERE, file_name), family, color_glyphs, clip_boxes, d.build(mapped))


def colr_table(data):
    """The offset of the COLR table in a font file."""
    count = int.from_bytes(data[4:6], "big")
    for i in range(count):
        record = 12 + 16 * i
        if data[record:record + 4] == b"COLR":
            return int.from_bytes(data[record + 8:record + 12], "big")
    raise ValueError("no COLR table")


class ColrPatcher:
    """Finds paint tables in a compiled COLR table by following its offsets, and patches their bytes."""

    def __init__(self, path):
        self.path = path
        self.data = bytearray(open(path, "rb").read())
        self.colr = colr_table(self.data)
        self.order = TTFont(path).getGlyphOrder()

    def u(self, at, size):
        return int.from_bytes(self.data[self.colr + at:self.colr + at + size], "big")

    def put(self, at, size, value):
        self.data[self.colr + at:self.colr + at + size] = value.to_bytes(size, "big")

    def root(self, name):
        """The offset of a base glyph's root paint, from the start of the table."""
        glyph_list = self.u(14, 4)
        gid = self.order.index(name)
        for i in range(self.u(glyph_list, 4)):
            record = glyph_list + 4 + 6 * i
            if self.u(record, 2) == gid:
                return glyph_list + self.u(record + 2, 4)
        raise KeyError(name)

    def child(self, paint, field=1):
        """The paint a 24-bit offset at field of a paint table points to."""
        return paint + self.u(paint + field, 3)

    def clip(self, name):
        """The offset of the clip box covering a glyph."""
        clips = self.u(22, 4)
        gid = self.order.index(name)
        for i in range(self.u(clips + 1, 4)):
            record = clips + 5 + 7 * i
            if self.u(record, 2) <= gid <= self.u(record + 2, 2):
                return clips + self.u(record + 4, 3)
        raise KeyError(name)

    def save(self):
        open(self.path, "wb").write(self.data)


def write_colr_malformed():
    F = otTables.PaintFormat
    translate = lambda paint, dx=10: {"Format": F.PaintTranslate, "dx": dx, "dy": 0, "Paint": paint}
    colr_glyph = lambda name: {"Format": F.PaintColrGlyph, "Glyph": name}

    def chain(count):
        paint = glyph("square", solid(1, 0.9))
        for i in range(count):
            paint = translate(paint, i + 1)
        return paint

    def fan(levels):
        """Composites whose source and backdrop are one shared paint: tables grow linearly, visits exponentially."""
        paint = glyph("blob", solid(2, 0.95))
        for _ in range(levels):
            paint = {"Format": F.PaintComposite, "CompositeMode": 3, "SourcePaint": paint, "BackdropPaint": paint}
        return paint

    color_glyphs = {
        "ok": glyph("square", solid(0)),
        "cycle_a": translate(colr_glyph("cycle_b")),
        "cycle_b": translate(colr_glyph("cycle_a"), 20),
        "self_cycle": translate(colr_glyph("self_cycle"), 30),
        "calls_cycle": translate(colr_glyph("cycle_a"), 40),
        # A translate chain, then the glyph and its fill: 64 tables deep, and one more.
        "deep_ok": chain(62),
        "deep": chain(63),
        # 2^11 * 3 - 1 = 6143 visits, and 2^13 * 3 - 1 = 24575.
        "fan_ok": fan(11),
        "fan": fan(13),
        "colr_glyph_not_color": colr_glyph("square"),
        "bad_palette": glyph("square", solid(2, 0.2)),
        "clip_bad": glyph("square", solid(0, 0.35)),
        "null_child": glyph("blob", solid(3, 0.45)),
        "child_outside": glyph("blob", solid(3, 0.5)),
        "bad_gid": glyph("triangle", solid(3, 0.55)),
        "layers_out_of_range": layers(glyph("square", solid(0, 0.65)), glyph("blob", solid(0, 0.7))),
        "unknown_format": glyph("blob", solid(1, 0.1)),
        "unknown_mode": {"Format": F.PaintComposite, "CompositeMode": 27,
                         "SourcePaint": glyph("blob", solid(1, 0.8)), "BackdropPaint": glyph("square", solid(0, 0.85))},
        "unknown_extend": glyph("square", {
            "Format": F.PaintLinearGradient, "ColorLine": color_line(2, (0, 0, 0.3), (1, 1, 1.0)),
            "x0": 100, "y0": 100, "x1": 500, "y1": 100, "x2": 100, "y2": 500}),
        # Version 0 layers with a palette index past the palette.
        "v0_bad_palette": [("square", 0), ("blob", 9)],
    }
    path = os.path.join(HERE, "colr-malformed.ttf")
    colr_font(path, "Cis COLR Malformed", color_glyphs, {"clip_bad": (111, 222, 333, 444)})

    patch = ColrPatcher(path)
    patch.put(patch.child(patch.root("bad_palette")) + 1, 2, 4)  # the palette has 4 entries
    patch.put(patch.clip("clip_bad"), 1, 3)  # a clip box format that does not exist
    patch.put(patch.root("null_child") + 1, 3, 0)
    patch.put(patch.root("child_outside") + 1, 3, 0xFFFFFF)
    patch.put(patch.root("bad_gid") + 4, 2, 0xFFFF)
    patch.put(patch.root("layers_out_of_range") + 2, 4, 0xFFFFFFF0)
    patch.put(patch.child(patch.root("unknown_format")), 1, 33)
    patch.put(patch.root("unknown_mode") + 4, 1, 0x80)
    patch.put(patch.child(patch.child(patch.root("unknown_extend"), 1), 1), 1, 7)
    patch.save()


# ---- sbix ----------------------------------------------------------------------------------------------------

def sbix_image(ppem, colors):
    """An image 3/4 of the strike's em wide and the em tall, asymmetric so mirroring and orientation show: the top
    left quarter in the first color, the top right in the second, the bottom half in the third, and a notch of the
    first color in the bottom right corner."""
    import io
    from PIL import Image, ImageDraw
    width, height = ppem * 3 // 4, ppem
    image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 0, width // 2 - 1, height // 2 - 1), fill=colors[0])
    draw.rectangle((width // 2, 0, width - 1, height // 2 - 1), fill=colors[1])
    draw.rectangle((0, height // 2, width - 1, height - 1), fill=colors[2])
    draw.rectangle((width * 3 // 4, height * 3 // 4, width - 1, height - 1), fill=colors[0])
    data = io.BytesIO()
    image.save(data, "PNG")
    return data.getvalue()


def write_sbix():
    from fontTools.ttLib.tables import sbixGlyph, sbixStrike

    def box(x0, y0, x1, y1):
        pen = TTGlyphPen(None)
        pen.moveTo((x0, y0))
        pen.lineTo((x0, y1))
        pen.lineTo((x1, y1))
        pen.lineTo((x1, y0))
        pen.closePath()
        return pen.glyph()

    # name: (outline box or None, origin offset in strike pixels, record type, reference). The references' own
    # offsets differ from their targets' to show whose apply.
    records = {
        "plain": (None, (2, -3), "png ", None),
        "boxed": ((0, 0, 1000, 1000), (0, 0), "png ", None),
        "boxed_offset": ((100, -200, 700, 600), (2, -3), "png ", None),
        "dupe": (None, (7, 7), "dupe", "plain"),
        "dupe_chain": (None, (0, 0), "dupe", "dupe"),
        "dupe_cycle": (None, (0, 0), "dupe", "dupe_cycle"),
        "flip": (None, (6, 4), "flip", "plain"),
        "only_small": (None, (0, 0), "png ", None),
        "jpeg": ((0, 0, 500, 500), (0, 0), "jpg ", None),
        "corrupt": (None, (0, 0), "png ", None),
        "corrupt_boxed": ((0, 0, 500, 500), (0, 0), "png ", None),
    }
    glyphs = {".notdef": Glyph()}
    for name, (outline, _, _, _) in records.items():
        glyphs[name] = box(*outline) if outline is not None else Glyph()
    path = os.path.join(HERE, "sbix.ttf")
    # The left side bearings are the outlines' xMin, as in any font with outlines.
    metrics = {name: (1000, records[name][0][0] if name in records and records[name][0] else 0) for name in glyphs}
    font = truetype(path, "Cis Sbix", glyphs, {0x41 + i: name for i, name in enumerate(records)}, metrics=metrics)
    strikes = {20: [(220, 40, 40, 255), (40, 160, 60, 255), (40, 70, 220, 255)],
               64: [(250, 210, 0, 255), (0, 200, 220, 255), (210, 0, 200, 255)]}
    sbix = newTable("sbix")
    sbix.version, sbix.flags = 1, 1
    sbix.strikes = {}
    for ppem, colors in strikes.items():
        strike = sbixStrike.Strike(ppem=ppem, resolution=72)
        for name, (_, (ox, oy), kind, reference) in records.items():
            if name == "only_small" and ppem != 20:
                continue
            if kind in ("dupe", "flip"):
                record = sbixGlyph.Glyph(glyphName=name, graphicType=kind, referenceGlyphName=reference, originOffsetX=ox, originOffsetY=oy)
            elif kind == "jpg ":
                record = sbixGlyph.Glyph(glyphName=name, graphicType=kind, imageData=b"\xff\xd8\xff\xe0not really a jpeg", originOffsetX=ox, originOffsetY=oy)
            elif name.startswith("corrupt"):
                record = sbixGlyph.Glyph(glyphName=name, graphicType=kind, imageData=sbix_image(ppem, colors)[:40], originOffsetX=ox, originOffsetY=oy)
            else:
                record = sbixGlyph.Glyph(glyphName=name, graphicType=kind, imageData=sbix_image(ppem, colors), originOffsetX=ox, originOffsetY=oy)
            strike.glyphs[name] = record
        sbix.strikes[ppem] = strike
    font["sbix"] = sbix
    font.save(path)


MATCH_STATIC = [
    # (file, style name, weight class, width class, fsSelection style bits, italic angle)
    ("match-regular.ttf", "Regular", 400, 5, 0, 0),
    ("match-light.ttf", "Light", 300, 5, 0, 0),
    ("match-bold.ttf", "Bold", 700, 5, 0, 0),
    ("match-black.ttf", "Black", 900, 5, 0, 0),
    ("match-italic.ttf", "Italic", 400, 5, 1, -12),
    ("match-bold-italic.ttf", "Bold Italic", 700, 5, 1, -12),
    ("match-condensed.ttf", "Condensed", 400, 3, 0, 0),
    ("match-expanded.ttf", "Expanded", 400, 7, 0, 0),
    ("match-medium-oblique.ttf", "Medium Oblique", 500, 5, 0x200, -12),
    ("match-light-oblique.ttf", "Light Oblique", 300, 5, 0x200, -6),
]


def match_face(family, style, weight, width, selection, italic_angle=0):
    """A face with a square for A, named and classed as the style asks (in OS/2 and head's macStyle)."""
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder([".notdef", "A"])
    fb.setupCharacterMap({0x41: "A"})
    fb.setupGlyf({".notdef": square(50, 0, 500), "A": square(100, 0, 600)})
    fb.setupHorizontalMetrics({".notdef": (600, 50), "A": (800, 100)})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    ps_family = family.replace(" ", "")
    fb.setupNameTable({"familyName": family, "styleName": style, "typographicFamily": family,
                       "typographicSubfamily": style, "psName": ps_family + "-" + style.replace(" ", "")})
    regular = 0x40 if weight == 400 and selection == 0 else 0
    bold = 0x20 if weight == 700 else 0
    fb.setupOS2(version=4, usWeightClass=weight, usWidthClass=width, fsSelection=selection | regular | bold,
                sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupHead(macStyle=(1 if bold else 0) | (2 if selection & 1 else 0))
    fb.setupPost(italicAngle=italic_angle)
    return fb


def add_axes(fb, axes, instances=()):
    """fvar axes, (tag, minimum, default, maximum), and named instances, (style name, {tag: value})."""
    from fontTools.ttLib.tables._f_v_a_r import Axis, NamedInstance
    font = fb.font
    fvar = newTable("fvar")
    fvar.axes, fvar.instances = [], []
    for tag, minimum, default, maximum in axes:
        axis = Axis()
        axis.axisTag, axis.minValue, axis.defaultValue, axis.maxValue = tag, minimum, default, maximum
        axis.axisNameID = font["name"].addMultilingualName({"en": tag}, mac=False)
        fvar.axes.append(axis)
    ps_family = font["name"].getDebugName(16).replace(" ", "")
    for style, coordinates in instances:
        instance = NamedInstance()
        instance.subfamilyNameID = font["name"].addMultilingualName({"en": style}, mac=False)
        instance.postscriptNameID = font["name"].addMultilingualName({"en": ps_family + "-" + style}, mac=False)
        instance.coordinates = coordinates
        fvar.instances.append(instance)
    font["fvar"] = fvar


def write_match_fonts():
    for name, style, weight, width, selection, angle in MATCH_STATIC:
        fb = match_face("Cis Match", style, weight, width, selection, italic_angle=angle)
        fb.save(os.path.join(HERE, name))
    roman = match_face("Cis Match Variable", "Regular", 400, 5, 0)
    add_axes(roman, [("wght", 200, 400, 800), ("wdth", 75, 100, 125), ("opsz", 8, 12, 48), ("slnt", -12, 0, 0)],
             [("Bold", {"wght": 700, "wdth": 100, "opsz": 12, "slnt": 0})])
    roman.save(os.path.join(HERE, "match-variable.ttf"))
    italic = match_face("Cis Match Variable", "Italic", 400, 5, 1, italic_angle=-10)
    add_axes(italic, [("wght", 200, 400, 800)])
    italic.save(os.path.join(HERE, "match-variable-italic.ttf"))


def write_symbols():
    """Plain (not color) glyphs for emoji, to tell emoji presentation from text presentation in fallback."""
    cmap = {0x2764: "heart", 0x263A: "smile", 0x1F600: "grin", 0x41: "A"}
    glyphs = {".notdef": square(50, 0, 500), **{name: square(100, 0, 600) for name in cmap.values()}}
    truetype(os.path.join(HERE, "symbols.ttf"), "Cis Symbols", glyphs, cmap)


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
    write_instance_collection()
    write_composite_cycle()
    write_cff_recursion()
    write_gvar_work()
    write_too_many_axes()
    write_fdselect_unknown()
    write_cff2_no_fdselect()
    write_colr()
    write_colr_variable()
    write_colr_malformed()
    write_sbix()
    write_match_fonts()
    write_symbols()
    for name in sorted(os.listdir(HERE)):
        if name.endswith((".ttf", ".otf", ".ttc")):
            print(f"{name}: {os.path.getsize(os.path.join(HERE, name))} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
