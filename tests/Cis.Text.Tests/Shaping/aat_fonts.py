"""Builds the test fonts with Apple layout tables and the legacy kern table (AatTest-*.ttf), for make_shaping_reference.py.

The fonts are made here from nothing, so they carry no one else's license: simple rectangles for ASCII letters, a few
punctuation marks and three combining marks, with GDEF classes, and optionally a GPOS that attaches the marks. Their
kern tables are assembled byte by byte, to reach the formats and header forms fontTools doesn't write and to break
them on purpose.

Glyph ids follow GLYPHS, so the tables below name glyphs by their position there.
"""

import os
import struct

LOWER = "abcdefghijklmnopqrstuvwxyz"
UPPER = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
MARKS = {"gravecomb": 0x0300, "acutecomb": 0x0301, "dotbelowcomb": 0x0323}
PUNCTUATION = {"space": 0x20, "period": 0x2E, "comma": 0x2C, "hyphen": 0x2D}
GLYPHS = [".notdef"] + list(PUNCTUATION) + list(LOWER) + list(UPPER) + list(MARKS)
GID = {name: i for i, name in enumerate(GLYPHS)}

# GPOS for the fonts that keep one: mark attachment everywhere, and kern only for the Turkish language system, so
# that language has GPOS kerning (the kern table is then ignored) and the others don't.
GPOS_FEA = """
languagesystem DFLT dflt;
languagesystem latn dflt;
languagesystem latn TRK;
@BASES = [%s];
@MARKS = [%s];
table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;
markClass [gravecomb acutecomb] <anchor 125 600> @TOP;
markClass [dotbelowcomb] <anchor 125 0> @BOTTOM;
feature mark { pos base @BASES <anchor 200 760> mark @TOP <anchor 200 -60> mark @BOTTOM; } mark;
feature kern { script latn; language TRK exclude_dflt; pos A V -70; pos T o -60; } kern;
""" % (" ".join(list(LOWER) + list(UPPER)), " ".join(MARKS))

GDEF_FEA = """
@BASES = [%s];
@MARKS = [%s];
table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;
""" % (" ".join(list(LOWER) + list(UPPER)), " ".join(MARKS))


def advance(name):
    if name in MARKS:
        return 250
    if name in PUNCTUATION:
        return {"space": 260, "period": 220, "comma": 230, "hyphen": 300}[name]
    if name in LOWER:
        return 400 + 20 * (LOWER.index(name) % 10)
    if name in UPPER:
        return 600 + 10 * (UPPER.index(name) % 7)
    return 500


def base_font(gpos):
    """The glyphs, cmap and metrics, with GDEF, and with GPOS_FEA's GPOS when `gpos` is true."""
    from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
    from fontTools.fontBuilder import FontBuilder
    from fontTools.pens.ttGlyphPen import TTGlyphPen

    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(GLYPHS)
    cmap = {ord(c): c for c in LOWER + UPPER}
    cmap.update({u: n for n, u in MARKS.items()})
    cmap.update({u: n for n, u in PUNCTUATION.items()})
    fb.setupCharacterMap(cmap)
    glyphs = {}
    for name in GLYPHS:
        width = advance(name)
        pen = TTGlyphPen(None)
        if name != "space":
            if name in MARKS:
                box = (40, -150, 210, -50) if name == "dotbelowcomb" else (40, 560, 210, 700)
            else:
                box = (40, 0, width - 40, 700 if name in UPPER else 500)
            pen.moveTo((box[0], box[1]))
            pen.lineTo((box[0], box[3]))
            pen.lineTo((box[2], box[3]))
            pen.lineTo((box[2], box[1]))
            pen.closePath()
        glyphs[name] = pen.glyph()
    fb.setupGlyf(glyphs)
    fb.setupHorizontalMetrics({n: (advance(n), 0 if n == "space" else 40) for n in GLYPHS})
    fb.setupHorizontalHeader(ascent=900, descent=-200)
    # Fixed timestamps keep the files the same from build to build.
    fb.setupHead(created=3880000000, modified=3880000000)
    fb.font.recalcTimestamp = False
    fb.setupNameTable({"familyName": "Cis AAT Test", "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=900, sTypoDescender=-200, usWinAscent=900, usWinDescent=200)
    fb.setupPost()
    font = fb.font
    addOpenTypeFeaturesFromString(font, GPOS_FEA if gpos else GDEF_FEA)
    return font


def raw_table(tag, data):
    from fontTools.ttLib.tables.DefaultTable import DefaultTable
    table = DefaultTable(tag)
    table.data = data
    return table


# --- kern ---

def search_header(count, unit, wide=False):
    power = 1 << (count.bit_length() - 1) if count else 0
    entry_selector = power.bit_length() - 1 if count else 0
    values = (count, power * unit, entry_selector, (count - power) * unit)
    return struct.pack(">IIII" if wide else ">HHHH", *values)


def pairs_body(pairs):
    """Format 0: the pairs (left, right, value), sorted."""
    rows = sorted((GID[l], GID[r], v) for l, r, v in pairs)
    return search_header(len(rows), 6) + b"".join(struct.pack(">HHh", *row) for row in rows)


def class_array_body(header_size, left, right, values):
    """Format 2: `left` and `right` map glyphs to row and column numbers; values[row][column]."""
    columns = len(values[0])
    row_width = 2 * columns

    def class_table(classes, scale, base):
        glyphs = sorted(GID[g] for g in classes)
        first, last = glyphs[0], glyphs[-1]
        by_gid = {GID[g]: n for g, n in classes.items()}
        return struct.pack(">HH", first, last - first + 1) + b"".join(
            struct.pack(">H", base + scale * by_gid[g] if g in by_gid else 0) for g in range(first, last + 1))

    fields = header_size + 8
    right_table = class_table(right, 2, 0)
    left_offset = fields + len(right_table)
    left_size = 4 + 2 * (max(GID[g] for g in left) - min(GID[g] for g in left) + 1)
    array_offset = left_offset + left_size
    left_table = class_table(left, row_width, array_offset)
    array = b"".join(struct.pack(">h", v) for row in values for v in row)
    return struct.pack(">HHHH", row_width, left_offset, fields, array_offset) + right_table + left_table + array


def index_array_body(glyph_count, values, left, right, indices):
    """Format 3: 8-bit classes of the first `glyph_count` glyphs, and indices[left][right] into `values`."""
    left_classes = [0] * glyph_count
    right_classes = [0] * glyph_count
    for g, n in left.items():
        left_classes[GID[g]] = n
    for g, n in right.items():
        right_classes[GID[g]] = n
    rows, columns = len(indices), len(indices[0])
    return (struct.pack(">HBBBB", glyph_count, len(values), rows, columns, 0)
            + b"".join(struct.pack(">h", v) for v in values)
            + bytes(left_classes) + bytes(right_classes) + bytes(i for row in indices for i in row))


def state_machine_body(classes, states, entries, values, bad_state=False):
    """
    Format 1, the old state table of Apple's kern: `classes` maps glyphs to classes (4 and up), `states` lists rows of
    entry numbers per class, `entries` (state number, flags, value list name or None), and `values` the value lists.
    The state machine starts right after the 8-byte subtable header; offsets count from there. With `bad_state`, the
    last entry goes to a state before the state array.
    """
    n_classes = len(states[0])
    glyphs = sorted(GID[g] for g in classes)
    first, last = glyphs[0], glyphs[-1]
    by_gid = {GID[g]: n for g, n in classes.items()}
    class_table = struct.pack(">HH", first, last - first + 1) + bytes(by_gid.get(g, 1) for g in range(first, last + 1))
    class_offset = 10
    state_offset = class_offset + len(class_table)
    state_array = b"".join(bytes(row) for row in states)
    entry_offset = state_offset + len(state_array)
    entry_offset += entry_offset % 2
    value_offset = entry_offset + 4 * len(entries)
    value_bytes, value_at = b"", {}
    for name, list_ in values.items():
        value_at[name] = value_offset + len(value_bytes)
        value_bytes += b"".join(struct.pack(">h", v) for v in list_)
    entry_bytes = b""
    for i, (state, flags, value) in enumerate(entries):
        new_state = state_offset + state * n_classes
        if bad_state and i == len(entries) - 1:
            new_state = state_offset - n_classes
        entry_bytes += struct.pack(">HH", new_state, flags | (value_at[value] if value else 0))
    body = struct.pack(">HHHHH", n_classes, class_offset, state_offset, entry_offset, value_offset)
    body += class_table + state_array
    body += b"\0" * (entry_offset - len(body))
    return body + entry_bytes + value_bytes


def kern_table(subtables, apple):
    """`subtables` are (format, coverage, body) or (format, coverage, body, length) with a length to write instead."""
    out = struct.pack(">II", 0x00010000, len(subtables)) if apple else struct.pack(">HH", 0, len(subtables))
    for subtable in subtables:
        fmt, coverage, body = subtable[:3]
        length = subtable[3] if len(subtable) > 3 else (8 if apple else 6) + len(body)
        if apple:
            out += struct.pack(">IBBH", length, coverage, fmt, 0) + body
        else:
            out += struct.pack(">HHBB", 0, length, fmt, coverage) + body
    return out


# OpenType coverage bits, and Apple's.
OT_HORIZONTAL, OT_CROSS = 0x01, 0x04
AAT_VERTICAL, AAT_CROSS, AAT_VARIATION = 0x80, 0x40, 0x20

PAIRS = [("A", "V", -120), ("V", "A", -120), ("T", "o", -90), ("a", "v", -30), ("v", "a", -31), ("f", "f", 25),
         ("L", "T", -15), ("o", "period", 12)]


def kern_classes(header_size):
    return class_array_body(header_size, {"T": 0, "V": 1, "W": 1, "Y": 1}, {"o": 1, "e": 1, "a": 1, "period": 2, "comma": 2},
                            [[0, -80, -40], [0, -50, -100]])


def kern_indices():
    # L, P and F kern before T, Y, V and the period and comma; K is in a class past the count, and the index for
    # (P, comma) points past the values (to bytes of the class arrays that aren't 0): both kern by nothing.
    return index_array_body(len(GLYPHS) - 3, [0, -110, -50, 77],
                            {"L": 1, "P": 1, "F": 1, "K": 7},
                            {"T": 1, "Y": 1, "V": 1, "period": 2, "comma": 3},
                            [[0, 0, 0, 0], [0, 1, 2, 4 + GID["L"] // 2]])


# A state machine that kerns a vowel after T: T pushes itself; the vowel pushes itself and pops both, kerning the
# vowel by -40 and T by -20 (the odd value ends the list, before the 33 after it). A hyphen after T goes back to the
# start without advancing; x stays in the start state without advancing, forever but for the buffer's operation limit.
T_VOWEL_MACHINE = dict(
    classes={"T": 4, "a": 5, "e": 5, "o": 5, "hyphen": 6, "x": 7},
    states=[[0, 0, 0, 0, 1, 0, 0, 4], [0, 0, 0, 0, 1, 0, 0, 4], [0, 0, 0, 0, 1, 2, 3, 0]],
    entries=[(0, 0, None), (2, 0x8000, None), (0, 0x8000, "vowel"), (0, 0x4000, None), (0, 0x4000, None)],
    values={"vowel": [-40, -19, 33]},
)

# Across the line: b rises by 80, and d drops back to the line, taking the glyphs after each with it.
RISE_MACHINE = dict(
    classes={"b": 4, "d": 5},
    states=[[0, 0, 0, 0, 1, 2], [0, 0, 0, 0, 1, 2]],
    entries=[(0, 0, None), (0, 0x8000, "rise"), (0, 0x8000, "reset")],
    values={"rise": [81], "reset": [-32767]},
)

# Across the line again: d rises by 50, but only if still chained, which RISE_MACHINE's reset undoes.
RISE_D_MACHINE = dict(
    classes={"d": 4},
    states=[[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]],
    entries=[(0, 0, None), (0, 0x8000, "rise")],
    values={"rise": [51]},
)


def kern_fonts():
    """The kern test fonts: name, whether it has GPOS, and the kern table."""
    ot = kern_table([
        (0, OT_HORIZONTAL, pairs_body(PAIRS)),
        (2, OT_HORIZONTAL, kern_classes(6)),
        (3, OT_HORIZONTAL, kern_indices()),
        (0, 0, pairs_body([("A", "V", 500)])),  # vertical: never applies
        (7, OT_HORIZONTAL, b"\0" * 8),  # an unknown format: skipped
        # The last subtable's length is too small; HarfBuzz reads it to the end of the table anyway.
        (0, OT_HORIZONTAL, pairs_body([("K", "a", -45), ("r", "comma", -35)]), 10),
    ], apple=False)
    ot_cross = kern_table([
        (0, OT_HORIZONTAL | OT_CROSS, pairs_body([("a", "b", 60), ("b", "c", -30)])),
        (0, OT_HORIZONTAL, pairs_body(PAIRS)),
    ], apple=False)
    apple = kern_table([
        (1, 0, state_machine_body(**T_VOWEL_MACHINE)),
        (1, AAT_CROSS, state_machine_body(**RISE_MACHINE)),
        (1, AAT_CROSS, state_machine_body(**RISE_D_MACHINE)),
        (0, 0, pairs_body(PAIRS)),
        (2, 0, kern_classes(8)),
        (3, 0, kern_indices()),
        (0, AAT_VARIATION, pairs_body([("A", "V", 300)])),  # a variation subtable: not applied
        (0, AAT_VERTICAL, pairs_body([("A", "V", 400)])),
    ], apple=True)
    apple_machine = kern_table([(1, 0, state_machine_body(**T_VOWEL_MACHINE)), (0, 0, pairs_body(PAIRS))], apple=True)
    # The first subtable claims more pairs than it holds; only the last subtable may run past its length, so the
    # table is rejected.
    bad_body = pairs_body(PAIRS)
    bad = kern_table([
        (0, OT_HORIZONTAL, struct.pack(">H", len(PAIRS) + 3) + bad_body[2:]),
        (0, OT_HORIZONTAL, pairs_body([("K", "a", -45)])),
    ], apple=False)
    # A state machine that goes to a state before its state array is rejected, and the table with it.
    bad_state = kern_table([
        (1, 0, state_machine_body(**T_VOWEL_MACHINE, bad_state=True)),
        (0, 0, pairs_body(PAIRS)),
    ], apple=True)
    return [
        ("AatTest-Kern.ttf", True, ot),
        ("AatTest-KernCross.ttf", True, ot_cross),
        ("AatTest-KernApple.ttf", False, apple),
        ("AatTest-KernMachine.ttf", False, apple_machine),
        ("AatTest-KernBad.ttf", False, bad),
        ("AatTest-KernBadState.ttf", False, bad_state),
    ]


def build(font_dir):
    for name, gpos, kern in kern_fonts():
        font = base_font(gpos)
        font["kern"] = raw_table("kern", kern)
        font.save(os.path.join(font_dir, name))
    return [name for name, _, _ in kern_fonts()]
