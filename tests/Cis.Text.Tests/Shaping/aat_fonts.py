"""Builds the test fonts with Apple layout tables (kerx, ankr) and the legacy kern table (AatTest-*.ttf), for make_shaping_reference.py.

The fonts are made here from nothing, so they carry no one else's license: simple rectangles for ASCII letters, a few
punctuation marks and three combining marks, with GDEF classes, and optionally a GPOS that attaches the marks. Their
kern, kerx and ankr tables are assembled byte by byte, to reach the formats and header forms fontTools doesn't write
and to break them on purpose.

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
    return names
