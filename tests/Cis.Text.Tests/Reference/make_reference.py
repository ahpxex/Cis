"""Writes the reference data Cis.Text is checked against, using fontTools as the independent oracle.

Run from the repository root after changing a test font or the locations below:

    python3 -I tests/Cis.Text.Tests/Reference/make_reference.py

For each font and variation location it writes `<font>@<location>.txt.gz`: the face's character map, then every
glyph's advance, control bounds and outline. Outlines use M/L/Q/C/Z commands in font units, y up; quadratic
TrueType contours are split at their implied on-curve points, and a closing line back to the contour's start is
left to Z. The text is gzipped (deterministically, so regenerating unchanged data changes no bytes) because it runs
to megabytes; `gzcat` shows it. COLR fonts also get `<font>@<location>.colr.txt`, their color glyphs' paint, and
CBLC/CBDT fonts `<font>-fonttools.txt`, their bitmap glyphs' images at several sizes (with Pillow decoding them).
"""

import gzip
import math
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
    # Synthetic fonts (built by Cis.Generators synthetic-fonts) for what the real ones never use.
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


# Color glyphs: every COLR base glyph's paint operations, written the way Cis.Text emits them to a sink (see
# ColorReferenceTests). fontTools decodes the tables; the walk below follows the COLR rendering algorithm.
COLR_CASES = {
    "NotoColorEmoji-Subset.ttf": [{}],
    "colr.ttf": [{}],
    "colr-variable.ttf": [{}, {"wght": 900}, {"wght": 100}, {"wght": 650}, {"wght": 250}],
    "colr-variable-nomap.ttf": [{}, {"wght": 650}, {"wght": 250}],
}

NO_VARIATION = 0xFFFFFFFF


class ColrWriter:
    def __init__(self, font, glyph_set):
        self.font = font
        self.colr = font["COLR"].table
        self.palette = font["CPAL"].palettes[0] if "CPAL" in font else []
        self.lines = []
        self.ops = []
        self.instancer = None
        store = getattr(self.colr, "VarStore", None)
        if store is not None and glyph_set.location:
            self.instancer = VarStoreInstancer(store, font["fvar"].axes, glyph_set.location)
        index_map = getattr(self.colr, "VarIndexMap", None)
        self.index_map = index_map.mapping if index_map is not None else None
        clips = getattr(self.colr, "ClipList", None)
        self.clips = clips.clips if clips is not None else {}
        self.roots = {}
        if getattr(self.colr, "BaseGlyphList", None) is not None:
            self.roots = {r.BaseGlyph: r.Paint for r in self.colr.BaseGlyphList.BaseGlyphPaintRecord}
        self.layers = self.colr.LayerList.Paint if getattr(self.colr, "LayerList", None) is not None else []

    def delta(self, base, index):
        if self.instancer is None or base is None or base == NO_VARIATION:
            return 0
        item = base + index
        if self.index_map is not None:
            item = self.index_map[min(item, len(self.index_map) - 1)]
        return self.instancer[item]

    def emit(self, *parts):
        self.lines.append(" ".join(p if isinstance(p, str) else number(p) for p in parts))
        self.ops.append(parts)

    def color(self, index, alpha):
        alpha = min(max(alpha, 0.0), 1.0)
        if index == 0xFFFF:
            return f"fg {number(alpha)}"
        c = self.palette[index]
        return f"{c.red} {c.green} {c.blue} {number(c.alpha / 255 * alpha)}"

    def base_glyph(self, name):
        clip = self.clips.get(name)
        if clip is not None:
            b = getattr(clip, "VarIndexBase", None)
            self.emit("clip-rect", clip.xMin + self.delta(b, 0), clip.yMin + self.delta(b, 1),
                      clip.xMax + self.delta(b, 2), clip.yMax + self.delta(b, 3))
        self.paint(self.roots[name])
        if clip is not None:
            self.emit("pop-clip")

    def stops(self, line, variable):
        result = []
        for stop in line.ColorStop:
            b = getattr(stop, "VarIndexBase", None) if variable else None
            offset = stop.StopOffset + self.delta(b, 0) / 16384
            alpha = stop.Alpha + self.delta(b, 1) / 16384
            result.append(f"stop {number(offset)} {self.color(stop.PaletteIndex, alpha)}")
        extend = line.Extend if line.Extend in (0, 1, 2) else 0
        return int(extend), result

    def paint(self, p):
        f = p.Format
        b = getattr(p, "VarIndexBase", None)
        d = lambda i: self.delta(b, i)
        if f == 1:
            for layer in self.layers[p.FirstLayerIndex:p.FirstLayerIndex + p.NumLayers]:
                self.paint(layer)
        elif f in (2, 3):
            self.emit("solid", self.color(p.PaletteIndex, p.Alpha + d(0) / 16384))
        elif f in (4, 5, 6, 7, 8, 9):
            extend, stops = self.stops(p.ColorLine, f % 2 == 1)
            if f in (4, 5):
                self.emit("linear", p.x0 + d(0), p.y0 + d(1), p.x1 + d(2), p.y1 + d(3), p.x2 + d(4), p.y2 + d(5), str(extend), str(len(stops)))
            elif f in (6, 7):
                self.emit("radial", p.x0 + d(0), p.y0 + d(1), p.r0 + d(2), p.x1 + d(3), p.y1 + d(4), p.r1 + d(5), str(extend), str(len(stops)))
            else:
                # fontTools gives the biased angles in degrees; deltas are in F2Dot14 units of 180 degrees.
                self.emit("sweep", p.centerX + d(0), p.centerY + d(1), p.startAngle + d(2) / 16384 * 180,
                          p.endAngle + d(3) / 16384 * 180, str(extend), str(len(stops)))
            self.lines.extend(stops)
        elif f == 10:
            self.emit("clip-glyph", str(self.font.getGlyphID(p.Glyph)))
            self.paint(p.Paint)
            self.emit("pop-clip")
        elif f == 11:
            self.base_glyph(p.Glyph)
        elif 12 <= f <= 31:
            m = self.matrix(p, d)
            if f % 2 == 0:
                # fontTools derives the static transforms itself: the walk's reading of the spec must agree with it.
                expected = tuple(p.getTransform())
                assert all(abs(a - b) < 1e-9 for a, b in zip(m, expected)), (f, m, expected)
            self.emit("transform", *m)
            self.paint(p.Paint)
            self.emit("pop-transform")
        elif f == 32:
            self.emit("layer")
            self.paint(p.BackdropPaint)
            self.emit("layer")
            self.paint(p.SourcePaint)
            self.emit("pop-layer", str(int(p.CompositeMode)))
            self.emit("pop-layer", "3")

    def matrix(self, p, d):
        """The transform as (xx, yx, xy, yy, dx, dy), mapping x' = xx x + xy y + dx, y' = yx x + yy y + dy."""
        f = p.Format
        if f in (12, 13):
            t = p.Transform
            tb = getattr(t, "VarIndexBase", None) if f == 13 else None
            dt = lambda i: self.delta(tb, i) / 65536
            return (t.xx + dt(0), t.yx + dt(1), t.xy + dt(2), t.yy + dt(3), t.dx + dt(4), t.dy + dt(5))
        if f in (14, 15):
            return (1, 0, 0, 1, p.dx + d(0), p.dy + d(1))
        if 16 <= f <= 19:
            m = (p.scaleX + d(0) / 16384, 0, 0, p.scaleY + d(1) / 16384, 0, 0)
            return around(m, p, d, 2) if f >= 18 else m
        if 20 <= f <= 23:
            s = p.scale + d(0) / 16384
            return around((s, 0, 0, s, 0, 0), p, d, 1) if f >= 22 else (s, 0, 0, s, 0, 0)
        if 24 <= f <= 27:
            a = math.radians(p.angle + d(0) / 16384 * 180)
            m = (math.cos(a), math.sin(a), -math.sin(a), math.cos(a), 0, 0)
            return around(m, p, d, 1) if f >= 26 else m
        x = math.radians(p.xSkewAngle + d(0) / 16384 * 180)
        y = math.radians(p.ySkewAngle + d(1) / 16384 * 180)
        m = (1, math.tan(y), -math.tan(x), 1, 0, 0)
        return around(m, p, d, 2) if f >= 30 else m


def compose(first, second):
    """The affine transform applying `first`, then `second`."""
    a, b, c, d, e, f = first
    A, B, C, D, E, F = second
    return (A * a + C * b, B * a + D * b, A * c + C * d, B * c + D * d, A * e + C * f + E, B * e + D * f + F)


def around(m, p, d, index):
    cx, cy = p.centerX + d(index), p.centerY + d(index + 1)
    return compose(compose((1, 0, 0, 1, -cx, -cy), m), (1, 0, 0, 1, cx, cy))


def transform_point(m, x, y):
    return (m[0] * x + m[2] * y + m[4], m[1] * x + m[3] * y + m[5])


def intersect(a, b):
    if a is None:
        return b
    return (max(a[0], b[0]), max(a[1], b[1]), min(a[2], b[2]), min(a[3], b[3]))


def measure(ops, glyph_set, font):
    """The bounds of what a color glyph's paint can touch: each fill covers its clip (the clip glyphs' transformed
    control points, and transformed clip rectangles). Fills with no clip are unbounded and contribute nothing."""
    order = font.getGlyphOrder()
    transforms, clips, result = [(1, 0, 0, 1, 0, 0)], [None], None
    for op in ops:
        kind = op[0]
        if kind == "transform":
            transforms.append(compose(tuple(op[1:]), transforms[-1]))
        elif kind == "pop-transform":
            transforms.pop()
        elif kind in ("clip-rect", "clip-glyph"):
            if kind == "clip-rect":
                x0, y0, x1, y1 = op[1:]
                points = [transform_point(transforms[-1], x, y) for x in (x0, x1) for y in (y0, y1)] if x1 > x0 and y1 > y0 else []
            else:
                pen = ControlBoundsPen(glyph_set)
                glyph_set[order[int(op[1])]].draw(TransformPen(pen, transforms[-1]))
                b = pen.bounds
                points = [(b[0], b[1]), (b[2], b[3])] if b is not None else []
            box = (min(p[0] for p in points), min(p[1] for p in points), max(p[0] for p in points), max(p[1] for p in points)) if points else (0, 0, 0, 0)
            clips.append(intersect(clips[-1], box))
        elif kind == "pop-clip":
            clips.pop()
        elif kind in ("solid", "linear", "radial", "sweep"):
            c = clips[-1]
            if c is not None and c[2] > c[0] and c[3] > c[1]:
                result = c if result is None else (min(result[0], c[0]), min(result[1], c[1]), max(result[2], c[2]), max(result[3], c[3]))
    return result


def write_colr(font_name, location):
    font = TTFont(font_path(font_name))
    glyph_set = font.getGlyphSet(location=location or None, normalized=False)
    writer = ColrWriter(font, glyph_set)
    lines = [f"# {font_name} COLR at {location_name(location)}, from fontTools {__import__('fontTools').version}"]
    v0 = {}
    if getattr(writer.colr, "BaseGlyphRecordArray", None) is not None:
        layers = writer.colr.LayerRecordArray.LayerRecord
        for record in writer.colr.BaseGlyphRecordArray.BaseGlyphRecord:
            v0[record.BaseGlyph] = layers[record.FirstLayerIndex:record.FirstLayerIndex + record.NumLayers]
    names = sorted(set(v0) | set(writer.roots), key=font.getGlyphID)
    for name in names:
        writer.lines, writer.ops = [], []
        if name in writer.roots:
            writer.base_glyph(name)
        else:
            for layer in v0[name]:
                writer.emit("clip-glyph", str(font.getGlyphID(layer.LayerGlyph)))
                writer.emit("solid", writer.color(layer.PaletteIndex, 1.0))
                writer.emit("pop-clip")
        # A glyph with a clip box is bounded by it; any other by what its paint can touch.
        if name in writer.roots and name in writer.clips:
            box = writer.ops[0][1:]
            bounds = tuple(box) if box[2] > box[0] and box[3] > box[1] else None
        else:
            bounds = measure(writer.ops, glyph_set, font)
        bounds_text = " ".join(number(v) for v in bounds) if bounds is not None else "empty"
        lines.append(f"glyph {font.getGlyphID(name)} {len(writer.lines)} {bounds_text}")
        lines += writer.lines
    base = os.path.splitext(font_name)[0]
    path = os.path.join(HERE, f"{base}@{location_name(location)}.colr.txt")
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        file.write("\n".join(lines) + "\n")
    print(f"{path}: {len(names)} color glyphs")


# Color bitmap glyphs (CBLC and CBDT): for each glyph with a PNG record in some strike, the bounds of its images in
# every strike and its outline, then the image drawn at each size, the way Cis.Text emits them to a sink (see CbdtTests). fontTools
# decodes the tables and Pillow the images; the strike choice below is Cis.Text's (StrikeOrder), and a glyph's index
# subtable in a strike is the first whose range holds it, as FreeType and HarfBuzz look it up.
CBDT_CASES = {
    "cbdt.ttf": [10, 20, 21, 40, 64, 200, 0],
    "NotoColorEmojiCbdt-Subset.ttf": [20, 109, 200],
}


def cbdt_record(subtable, strike_data, name):
    """The metrics and PNG data of the glyph's record in its index subtable, or None when it has none that holds an image."""
    if not (subtable.imageFormat in (17, 18) or (subtable.imageFormat == 19 and subtable.indexFormat in (2, 5))):
        return None
    if name not in subtable.names:
        return None
    start, end = subtable.locations[subtable.names.index(name)]
    if end <= start:
        return None
    glyph = strike_data[name]
    metrics = glyph.metrics if subtable.imageFormat in (17, 18) else subtable.metrics
    width, height = metrics.width, metrics.height
    bearing_x = metrics.BearingX if subtable.imageFormat == 17 else metrics.horiBearingX
    bearing_y = metrics.BearingY if subtable.imageFormat == 17 else metrics.horiBearingY
    return (width, height, bearing_x, bearing_y, glyph.imageData)


def write_cbdt(font_name, sizes):
    from io import BytesIO
    import PIL
    from PIL import Image

    font = TTFont(font_path(font_name))
    units = font["head"].unitsPerEm
    strikes = []
    for strike, data in zip(font["CBLC"].strikes, font["CBDT"].strikeData):
        size = strike.bitmapSizeTable
        if size.ppemX > 0 and size.ppemY > 0:
            strikes.append((size.ppemX, size.ppemY, strike.indexSubTables, data))
    strikes.sort(key=lambda s: s[1])

    def locate(strike, gid):
        for subtable in strike[2]:
            if subtable.firstGlyphIndex <= gid <= subtable.lastGlyphIndex:
                return subtable
        return None

    def place(strike, record):
        width, height, bearing_x, bearing_y, _ = record
        left = bearing_x * units / strike[0]
        top = bearing_y * units / strike[1]
        return (left, top - height * units / strike[1], left + width * units / strike[0], top)

    def decodes(png):
        try:
            with Image.open(BytesIO(png)) as image:
                image.load()
                return image.size
        except Exception:
            return None

    lines = [f"# {font_name} CBLC and CBDT, from fontTools {__import__('fontTools').version} and Pillow {PIL.__version__}"]
    for gid, name in enumerate(font.getGlyphOrder()):
        records = []
        for strike in strikes:
            subtable = locate(strike, gid)
            records.append(None if subtable is None else cbdt_record(subtable, strike[3], name))
        # A glyph has a bitmap when some strike locates a non-empty record of a PNG format for it.
        if all(record is None for record in records):
            continue
        bounds = None
        for strike, record in zip(strikes, records):
            if record is None or record[0] == 0 or record[1] == 0 or len(record[4]) == 0:
                continue
            box = place(strike, record)
            bounds = box if bounds is None else (min(bounds[0], box[0]), min(bounds[1], box[1]), max(bounds[2], box[2]), max(bounds[3], box[3]))
        # A bitmap glyph's bounds take in its outline, which draws in place of an image that can't be drawn.
        outline = font["glyf"][name] if "glyf" in font else None
        if outline is not None and outline.numberOfContours != 0:
            box = (outline.xMin, outline.yMin, outline.xMax, outline.yMax)
            bounds = box if bounds is None else (min(bounds[0], box[0]), min(bounds[1], box[1]), max(bounds[2], box[2]), max(bounds[3], box[3]))
        lines.append(f"glyph {gid} " + (" ".join(number(v) for v in bounds) if bounds is not None else "empty"))
        for size in sizes:
            # The smallest strike at least the size, else the largest; then larger ones, then smaller ones.
            ppems = [s[1] for s in strikes]
            first = next((i for i, p in enumerate(ppems) if size > 0 and p >= size), len(ppems) - 1)
            order = list(range(first, len(ppems))) + list(range(first - 1, -1, -1))
            drawn = "none"
            for i in order:
                record = records[i]
                if record is None or record[0] == 0 or record[1] == 0 or len(record[4]) == 0:
                    continue
                decoded = decodes(record[4])
                if decoded is None:
                    continue
                box = place(strikes[i], record)
                drawn = f"image {decoded[0]} {decoded[1]} " + " ".join(number(v) for v in box)
                break
            lines.append(f"size {size} {drawn}")
    path = os.path.join(HERE, f"{os.path.splitext(font_name)[0]}-fonttools.txt")
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        file.write("\n".join(lines) + "\n")
    print(f"{path}: {sum(1 for line in lines if line.startswith('glyph'))} bitmap glyphs")


def main():
    for font_name, locations in CASES.items():
        for location in locations:
            write(font_name, location)
    for font_name, locations in PHANTOM_CASES.items():
        for location in locations:
            write_phantom_advances(font_name, location)
    for font_name, locations in COLR_CASES.items():
        for location in locations:
            write_colr(font_name, location)
    for font_name, sizes in CBDT_CASES.items():
        write_cbdt(font_name, sizes)
    return 0


if __name__ == "__main__":
    sys.exit(main())
