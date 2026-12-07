"""Writes the reference data Cis.Text is checked against, using fontTools as the independent oracle.

Run from the repository root after changing a test font or the locations below:

    python3 -I tests/Cis.Text.Tests/Reference/make_reference.py

For each font and variation location it writes `<font>@<location>.txt.gz`: the face's character map, then every
glyph's advance, control bounds and outline. Outlines use M/L/Q/C/Z commands in font units, y up; quadratic
TrueType contours are split at their implied on-curve points, and a closing line back to the contour's start is
left to Z. The text is gzipped (deterministically, so regenerating unchanged data changes no bytes) because it runs
to megabytes; `gzcat` shows it.
"""

import gzip
import os
import sys

from fontTools.pens.basePen import BasePen
from fontTools.pens.boundsPen import ControlBoundsPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables._g_l_y_f import Glyph, GlyphCoordinates
from fontTools.varLib.iup import iup_delta
from fontTools.varLib.models import supportScalar
from fontTools.varLib.varStore import VarStoreInstancer

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "Cis.Testing", "Fonts")
SYNTHETIC = os.path.join(HERE, "..", "Synthetic")

CASES = {
    "NotoSans-VF-Subset.ttf": [{}, {"wght": 900}, {"wght": 100, "wdth": 62.5}, {"wght": 550, "wdth": 80}],
    "SourceSans3-Subset.otf": [{}],
    "NotoSansCJKsc-Subset.otf": [{}],
    "NotoSansCJKsc-VF-Subset.otf": [{}, {"wght": 400}, {"wght": 900}, {"wght": 550}],
    # Synthetic fonts (Synthetic/make_synthetic.py) for what the real ones never use.
    "composites.ttf": [{}],
    "cff-operators.otf": [{}],
    "cff-seac-charset0.otf": [{}],
    "cff-seac-isoadobe.otf": [{}],
    "cid-fdselect0.otf": [{}],
    "cff2-fdselect4.otf": [{}, {"wght": 900}],
    # Heavy side only: fontTools 4.63 blends a charstring that inherits its private DICT's vsindex with data 0's
    # regions instead (its decompiler starts at vsIndex 0), which drops the light region. SyntheticTests states the
    # light side itself.
    "cff2-vsindex.otf": [{}, {"wght": 900}, {"wght": 650}],
    "gvar-long.ttf": [{}, {"wght": 900}, {"wght": 650}],
    "names-legacy.ttf": [{}],
}


def font_path(font_name):
    path = os.path.join(FONTS, font_name)
    return path if os.path.exists(path) else os.path.join(SYNTHETIC, font_name)

# Advances that come from gvar phantom points: the font is read with its HVAR table removed (the tests remove it the
# same way, by renaming its tag), so these check the fallback path that fonts without HVAR take.
PHANTOM_CASES = {
    "NotoSans-VF-Subset.ttf": [{"wght": 900}, {"wght": 550, "wdth": 80}],
}


def number(value):
    text = f"{value:.4f}".rstrip("0").rstrip(".")
    return "0" if text in ("-0", "") else text


class RecordingPen(BasePen):
    """Records decomposed segments, dropping a final line that only returns to the contour's start."""

    def __init__(self, glyphSet):
        super().__init__(glyphSet)
        self.commands = []
        self.start = None

    def _moveTo(self, p):
        self.start = p
        self.commands.append(("M", p))

    def _lineTo(self, p):
        self.commands.append(("L", p))

    def _qCurveToOne(self, p1, p2):
        self.commands.append(("Q", p1, p2))

    def _curveToOne(self, p1, p2, p3):
        self.commands.append(("C", p1, p2, p3))

    def _closePath(self):
        if self.commands and self.commands[-1][0] == "L" and self.commands[-1][1] == self.start:
            self.commands.pop()
        self.commands.append(("Z",))

    def _endPath(self):
        self._closePath()

    def text(self):
        return " ".join(c[0] + "".join(f" {number(x)} {number(y)}" for x, y in c[1:]) for c in self.commands)


def left_phantom_x(glyph_set, name):
    """The glyph's left phantom point at the glyph set's location, unrounded (as fontTools computes it)."""
    glyf = glyph_set.glyfTable
    coordinates, control = glyf._getCoordinatesAndControls(name, glyph_set.hMetrics, glyph_set.vMetrics)
    original = GlyphCoordinates(coordinates)
    ends = control[1] if control[0] >= 1 else list(range(len(control[1])))
    for variation in glyph_set.gvarTable.variations.get(name, []):
        scalar = supportScalar(glyph_set.location, variation.axes)
        if not scalar:
            continue
        delta = variation.coordinates
        if None in delta:
            delta = iup_delta(delta, original, ends)
        coordinates += GlyphCoordinates(delta) * scalar
    return coordinates[-4][0]


def draw(glyph_set, name, pen):
    """Draws a glyph with its origin at its left phantom point.

    fontTools places a varied TrueType glyph at its left side bearing rounded to an integer (and a varied composite
    without any shift), which moves outlines by up to half a unit. The specification, FreeType and HarfBuzz put the
    origin exactly at the left phantom point, so the varied glyph is drawn here with that exact offset.
    """
    glyph = glyph_set[name]
    glyf = getattr(glyph_set, "glyfTable", None)
    if glyf is not None and not glyph_set.location and glyf[name].isComposite():
        # Flatten composites the way fontTools does when it computes coordinates: its pen route drops point-matched
        # components and ignores SCALED_COMPONENT_OFFSET, which flattening honors.
        coordinates, ends, flags = glyf[name].getCoordinates(glyf)
        flat = Glyph()
        flat.numberOfContours = len(ends)
        flat.coordinates, flat.endPtsOfContours, flat.flags = coordinates, ends, flags
        flat.draw(pen, glyf, 0)
        return
    if glyph_set.location and getattr(glyph_set, "gvarTable", None) is not None:
        instance, _ = glyph._getGlyphAndOffset()
        offset = -left_phantom_x(glyph_set, name)
        with glyph_set.pushDepth():
            if instance.isComposite():
                instance.draw(TransformPen(pen, (1, 0, 0, 1, offset, 0)), glyph_set.glyfTable)
            else:
                instance.draw(pen, glyph_set.glyfTable, offset)
    else:
        glyph.draw(pen)


def face_lines(font, glyph_set):
    """The face's names, style classes, axes, raw metrics and (at a location) its MVAR deltas."""
    name = font["name"]
    os2 = font["OS/2"]
    hhea = font["hhea"]
    post = font["post"]
    lines = [
        f"name family {name.getBestFamilyName()}",
        f"name subfamily {name.getBestSubFamilyName()}",
        f"name full {name.getDebugName(4) or ''}",
        f"name postscript {name.getDebugName(6) or ''}",
        f"style weight={os2.usWeightClass} width={os2.usWidthClass} selection={os2.fsSelection} upem={font['head'].unitsPerEm}",
        f"hhea {hhea.ascent} {hhea.descent} {hhea.lineGap}",
        f"typo {os2.sTypoAscender} {os2.sTypoDescender} {os2.sTypoLineGap}",
        f"heights x={getattr(os2, 'sxHeight', 0) if os2.version >= 2 else 0} cap={getattr(os2, 'sCapHeight', 0) if os2.version >= 2 else 0}",
        f"underline {post.underlinePosition} {post.underlineThickness}",
        f"strikeout {os2.yStrikeoutPosition} {os2.yStrikeoutSize}",
    ]
    if "fvar" in font:
        for axis in font["fvar"].axes:
            lines.append(
                f"axis {axis.axisTag} {number(axis.minValue)} {number(axis.defaultValue)} {number(axis.maxValue)} "
                f"{axis.flags & 1} {name.getDebugName(axis.axisNameID)}"
            )
    if "MVAR" in font and glyph_set.location:
        mvar = font["MVAR"].table
        instancer = VarStoreInstancer(mvar.VarStore, font["fvar"].axes, glyph_set.location)
        for record in mvar.ValueRecord:
            lines.append(f"mvar {record.ValueTag} {number(instancer[record.VarIdx])}")
    return lines


def location_name(location):
    return ",".join(f"{tag}={number(value)}" for tag, value in sorted(location.items())) or "default"


def write(font_name, location):
    font = TTFont(font_path(font_name))
    glyph_set = font.getGlyphSet(location=location or None, normalized=False)
    order = font.getGlyphOrder()
    lines = [f"# {font_name} at {location_name(location)}, from fontTools {__import__('fontTools').version}"]
    lines += face_lines(font, glyph_set)
    cmap = font["cmap"].getBestCmap()
    lines.append(f"cmap {len(cmap)}")
    for code, name in sorted(cmap.items()):
        lines.append(f"{code:04X} {font.getGlyphID(name)}")
    lines.append(f"glyphs {len(order)}")
    for gid, name in enumerate(order):
        glyph = glyph_set[name]
        if glyph_set.location and getattr(glyph_set, "gvarTable", None) is not None:
            # Without HVAR, fontTools takes a varied glyph's advance from its phantom points only once it has varied
            # this object's points (glyph_set[name] makes a new object each time, so drawing does not do it).
            glyph._getGlyphAndOffset()
        pen = RecordingPen(glyph_set)
        draw(glyph_set, name, pen)
        bounds_pen = ControlBoundsPen(glyph_set)
        draw(glyph_set, name, bounds_pen)
        bounds = bounds_pen.bounds
        box = "empty" if bounds is None else " ".join(number(v) for v in bounds)
        lines.append(f"{gid} {number(glyph.width)} {box} | {pen.text()}")
    base = os.path.splitext(font_name)[0]
    path = os.path.join(HERE, f"{base}@{location_name(location)}.txt.gz")
    with open(path, "wb") as file, gzip.GzipFile(filename="", mode="wb", fileobj=file, mtime=0) as packed:
        packed.write(("\n".join(lines) + "\n").encode("utf-8"))
    print(f"{path}: {len(order)} glyphs, {os.path.getsize(path)} bytes")


def write_phantom_advances(font_name, location):
    font = TTFont(font_path(font_name))
    del font["HVAR"]
    glyph_set = font.getGlyphSet(location=location, normalized=False)
    order = font.getGlyphOrder()
    lines = [f"# {font_name} at {location_name(location)} without HVAR, from fontTools {__import__('fontTools').version}"]
    for gid, name in enumerate(order):
        glyph = glyph_set[name]
        # fontTools updates the advance from the phantom points only once it has varied the glyph's points.
        glyph._getGlyphAndOffset()
        lines.append(f"{gid} {number(glyph.width)}")
    base = os.path.splitext(font_name)[0]
    path = os.path.join(HERE, f"{base}@{location_name(location)}.no-hvar.txt")
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        file.write("\n".join(lines) + "\n")
    print(f"{path}: {len(order)} advances")


def main():
    for font_name, locations in CASES.items():
        for location in locations:
            write(font_name, location)
    for font_name, locations in PHANTOM_CASES.items():
        for location in locations:
            write_phantom_advances(font_name, location)
    return 0


if __name__ == "__main__":
    sys.exit(main())
