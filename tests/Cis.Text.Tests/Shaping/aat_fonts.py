"""Builds the test fonts with Apple layout tables (kerx, ankr, morx, mort, feat, ltag, trak) and the legacy kern table (AatTest-*.ttf), for make_shaping_reference.py.

Two more are built on the same glyphs: one whose GDEF HarfBuzz ignores by its tables' lengths, and its twin.

The fonts are made here from nothing, so they carry no one else's license: simple rectangles for ASCII letters, a few
punctuation marks and three combining marks, with GDEF classes, and optionally a GPOS that attaches the marks. Their
kern, kerx, ankr, morx, mort, feat, trak and STAT tables are assembled byte by byte, to reach the formats and header
forms fontTools doesn't write and to break them on purpose.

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


# --- kerx and ankr ---

def _value(v, size):
    return v.to_bytes(size, "big", signed=v < 0)


def lookup(fmt, mapping, value_size=2, unit_size=None):
    """
    An AAT lookup table of format 0, 2, 4, 6, 8 or 10 mapping glyph names to values; glyphs it leaves out have none
    (0 in formats 0, 8 and 10). Format 10's values take `unit_size` bytes (value_size by default).
    """
    items = sorted((GID[g], v) for g, v in mapping.items())
    by_gid = dict(items)

    def bin_search(unit, units):
        power = 1 << (units.bit_length() - 1) if units else 0
        return struct.pack(">HHHHH", unit, units, power * unit, max(power.bit_length() - 1, 0), (units - power) * unit)

    if fmt == 0:
        return struct.pack(">H", 0) + b"".join(_value(by_gid.get(g, 0), value_size) for g in range(len(GLYPHS)))
    if fmt in (8, 10):
        first, last = items[0][0], items[-1][0]
        values = [by_gid.get(g, 0) for g in range(first, last + 1)]
        if fmt == 8:
            return struct.pack(">HHH", 8, first, len(values)) + b"".join(_value(v, value_size) for v in values)
        size = unit_size or value_size
        return struct.pack(">HHHH", 10, size, first, len(values)) + b"".join(_value(v, size) for v in values)
    if fmt == 6:
        unit = 2 + value_size
        units = [struct.pack(">H", g) + _value(v, value_size) for g, v in items] + [b"\xff\xff" + b"\0" * value_size]
        return struct.pack(">H", 6) + bin_search(unit, len(units)) + b"".join(units)
    # Formats 2 and 4: segments of consecutive glyphs, with one value (2) or an array of values (4).
    segments = []
    for g, v in items:
        if segments and segments[-1][1] == g - 1 and (fmt == 4 or segments[-1][2] == v):
            segments[-1][1] = g
            segments[-1][3].append(v)
        else:
            segments.append([g, g, v, [v]])
    if fmt == 2:
        unit = 4 + value_size
        units = [struct.pack(">HH", last, first) + _value(v, value_size) for first, last, v, _ in segments]
        units.append(b"\xff\xff\xff\xff" + b"\0" * value_size)
        return struct.pack(">H", 2) + bin_search(unit, len(units)) + b"".join(units)
    head = 2 + 10 + 6 * (len(segments) + 1)
    units, arrays = [], b""
    for first, last, _, values in segments:
        units.append(struct.pack(">HHH", last, first, head + len(arrays)))
        arrays += b"".join(_value(v, value_size) for v in values)
    units.append(b"\xff\xff\xff\xff\0\0")
    return struct.pack(">H", 4) + bin_search(6, len(units)) + b"".join(units) + arrays


def extended_machine(classes, states, entries, field, tail, class_format=2):
    """
    The extended state table of kerx formats 1 and 4: `classes` maps glyphs to classes (4 and up) through a lookup of
    `class_format`, `states` lists rows of entry numbers per class (rows 0 and 1 are the start states), and `entries`
    are (new state, flags, data). After the 16-byte header comes a 32-bit field, field(offset of `tail`), and `tail`
    follows the entries. Offsets count from the start of the state table.
    """
    class_table = lookup(class_format, classes)
    class_offset = 20
    state_offset = class_offset + len(class_table)
    state_offset += state_offset % 2
    state_array = b"".join(struct.pack(">%dH" % len(row), *row) for row in states)
    entry_offset = state_offset + len(state_array)
    entry_bytes = b"".join(struct.pack(">HHH", state, flags, data) for state, flags, data in entries)
    tail_offset = entry_offset + len(entry_bytes)
    head = struct.pack(">IIIII", len(states[0]), class_offset, state_offset, entry_offset, field(tail_offset))
    body = head + class_table
    body += b"\0" * (state_offset - len(body))
    return body + state_array + entry_bytes + tail


def kerx_pairs(pairs):
    rows = sorted((GID[l], GID[r], v) for l, r, v in pairs)
    return search_header(len(rows), 6, wide=True) + b"".join(struct.pack(">HHh", *row) for row in rows)


def kerx_table(subtables, version=2, coverage=None):
    """
    `subtables` are (format, coverage bits, body) or (format, bits, body, tuple count). With `coverage` (version 3),
    the offsets after the subtables; an int names the bitfield after them, one per glyph (all set).
    """
    out = struct.pack(">HHI", version, 0, len(subtables))
    for subtable in subtables:
        fmt, bits, body = subtable[:3]
        tuples = subtable[3] if len(subtable) > 3 else 0
        out += struct.pack(">III", 12 + len(body), bits | fmt, tuples) + body
    if coverage is not None:
        bitfield = b"\xff" * ((len(GLYPHS) + 7) // 8)
        offsets = [4 * len(coverage) + 0 if c == "field" else c for c in coverage]
        out += b"".join(struct.pack(">I", o) for o in offsets) + (bitfield if "field" in coverage else b"")
    return out


KERX_VERTICAL, KERX_CROSS, KERX_VARIATION, KERX_BACKWARDS = 0x80000000, 0x40000000, 0x20000000, 0x10000000
PUSH, DONT_ADVANCE, RESET, MARK = 0x8000, 0x4000, 0x2000, 0x8000
NO_ACTION = 0xFFFF


def kerx_tuples():
    """
    Format 0 with two-value tuples (a variation subtable, applied in kerx): each value is an offset from the subtable
    to its tuple, of which the first value kerns. One offset points past the subtable and one is negative: both kern
    by nothing.
    """
    pairs = [("W", "a", 0), ("W", "e", 0), ("W", "o", 0x7000), ("Y", "o", -2)]
    head = 12 + 16 + 6 * len(pairs)
    tuples = struct.pack(">hhhh", -66, 999, 17, -999)
    rows = []
    for l, r, v in pairs:
        if (l, r) == ("W", "a"):
            v = head
        elif (l, r) == ("W", "e"):
            v = head + 4
        rows.append((l, r, v))
    return kerx_pairs(rows) + tuples


def kerx_vowel_machine():
    """
    Format 1: T pushes itself; a vowel after it pushes itself and pops both, kerning the vowel by -40 and T by -20
    (the odd value ends the list, before the 33 after it). e resets the stack first, so only it kerns, and by the list
    at an odd byte offset (read from the even one before it). A hyphen after T goes back to the start without
    advancing; x stays in the start state without advancing.
    """
    states = [[0, 0, 0, 0, 1, 0, 0, 4, 0], [0, 0, 0, 0, 1, 0, 0, 4, 0], [0, 0, 0, 0, 1, 2, 3, 0, 5]]
    entries = [(0, 0, NO_ACTION), (2, PUSH, NO_ACTION), (0, PUSH, 0), (0, DONT_ADVANCE, NO_ACTION),
               (0, DONT_ADVANCE, NO_ACTION), (0, PUSH | RESET, 7)]
    actions = struct.pack(">hhhhh", -40, -19, 33, -50, -9)
    return extended_machine({"T": 4, "a": 5, "o": 5, "hyphen": 6, "x": 7, "e": 8}, states, entries,
                            lambda tail: tail, actions, class_format=6)


def kerx_backwards_machine():
    """Format 1, processed from last glyph to first: o after T (so before it, going backwards) pushes, T pops both."""
    states = [[0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 2]]
    entries = [(0, 0, NO_ACTION), (2, PUSH, NO_ACTION), (0, PUSH, 0)]
    return extended_machine({"o": 4, "T": 5}, states, entries, lambda tail: tail, struct.pack(">hh", -24, -11),
                            class_format=8)


def kerx_classes():
    """Format 2: rows of Y and P by a format 4 lookup, columns of vowels and the period by format 0; index = row + column."""
    rows = lookup(4, {"Y": 0, "P": 3})
    columns = lookup(0, {"a": 1, "o": 1, "period": 2})
    fields = 12 + 16
    array = fields + len(rows) + len(columns)
    values = struct.pack(">hhhhhh", 0, -61, -83, 0, -27, -95)
    return struct.pack(">IIII", 6, fields, fields + len(rows), array) + rows + columns + values


ANCHORS = {**{g: [(200, 760), (200, -60)] for g in LOWER}, "gravecomb": [(125, 600)], "acutecomb": [(125, 600)],
           "dotbelowcomb": [(125, 0)]}


def ankr_table(anchors=ANCHORS, bad_lookup=False):
    """Anchor points per glyph, by a format 2 lookup of offsets into the anchor data (glyphs with the same share)."""
    data, at, offsets = b"", {}, {}
    for g, points in anchors.items():
        key = tuple(points)
        if key not in at:
            at[key] = len(data)
            data += struct.pack(">I", len(points)) + b"".join(struct.pack(">hh", *p) for p in points)
        offsets[g] = at[key]
    table = lookup(2, offsets)
    lookup_offset = 0x7FFF0 if bad_lookup else 12
    return struct.pack(">HHII", 0, 0, lookup_offset, 12 + len(table)) + table + data


def kerx_anchor_machine(action_type, classes, actions):
    """
    Format 4: a base (class 4) is marked; a glyph of class 5 and up attaches to the last one marked, by action
    (class - 5) of `actions`, which are packed as the action type needs. Class 8 is marked too, but its action lies
    past the subtable, so it neither attaches nor becomes the mark.
    """
    n = 4 + 1 + 4
    row = [0, 0, 0, 0, 1, 2, 3, 4, 5]
    entries = [(0, 0, NO_ACTION), (0, MARK, NO_ACTION), (0, 0, 0), (0, 0, 1), (0, 0, 2), (0, MARK, 0x7FFF)]
    assert len(row) == n
    return extended_machine(classes, [row, row], entries, lambda tail: (action_type << 30) | tail, actions)


def kerx_array_long():
    """
    Format 6 with 32-bit values: rows by a format 8 lookup, columns by format 10 with 24-bit values. Y's row plus o's
    column wraps past 32 bits (to the index of K and a), and Q's row times 4 does: both kern by nothing. The glyphs
    from K to Z without a row of their own are in row 0. Without tuples, the vector offset (past the table) isn't
    checked.
    """
    rows = lookup(8, {"K": 0, "X": 3, "Q": 0x40000000, "Y": 0xFFFFFFFF, "Z": 0}, value_size=4)
    columns = lookup(10, {"a": 1, "o": 2, "x": 0, "Z": 0xFFFFFF}, value_size=4, unit_size=3)
    head = 12 + 24
    values = struct.pack(">iiiiii", 0, -1234, 75, 0, -31, 0)
    body = struct.pack(">IHHIIII", 1, 2, 3, head, head + len(rows), head + len(rows) + len(columns), 0xFFFFFF00)
    return body + rows + columns + values


def kerx_array_short(vector_offset=None):
    """
    Format 6 with 16-bit values and one-value tuples: rows by format 10 with 32-bit units (the value is cut to 16 bits,
    so 0x10002 is row 2), columns by format 6; each value is an offset from the vector to its tuple.
    """
    rows = lookup(10, {"F": 0x10002, "L": 0}, value_size=2, unit_size=4)
    columns = lookup(6, {"a": 0, "o": 1, "comma": 1})
    head = 12 + 24
    array = head + len(rows) + len(columns)
    vector = array + 8
    values = struct.pack(">hhhh", 0, 2, 4, 6)
    tuples = struct.pack(">hhhh", 0, -44, 38, -57)
    body = struct.pack(">IHHIIII", 0, 2, 2, head, head + len(rows), array, vector if vector_offset is None else vector_offset)
    return body + rows + columns + values + tuples


def kerx_subtables():
    bases = {g: 4 for g in LOWER}
    return [
        (0, KERX_CROSS, kerx_pairs([("b", "c", 70), ("c", "d", -25)])),
        (0, 0, kerx_pairs(PAIRS)),
        (0, KERX_VARIATION, kerx_tuples(), 2),
        (1, 0, kerx_vowel_machine()),
        (1, KERX_BACKWARDS, kerx_backwards_machine()),
        (2, 0, kerx_classes()),
        (6, 0, kerx_array_long()),
        (6, 0, kerx_array_short(), 1),
        # Marks onto lowercase bases by ankr's points: grave on top, dot below below; acute names the base point
        # just past the base's two, so it sits at the base's origin.
        (4, 0, kerx_anchor_machine(1, {**bases, "gravecomb": 5, "dotbelowcomb": 6, "acutecomb": 7, "comma": 8},
                                   struct.pack(">HHHHHH", 0, 0, 1, 0, 2, 0))),
        # Marks onto capitals by coordinates in the subtable.
        (4, 0, kerx_anchor_machine(2, {**{g: 4 for g in UPPER}, "dotbelowcomb": 5, "gravecomb": 6},
                                   struct.pack(">hhhhhhhh", 300, -20, 125, 0, 310, 720, 125, 600))),
        # By outline points, which there are none of: nothing changes.
        (4, 0, kerx_anchor_machine(0, {"o": 4, "acutecomb": 5}, struct.pack(">HH", 0, 0))),
        # Attachment without moving: i's dot below keeps what the first anchor subtable gave it, attached to i.
        (4, 0, kerx_anchor_machine(3, {"i": 4, "dotbelowcomb": 5}, b"")),
        (0, KERX_VERTICAL, kerx_pairs([("A", "V", 999)])),
        (3, 0, kern_indices()),  # kern's format 3, not one of kerx's: skipped
    ]


def kerx_fonts():
    """The kerx test fonts: name, GPOS, GSUB, and the kerx, ankr and kern tables (None where the font has none)."""
    subtables = kerx_subtables()
    coverage = [0xFFFFFFFF, 0] + ["field"] * (len(subtables) - 2)
    full = kerx_table(subtables, version=3, coverage=coverage)
    # A kern table, which kerx keeps from applying.
    kern = kern_table([(0, OT_HORIZONTAL, pairs_body([("x", "y", -300), ("A", "V", 200)]))], apple=False)
    simple = kerx_table([(0, 0, kerx_pairs(PAIRS))])
    # The last coverage offset points past the table: the table is rejected.
    bad = kerx_table(subtables, version=3, coverage=coverage[:-1] + [0x10000])
    anchors_only = kerx_table([subtables[8]])
    # A subtable with tuples whose vector lies past it: the table is rejected.
    bad_vector = kerx_table([(0, 0, kerx_pairs(PAIRS)), (6, 0, kerx_array_short(vector_offset=0x10000), 1)])
    return [
        ("AatTest-Kerx.ttf", True, False, full, ankr_table(), kern),
        ("AatTest-KerxGsub.ttf", True, True, simple, None, None),
        ("AatTest-KerxBad.ttf", True, False, bad, ankr_table(), None),
        ("AatTest-KerxBadAnchors.ttf", False, False, anchors_only, ankr_table(bad_lookup=True), None),
        ("AatTest-KerxBadVector.ttf", True, False, bad_vector, None, None),
        ("AatTest-KerxEmpty.ttf", True, False, kerx_table([]), None, kern),
        ("AatTest-KerxOld.ttf", True, False, struct.pack(">HHI", 1, 0, 1) + simple[8:], None, None),
    ]


GSUB_FEA = """
feature salt { sub a by e; } salt;
"""


# --- morx, mort and feat ---

# Entry flags of the metamorphosis subtables.
MARK_FIRST, MARK_LAST = 0x8000, 0x2000  # rearrangement (DONT_ADVANCE is 0x4000 in every type)
SET_MARK = 0x8000  # contextual and insertion
SET_COMPONENT, PERFORM_ACTION = 0x8000, 0x2000  # ligature
CURRENT_BEFORE, MARKED_BEFORE = 0x0800, 0x0400  # insertion
LIG_LAST, LIG_STORE = 0x80000000, 0x40000000
# Coverage bits of a subtable, and its types.
MORX_VERTICAL, MORX_BACKWARDS, MORX_ALL_DIRECTIONS, MORX_LOGICAL = 0x80, 0x40, 0x20, 0x10
REARRANGEMENT, CONTEXTUAL, LIGATURE, NONCONTEXTUAL, INSERTION = 0, 1, 2, 4, 5
# Apple feature types and selectors (HarfBuzz's feature_mappings): liga on and off, dlig on, small capitals of the
# deprecated letter case type, character alternatives, lower case numbers.
LIGATURES, LIGA_ON, LIGA_OFF, DLIG_ON = 1, 2, 3, 4
LETTER_CASE, SMALL_CAPS = 3, 3
CHARACTER_ALTERNATIVES = 17
NUMBER_CASE, LOWER_CASE_NUMBERS = 21, 0


def insertion_count(current=0, marked=0):
    return (current << 5) | marked


def morph_machine(extended, classes, states, entries, data_count, fields, tail, class_format=2):
    """
    The state table of a metamorphosis subtable, in morx's extended form or mort's: `classes` maps glyphs to classes
    (4 and up; any glyph left out is out of bounds), by a lookup of `class_format` (morx) or a class array (mort);
    `states` lists rows of entry numbers per class (rows 0 and 1 are the start states); `entries`(tail offset) gives
    (new state, flags, data...) with `data_count` values, the new state as an index (mort's byte offsets are worked
    out here). After the header come the offsets `fields`(tail offset) and, after the entries, `tail`(tail offset).
    Offsets count from the start of the state table.
    """
    n_classes = len(states[0])
    word = "I" if extended else "H"
    header_size = (16 if extended else 8) + len(fields(0)) * (4 if extended else 2)
    if extended:
        # Formats that have a value for every glyph (0) or every glyph in a range (8) give the rest class 1, not 0
        # (which is the end of the text).
        if class_format == 0:
            classes = {g: classes.get(g, 1) for g in GLYPHS}
        elif class_format == 8:
            gids = sorted(GID[g] for g in classes)
            classes = {g: classes.get(g, 1) for g in GLYPHS[gids[0]:gids[-1] + 1]}
        class_table = lookup(class_format, classes)
    else:
        glyphs = sorted(GID[g] for g in classes)
        first, last = glyphs[0], glyphs[-1]
        by_gid = {GID[g]: n for g, n in classes.items()}
        class_table = struct.pack(">HH", first, last - first + 1) + bytes(by_gid.get(g, 1) for g in range(first, last + 1))
    class_offset = header_size
    state_offset = class_offset + len(class_table)
    state_offset += state_offset % 2
    if extended:
        state_array = b"".join(struct.pack(">%dH" % n_classes, *row) for row in states)
    else:
        state_array = b"".join(bytes(row) for row in states)
    entry_offset = state_offset + len(state_array)
    entry_offset += entry_offset % 2
    entry_size = 4 + 2 * data_count
    tail_offset = entry_offset + entry_size * len(entries(0))
    tail_offset += tail_offset % 4
    entry_bytes = b""
    for state, flags, *data in entries(tail_offset):
        assert len(data) == data_count
        new_state = state if extended else state_offset + state * n_classes
        entry_bytes += struct.pack(">HH%dH" % data_count, new_state, flags, *[d & 0xFFFF for d in data])
    head = struct.pack(">" + word * 4, n_classes, class_offset, state_offset, entry_offset)
    head += b"".join(struct.pack(">" + word, f) for f in fields(tail_offset))
    body = head + class_table
    body += b"\0" * (state_offset - len(body))
    body += state_array
    body += b"\0" * (entry_offset - len(body))
    body += entry_bytes
    body += b"\0" * (tail_offset - len(body))
    return body + tail(tail_offset)


def rearrangement_subtable(extended):
    """
    p marks the first glyph; q, r and v after it mark the last and rearrange the stretch by verbs 3 (AxD => DxA), 15
    (ABxCD => DCxBA) and 9 (AxCD => DCxA); glyphs between them (out of bounds) carry on. w marks the last glyph
    without rearranging, and q after it rearranges up to the w by verb 3. q without a p before it rearranges from the
    start of the text by verb 1 (Ax => xA).
    """
    #        EOT OOB DEL EOL p  q  r  v  w
    start = [0, 0, 0, 0, 1, 6, 0, 0, 0]
    marked = [0, 2, 2, 0, 1, 3, 4, 5, 7]
    after_last = [0, 8, 8, 0, 1, 9, 0, 0, 7]
    entries = [(0, 0), (2, MARK_FIRST), (2, 0), (0, MARK_LAST | 3), (0, MARK_LAST | 15), (0, MARK_LAST | 9),
               (0, MARK_LAST | 1), (3, MARK_LAST), (3, 0), (0, 3)]
    return morph_machine(extended, {"p": 4, "q": 5, "r": 6, "v": 7, "w": 8}, [start, start, marked, after_last],
                         lambda t: entries, 0, lambda t: [], lambda t: b"", class_format=6)


# The contextual subtable's substitutions: f to F (the marked glyph), g to a dot below (the current one), h (and e) to
# H (and E) at the end of the text, and e to itself.
CONTEXTUAL_SUBSTITUTIONS = [({"f": "F"}, 2), ({"g": "dotbelowcomb"}, 6), ({"h": "H", "e": "E"}, 4), ({"e": "e"}, 8)]


def contextual_subtable(extended):
    """
    f marks itself; g after it (out-of-bounds glyphs between) substitutes the marked f with F and itself with a dot
    below, which takes a mark's class. h marks itself, and at the end of the text the marked glyph becomes H; in the
    start state too, but only a glyph that was marked: e substitutes itself, which makes it start the subtable, but
    never marks itself, so text with e and no f or h ends with nothing to substitute. A second f after f marks it
    instead. The substitutions are lookups of formats 2, 6, 4 and 8 (morx), or arrays at signed offsets from the
    glyph id (mort).
    """
    #        EOT OOB DEL EOL f  g  h  e
    start = [5, 0, 0, 0, 1, 0, 3, 8]
    after_f = [0, 2, 2, 0, 1, 4, 3, 2]
    after_h = [6, 7, 7, 0, 1, 0, 3, 7]
    no = 0xFFFF if extended else 0

    def tail(at):
        if extended:
            lookups = [lookup(fmt, {k: GID[v] for k, v in mapping.items()}) for mapping, fmt in CONTEXTUAL_SUBSTITUTIONS]
            out, offset = b"", 4 * len(lookups)
            for table in lookups:
                out += struct.pack(">I", offset)
                offset += len(table)
            return out + b"".join(lookups)
        # Arrays of glyphs by glyph id, each over the glyphs it substitutes.
        out = b""
        for mapping, _ in CONTEXTUAL_SUBSTITUTIONS:
            gids = sorted(GID[g] for g in mapping)
            by_gid = {GID[k]: GID[v] for k, v in mapping.items()}
            out += b"".join(struct.pack(">H", by_gid.get(g, 0)) for g in range(gids[0], gids[-1] + 1))
        return out

    def index(at, i):
        """The value an entry names substitution i by: its index (morx), or its array's offset in words from the
        start of the state table, less the first glyph id it covers (mort; negative when that's further)."""
        if extended:
            return i
        offset = at
        for mapping, _ in CONTEXTUAL_SUBSTITUTIONS[:i]:
            gids = sorted(GID[g] for g in mapping)
            offset += 2 * (gids[-1] - gids[0] + 1)
        return offset // 2 - min(GID[g] for g in CONTEXTUAL_SUBSTITUTIONS[i][0])

    def entries(at):
        return [(0, 0, no, no), (2, SET_MARK, no, no), (2, 0, no, no), (3, SET_MARK, no, no),
                (0, 0, index(at, 0), index(at, 1)), (0, 0, index(at, 2), no), (0, 0, index(at, 2), no), (3, 0, no, no),
                (0, 0, no, index(at, 3))]

    return morph_machine(extended, {"f": 4, "g": 5, "h": 6, "e": 7}, [start, start, after_f, after_h], entries, 2,
                         lambda t: [t], tail, class_format=2)


def ligature_subtable(extended):
    """
    x y z forms X; x y before a space forms Y there, but not at the end of the text, where actions do nothing (marks
    between the components are carried over). s t u forms U at the u, stored, and then (morx only) U at the s, from
    the sum of all three, deleting the rest; a second t after s t is pushed twice without advancing, which counts
    once. t u forms a grave accent at the u, stored, and the stack runs out before an action marked last, so the
    accent stays (with a mark's class). A component's value is found by a signed offset from its glyph id: region 0
    of the values, for the last component popped, starts at s (so its offset is negative); region 1 holds every
    glyph's; region 2 holds u's alone. The values add up to the ligature's index in morx, and to its offset from the
    start of the state table in mort, which regions 0 and 2 carry.
    """
    #             EOT OOB DEL EOL x  y  z  s  t   u   space
    start = [0, 0, 0, 0, 1, 0, 0, 4, 13, 0, 0]
    after_x = [0, 5, 5, 0, 1, 2, 0, 4, 0, 0, 0]
    after_xy = [10, 6, 6, 0, 1, 0, 3, 4, 0, 0, 7]
    after_s = [0, 0, 0, 0, 1, 0, 0, 4, 8, 0, 0]
    after_st = [0, 0, 0, 0, 1, 0, 0, 4, 11, 9, 0]
    after_stt = [0, 0, 0, 0, 1, 0, 0, 4, 12, 9, 0]
    after_t = [0, 0, 0, 0, 1, 0, 0, 4, 13, 14, 0]
    ligatures = ["Y", "X", "U", "S", "gravecomb"]
    low = GID["s"]
    # (glyphs covered, values, whether mort's values carry the ligatures' offset)
    regions = [
        (GLYPHS[low:GID["z"] + 1], {"z": 1, "y": 0, "u": 2}, True),
        (GLYPHS, {"s": 1}, False),
        (["t", "u"], {"u": 4}, True),
    ]
    region_at = [sum(len(r[0]) for r in regions[:i]) for i in range(len(regions))]
    # Per action, from the last component pushed: (region, flags).
    actions = [
        [(0, 0), (1, 0), (1, LIG_LAST)],  # z y x: 1 + 0 + 0
        [(0, 0), (1, LIG_LAST)],  # y x: 0 + 0
        [(0, LIG_STORE), (1, 0), (1, LIG_LAST)] if extended else [(0, LIG_LAST)],  # u (2), then t s: 2 + 0 + 1
        [(2, LIG_STORE), (1, 0), (1, 0)],  # u (4), t, and then none left
    ]
    starts = [sum(len(a) for a in actions[:i]) for i in range(len(actions))]
    n_actions = sum(len(a) for a in actions)
    n_values = sum(len(r[0]) for r in regions)

    def layout(at):
        comps_at = at + 4 * n_actions
        return at, comps_at, comps_at + 2 * n_values

    def tail(at):
        actions_at, comps_at, ligs_at = layout(at)
        out = b""
        for group in actions:
            for region, flags in group:
                offset = region_at[region] - GID[regions[region][0][0]]
                if not extended:
                    offset += comps_at // 2
                out += struct.pack(">I", flags | (offset & 0x3FFFFFFF))
        for glyphs, values, carries in regions:
            for g in glyphs:
                v = values.get(g, 0)
                if not extended:
                    # mort's values are byte offsets from the start of the state table.
                    v = 2 * v + (ligs_at if carries else 0)
                out += struct.pack(">H", v)
        return out + b"".join(struct.pack(">H", GID[g]) for g in ligatures)

    def entries(at):
        actions_at = layout(at)[0]
        rows = [(0, 0), (2, SET_COMPONENT), (3, SET_COMPONENT), (0, SET_COMPONENT, 0), (4, SET_COMPONENT), (2, 0),
                (3, 0), (0, DONT_ADVANCE, 1), (5, SET_COMPONENT), (0, SET_COMPONENT, 2), (0, 0, 1),
                (6, SET_COMPONENT | DONT_ADVANCE), (5, SET_COMPONENT), (7, SET_COMPONENT), (0, SET_COMPONENT, 3)]
        out = []
        for row in rows:
            state, flags = row[0], row[1]
            if extended:
                # morx names the first action by its index.
                out.append((state, flags | PERFORM_ACTION, starts[row[2]]) if len(row) > 2 else (state, flags, 0))
            else:
                # mort names the action by its offset from the start of the state table, in the flags.
                out.append((state, flags | (actions_at + 4 * starts[row[2]] if len(row) > 2 else 0)))
        return out

    classes = {"x": 4, "y": 5, "z": 6, "s": 7, "t": 8, "u": 9, "space": 10}
    states = [start, start, after_x, after_xy, after_s, after_st, after_stt, after_t]
    return morph_machine(extended, classes, states, entries, 1 if extended else 0, lambda t: list(layout(t)), tail,
                         class_format=4)


INSERTION_GLYPHS = ["comma", "period", "hyphen", "acutecomb"]


def insertion_subtable(extended):
    """
    m marks itself; n after it inserts a comma after the mark and a period before itself. n alone inserts an acute
    after itself, which takes a mark's class; i inserts a hyphen and an acute before itself, and so takes the acute's
    class itself (as in HarfBuzz, which sets each inserted glyph's class on the current glyph and copies it from
    there). k inserts a period after itself without advancing, so that it sees k again, in a state where k only
    advances. Z does the same in the start state, over and over until the buffer's limits stop it, and R inserts two
    glyphs after the mark the same way, marking where it stood before the insertion. The end of the text inserts a
    period in the start state, and a hyphen before the mark once m is marked; i after m names glyphs to insert but no
    count, so nothing is. g marks itself and stays in the start state, which makes it one of the glyphs that start the
    subtable. y inserts a comma after the mark and marks where it stood before that, which is where the comma now is:
    a second y inserts its comma after the first one's.
    stays in the start state, which makes it one of the glyphs that start the subtable.
    """
    no = 0xFFFF
    #        EOT OOB DEL EOL m  n  i  k  Z   g   R   y
    start = [6, 0, 0, 0, 1, 3, 4, 5, 11, 12, 13, 14]
    after_m = [7, 8, 8, 0, 1, 2, 9, 5, 11, 12, 13, 14]
    after_k = [0, 0, 0, 0, 1, 3, 4, 10, 11, 12, 13, 14]
    after_y = [0, 0, 0, 0, 1, 3, 4, 5, 11, 12, 13, 15]
    entries = [
        (0, 0, no, no),
        (2, SET_MARK, no, no),
        (0, insertion_count(current=1, marked=1) | CURRENT_BEFORE, 1, 0),
        (0, insertion_count(current=1), 3, no),
        (0, insertion_count(current=2) | CURRENT_BEFORE, 2, no),
        (3, insertion_count(current=1) | DONT_ADVANCE, 1, no),
        (0, insertion_count(current=1), 1, no),
        (0, insertion_count(marked=1) | MARKED_BEFORE, no, 2),
        (2, 0, no, no),
        (0, 0, 0, no),
        (0, 0, no, no),
        (0, insertion_count(current=1) | DONT_ADVANCE, 1, no),
        (0, SET_MARK, no, no),
        (0, insertion_count(marked=2) | DONT_ADVANCE | SET_MARK, no, 1),
        (4, insertion_count(marked=1) | SET_MARK, no, 0),
        (0, insertion_count(marked=1), no, 0),
    ]
    glyphs = b"".join(struct.pack(">H", GID[g]) for g in INSERTION_GLYPHS)
    return morph_machine(extended, {"m": 4, "n": 5, "i": 6, "k": 7, "Z": 8, "g": 9, "R": 10, "y": 11},
                         [start, start, after_m, after_k, after_y],
                         lambda t: entries, 2,
                         lambda t: [t], lambda t: glyphs, class_format=8 if extended else 2)


def mark_contextual_subtable(extended, mark, trigger, substitute):
    """`mark` marks itself, and `trigger` after it (in the order the subtable runs in) substitutes the mark."""
    no = 0xFFFF if extended else 0
    #        EOT OOB DEL EOL mark trigger
    start = [0, 0, 0, 0, 1, 0]
    marked = [0, 2, 2, 0, 1, 3]

    def index(at):
        return 0 if extended else at // 2 - GID[mark]

    def tail(at):
        if extended:
            return struct.pack(">I", 4) + lookup(6, {mark: GID[substitute]})
        return struct.pack(">H", GID[substitute])

    def entries(at):
        return [(0, 0, no, no), (2, SET_MARK, no, no), (2, 0, no, no), (0, 0, index(at), no)]

    return morph_machine(extended, {mark: 4, trigger: 5}, [start, start, marked], entries, 2, lambda t: [t], tail)


def noncontextual_subtable(fmt, mapping):
    if fmt == 0:
        # Format 0 has a value for every glyph, and substitutes each with it.
        mapping = {**{g: g for g in GLYPHS}, **mapping}
    return lookup(fmt, {k: GID[v] for k, v in mapping.items()})


def morph_chain(extended, default_flags, features, subtables, coverage=None):
    """
    A chain: `features` are (type, setting, enable flags, disable flags), `subtables` (type, coverage bits, flags,
    body). With `coverage` (morx version 3), the offset of each subtable's glyph coverage after the subtables, an
    offset of "field" naming the bitfield after them.
    """
    body = b"".join(struct.pack(">HHII", *f) for f in features)
    for kind, bits, flags, sub in subtables:
        sub += b"\0" * (-len(sub) % 4)
        if extended:
            body += struct.pack(">III", 12 + len(sub), (bits << 24) | kind, flags) + sub
        else:
            body += struct.pack(">HHI", 8 + len(sub), (bits << 8) | kind, flags) + sub
    if coverage is not None:
        bitfield = b"\xff" * ((len(GLYPHS) + 7) // 8)
        body += b"".join(struct.pack(">I", 4 * len(coverage) if c == "field" else c) for c in coverage)
        body += bitfield if "field" in coverage else b""
        body += b"\0" * (-len(body) % 4)
    if extended:
        head = struct.pack(">IIII", default_flags, 16 + len(body), len(features), len(subtables))
    else:
        head = struct.pack(">IIHH", default_flags, 12 + len(body), len(features), len(subtables))
    return head + body


def morph_table(extended, chains, version=2):
    return struct.pack(">HHI", version if extended else 1, 0, len(chains)) + b"".join(chains)


ALL = 0xFFFFFFFF
LIGA_FLAG, DLIG_FLAG, SMCP_FLAG, AALT1_FLAG, AALT2_FLAG, ONUM_FLAG = 0x04, 0x80, 0x10, 0x20, 0x40, 0x100
MAIN_FEATURES = [
    (LIGATURES, LIGA_OFF, 0, ALL & ~LIGA_FLAG),
    (LIGATURES, LIGA_ON, LIGA_FLAG, ALL),
    (LIGATURES, DLIG_ON, DLIG_FLAG, ALL),
    (LIGATURES, DLIG_ON + 1, 0, ALL & ~DLIG_FLAG),
    (LETTER_CASE, SMALL_CAPS, SMCP_FLAG, ALL),
    (CHARACTER_ALTERNATIVES, 1, AALT1_FLAG, ALL),
    (CHARACTER_ALTERNATIVES, 2, AALT2_FLAG, ALL),
    (NUMBER_CASE, LOWER_CASE_NUMBERS, ONUM_FLAG, ALL),
]


def main_chain(extended, coverage=None):
    """
    Every type of subtable in turn, each under a flag of its own: rearrangement, contextual, ligature and insertion
    on by default (ligatures off with liga off), and the glyph-for-glyph substitutions behind features: small
    capitals (by the deprecated letter case type, which smcp falls back to), two character alternatives (the second
    first, so that both being on shows), dlig, and onum (which the feat table doesn't offer).
    """
    subtables = [
        (REARRANGEMENT, 0, 0x01, rearrangement_subtable(extended)),
        (CONTEXTUAL, 0, 0x02, contextual_subtable(extended)),
        (LIGATURE, 0, LIGA_FLAG, ligature_subtable(extended)),
        (INSERTION, 0, 0x08, insertion_subtable(extended)),
        (NONCONTEXTUAL, 0, SMCP_FLAG, noncontextual_subtable(4, {"a": "A", "b": "B", "c": "C", "d": "D", "e": "E"})),
        (NONCONTEXTUAL, 0, AALT2_FLAG, noncontextual_subtable(2, {"o": "Q"})),
        (NONCONTEXTUAL, 0, AALT1_FLAG, noncontextual_subtable(6, {"o": "O"})),
        (NONCONTEXTUAL, 0, DLIG_FLAG, noncontextual_subtable(8, {"j": "J"})),
        (NONCONTEXTUAL, 0, ONUM_FLAG, noncontextual_subtable(0, {"n": "N"})),
    ]
    return morph_chain(extended, 0x01 | 0x02 | LIGA_FLAG | 0x08, MAIN_FEATURES, subtables, coverage)


def direction_chain(extended, coverage=None):
    """
    The directions subtables run in: W then L, run backwards (in layout order), makes W lowercase; K then E, run
    backwards in logical order, makes K lowercase. A vertical subtable never applies; one for all directions does: k
    to a hyphen, and X and H (which only the first chain's ligature and contextual subtables make) to V. A subtable of an unknown type, last so that HarfBuzz's misplaced glyph sets don't come into it,
    does nothing.
    """
    subtables = [
        (CONTEXTUAL, MORX_BACKWARDS, 1, mark_contextual_subtable(extended, "W", "L", "w")),
        (CONTEXTUAL, MORX_BACKWARDS | MORX_LOGICAL, 1, mark_contextual_subtable(extended, "K", "E", "k")),
        (NONCONTEXTUAL, MORX_VERTICAL, 1, noncontextual_subtable(6, {"i": "I"})),
        (NONCONTEXTUAL, MORX_VERTICAL | MORX_ALL_DIRECTIONS, 1, noncontextual_subtable(6, {"k": "hyphen", "X": "V", "H": "V"})),
        (3, 0, 1, b"\0" * 16),
    ]
    return morph_chain(extended, 1, [], subtables, coverage)


LANGUAGE_TAG = 39

# The ltag table's tags, by index: canonical, needing canonicalizing, a prefix of every private-use language, one that
# starts with NUL (the invalid language), and one with characters after the language that end it.
LTAG = [b"pl", b"SR_Latn", b"x", b"\0ab", b"de.utf8"]


def ltag_table(tags):
    """An ltag table of `tags`, the strings after the ranges."""
    head = struct.pack(">III", 1, 0, len(tags))
    at = 12 + 4 * len(tags)
    ranges, strings = b"", b""
    for tag in tags:
        ranges += struct.pack(">HH", at + len(strings), len(tag))
        strings += tag
    return head + ranges + strings


def language_chain(extended):
    """
    Records of the language tag type, each turning on a substitution of its own (a to g uppercased): settings 1 to 5
    name LTAG's tags, setting 0 names none, and setting 9 one past them (the invalid language, as the NUL tag is).
    """
    settings = [(1, "a"), (2, "b"), (3, "c"), (0, "d"), (9, "e"), (4, "f"), (5, "g")]
    features = [(LANGUAGE_TAG, setting, 1 << i, ALL) for i, (setting, _) in enumerate(settings)]
    subtables = [(NONCONTEXTUAL, 0, 1 << i, noncontextual_subtable(6, {letter: letter.upper()}))
                 for i, (_, letter) in enumerate(settings)]
    return morph_chain(extended, 0, features, subtables)


def feat_table(features):
    """`features` are (type, exclusive, settings), sorted by type."""
    head = struct.pack(">HHHHI", 1, 0, len(features), 0, 0)
    settings_at = 12 + 12 * len(features)
    names, settings = b"", b""
    for kind, exclusive, values in features:
        names += struct.pack(">HHIHh", kind, len(values), settings_at + len(settings), 0x8000 if exclusive else 0, 256)
        settings += b"".join(struct.pack(">Hh", v, 257) for v in values)
    return head + names + settings


FEAT = feat_table([(LIGATURES, False, [LIGA_ON, LIGA_OFF, DLIG_ON, DLIG_ON + 1]), (LETTER_CASE, True, [0, SMALL_CAPS]),
                   (CHARACTER_ALTERNATIVES, True, [0, 1, 2])])

# A default GSUB feature, for the fonts where morx takes GSUB's place, or doesn't.
MORX_GSUB_FEA = """
languagesystem DFLT dflt;
languagesystem latn dflt;
feature ccmp { sub a by e; sub W by V; } ccmp;
"""


def _padded(font, tag, length):
    """The table `tag` of `font`, compiled, with zeros after it to make it `length` bytes."""
    data = font[tag].compile(font)
    assert len(data) <= length, (tag, len(data))
    return raw_table(tag, data + b"\0" * (length - len(data)))


def morx_fonts():
    """The metamorphosis test fonts: name, GPOS, GSUB, their Apple tables, and lengths to pad tables to."""
    # Version 3 has the offsets of the glyphs each subtable covers (unused) after each chain's subtables.
    morx = morph_table(True, [main_chain(True, coverage=[ALL, 0] + ["field"] * 7), direction_chain(True, [ALL] * 5)],
                       version=3)
    mort = morph_table(False, [main_chain(False), direction_chain(False)])
    # A chain that claims to be longer than the table: the morx table is rejected, and mort used instead.
    bad = morph_table(True, [direction_chain(True)])
    bad = bad[:12] + struct.pack(">I", len(bad)) + bad[16:]
    small = morph_table(True, [direction_chain(True)])
    # With morx in GSUB's place, the face counts as having no GSUB, so kerx positions though it has GPOS.
    kerx = kerx_table([(0, 0, kerx_pairs([("a", "b", -50), ("L", "W", -40)]))])
    return [
        ("AatTest-Morx.ttf", True, False, {"morx": morx, "feat": FEAT}, None),
        ("AatTest-MorxNoFeat.ttf", True, False, {"morx": morx}, None),
        ("AatTest-Mort.ttf", True, False, {"mort": mort, "feat": FEAT}, None),
        ("AatTest-MorxBad.ttf", True, False, {"morx": bad, "mort": mort, "feat": FEAT}, None),
        ("AatTest-MorxGsub.ttf", True, True, {"morx": small, "kerx": kerx}, None),
        # The lengths HarfBuzz recognizes AALMAGHRIBI.ttf by: its morx table is ignored, so GSUB applies.
        ("AatTest-MorxBlocked.ttf", True, True, {"morx": small}, {"morx": 19892, "GSUB": 2794, "GDEF": 340}),
        # Records turned on by the run's language, without a feat table.
        ("AatTest-MorxLtag.ttf", True, False, {"morx": morph_table(True, [language_chain(True)]), "ltag": ltag_table(LTAG)}, None),
        ("AatTest-MortLtag.ttf", True, False, {"mort": morph_table(False, [language_chain(False)]), "ltag": ltag_table(LTAG)}, None),
    ]


# --- GDEF HarfBuzz ignores ---

# A GDEF that classes the letter x a mark, so its advance is zeroed when the GDEF counts, and a GSUB to pad.
GDEF_X_MARK_FEA = """
languagesystem DFLT dflt;
languagesystem latn dflt;
@BASES = [%s];
@MARKS = [%s x];
table GDEF { GlyphClassDef @BASES, , @MARKS, ; } GDEF;
feature ccmp { sub W by V; } ccmp;
""" % (" ".join(c for c in LOWER + UPPER if c != "x"), " ".join(MARKS))


def gdef_fonts():
    """
    The fonts with GDEF_X_MARK_FEA's GDEF and GPOS_FEA's GPOS: name, and lengths to pad the tables to. Padded to the
    lengths of Cantarell 0.0.21's tables, HarfBuzz's blocklist ignores the GDEF; unpadded, it counts.
    """
    return [
        ("AatTest-Gdef.ttf", None),
        ("AatTest-GdefBlocked.ttf", {"GDEF": 188, "GSUB": 248, "GPOS": 3852}),
    ]


# --- trak and STAT ---

def track_data(at, tracks, sizes):
    """
    Track data placed `at` bytes into the trak table: `tracks` are (track, values at each size) pairs, `sizes` the
    point sizes; the sizes and the values follow the track records.
    """
    head = struct.pack(">HHI", len(tracks), len(sizes), at + 8 + 8 * len(tracks))
    values_at = at + 8 + 8 * len(tracks) + 4 * len(sizes)
    records, values = b"", b""
    for track, track_values in tracks:
        assert len(track_values) == len(sizes)
        records += struct.pack(">iHH", round(track * 65536), 256, values_at + len(values))
        values += struct.pack(">%dh" % len(sizes), *track_values)
    return head + records + struct.pack(">%di" % len(sizes), *(round(size * 65536) for size in sizes)) + values


def trak_table(horizontal, vertical=None, major=1):
    """A trak table with horizontal and (optionally) vertical track data, each (tracks, sizes) or None."""
    out = b""
    offsets = []
    for data in (horizontal, vertical):
        if data is None:
            offsets.append(0)
            continue
        offsets.append(12 + len(out))
        out += track_data(12 + len(out), *data)
    return struct.pack(">IHHHH", major << 16, 0, offsets[0], offsets[1], 0) + out


def stat_table(minor=2, values=None):
    """
    A STAT table with a weight and a width axis and `values`, the bytes of its axis value tables (by default one of
    each format), each listed by an offset from the list of offsets.
    """
    if values is None:
        values = [
            struct.pack(">HHHHi", 1, 0, 0, 256, 400 << 16),
            struct.pack(">HHHHiii", 2, 1, 0, 257, 100 << 16, 75 << 16, 125 << 16),
            struct.pack(">HHHHii", 3, 0, 0, 258, 400 << 16, 700 << 16),
            struct.pack(">HHHH", 4, 2, 0, 259) + struct.pack(">Hi", 0, 700 << 16) + struct.pack(">Hi", 1, 100 << 16),
        ]
    axes = struct.pack(">4sHH", b"wght", 256, 0) + struct.pack(">4sHH", b"wdth", 257, 1)
    offsets, body = b"", b""
    for value in values:
        offsets += struct.pack(">H", 2 * len(values) + len(body))
        body += value
    head = struct.pack(">HHHHIHIH", 1, minor, 8, 2, 20, len(values), 20 + len(axes), 2)
    return head + axes + offsets + body


# Track 0 at sizes up to 144 points, between the tracks either side of it; vertical data, which horizontal text
# doesn't use. The values are such that sizes between those listed give halves (rounded up), negative ones too.
TRACKS = ([(-1.0, [300, 160, 90, 41, -20, -60]), (0.0, [200, 61, 0, -15, -71, -100]), (1.0, [0, 0, 0, 0, 0, 1000])],
          [1, 9, 12, 24, 72, 144])
VERTICAL = ([(0.0, [900, 900])], [10, 20])


def trak_fonts():
    """The tracking test fonts: name, GPOS, trak and STAT."""
    trak = trak_table(TRACKS, VERTICAL)
    # Without track 0: interpolated between the tracks either side, -1.5 and 0.5, at sizes with fractions.
    between = trak_table(([(-1.5, [-40, 90, 301]), (0.5, [80, 10, -53])], [8.25, 16.5, 33.75]))
    # One track, not 0, at one size: its value at every size.
    one = trak_table(([(2.0, [37])], [100]))
    bad_vertical = trak_table(TRACKS, VERTICAL)
    bad_vertical = bad_vertical[:-4]  # the vertical track's values run past the end
    # A format 4 axis value listing more axes than the table holds.
    bad_stat = stat_table(values=[struct.pack(">HHHH", 4, 9, 0, 259) + struct.pack(">Hi", 0, 700 << 16)])
    return [
        ("AatTest-Trak.ttf", True, trak, stat_table()),
        ("AatTest-TrakBetween.ttf", False, between, stat_table(minor=1, values=[])),
        ("AatTest-TrakOne.ttf", False, one, stat_table()),
        ("AatTest-TrakBadVertical.ttf", True, bad_vertical, stat_table()),
        ("AatTest-TrakVersion2.ttf", True, trak_table(TRACKS, major=2), stat_table()),
        ("AatTest-TrakStat10.ttf", True, trak, stat_table(minor=0)),
        ("AatTest-TrakBadStat.ttf", True, trak, bad_stat),
    ]


def build(font_dir):
    names = []
    for name, gpos, kern in kern_fonts():
        font = base_font(gpos)
        font["kern"] = raw_table("kern", kern)
        font.save(os.path.join(font_dir, name))
        names.append(name)
    for name, gpos, gsub, kerx, ankr, kern in kerx_fonts():
        font = base_font(gpos)
        if gsub:
            from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
            addOpenTypeFeaturesFromString(font, GSUB_FEA, tables=["GSUB"])
        font["kerx"] = raw_table("kerx", kerx)
        if ankr is not None:
            font["ankr"] = raw_table("ankr", ankr)
        if kern is not None:
            font["kern"] = raw_table("kern", kern)
        font.save(os.path.join(font_dir, name))
        names.append(name)
    for name, gpos, gsub, tables, pad in morx_fonts():
        font = base_font(gpos)
        if gsub:
            from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
            addOpenTypeFeaturesFromString(font, MORX_GSUB_FEA, tables=["GSUB"])
        for tag, data in tables.items():
            font[tag] = raw_table(tag, data)
        for tag, length in (pad or {}).items():
            if tag in tables:
                font[tag] = raw_table(tag, tables[tag] + b"\0" * (length - len(tables[tag])))
            else:
                font[tag] = _padded(font, tag, length)
        font.save(os.path.join(font_dir, name))
        names.append(name)
    for name, pad in gdef_fonts():
        from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
        font = base_font(True)
        del font["GDEF"]
        addOpenTypeFeaturesFromString(font, GDEF_X_MARK_FEA, tables=["GDEF", "GSUB"])
        for tag, length in (pad or {}).items():
            font[tag] = _padded(font, tag, length)
        font.save(os.path.join(font_dir, name))
        names.append(name)
    for name, gpos, trak, stat in trak_fonts():
        font = base_font(gpos)
        font["trak"] = raw_table("trak", trak)
        font["STAT"] = raw_table("STAT", stat)
        font.save(os.path.join(font_dir, name))
        names.append(name)
    return names
