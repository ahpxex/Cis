"""
Builds the test fonts for feature variations that fontTools can't write: VariationTest-Lookups.ttf has the lookup
variations of feature variations version 1.1, in GSUB and GPOS. make_shaping_reference.py runs it.

The font has aat_fonts.py's glyphs and GDEF, two axes (TEST and DUMY, -1 to 1 with default 0, so that a location's
user values are its normalized coordinates), and these layout tables, compiled from FEA and then given feature
variations assembled byte by byte:

GSUB's lookups 0 to 6 substitute a to A, b to B and so on to g; liga applies 0, rlig 3 and zzzz (off unless asked
for) 1.
* A feature variation for TEST from 0.75 to 1 gives liga lookups 0 and 4.
* Lookup variations: rlig applies, instead of its own, 5 and 2 from TEST 0.25 on, and 6 always (a null condition).
  liga adds to its own (those of the feature variation in effect) 1 and a lookup that doesn't exist from DUMY 0.5
  on; a second record for liga, which always adds 3, doesn't count, nor does one for a feature that doesn't exist.
  zzzz has a record with no table, so it applies nothing.

GPOS's lookups 0 to 2 widen h by 50, i by 70 and j by 90; kern applies 0. Its lookup variations, with no feature
variations, add 1 to kern's own up to TEST -0.5, and 2 always (a condition of the reserved format 0, which holds).
"""

import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.dont_write_bytecode = True

import aat_fonts  # noqa: E402

FONT = "VariationTest-Lookups.ttf"

FEA = """
languagesystem DFLT dflt;
languagesystem latn dflt;

lookup L0 { sub a by A; } L0;
lookup L1 { sub b by B; } L1;
lookup L2 { sub c by C; } L2;
lookup L3 { sub d by D; } L3;
lookup L4 { sub e by E; } L4;
lookup L5 { sub f by F; } L5;
lookup L6 { sub g by G; } L6;
feature liga { lookup L0; } liga;
feature rlig { lookup L3; } rlig;
feature zzzz { lookup L1; } zzzz;

lookup P0 { pos h 50; } P0;
lookup P1 { pos i 70; } P1;
lookup P2 { pos j 90; } P2;
feature kern { lookup P0; } kern;
"""

AXES = ("TEST", "DUMY")


def f2dot14(value):
    return int(round(value * 16384))


def axis_range(axis, low, high):
    """Condition format 1: an axis's normalized coordinate from `low` to `high`."""
    return struct.pack(">HHhh", 1, AXES.index(axis), f2dot14(low), f2dot14(high))


RESERVED = struct.pack(">H", 0)  # condition format 0


class Block:
    """Bytes with offsets to later parts filled in when the parts are placed."""

    def __init__(self, head):
        self.head = bytearray(head)
        self.parts = []  # (where in head, size of offset, bytes)

    def link(self, at, size, part):
        self.parts.append((at, size, part))

    def bytes(self):
        out = bytearray(self.head)
        for at, size, part in self.parts:
            offset = len(out)
            struct.pack_into(">I" if size == 4 else ">H", out, at, offset)
            out += part.bytes() if isinstance(part, Block) else part
        return bytes(out)


def condition_set(conditions):
    block = Block(struct.pack(">H", len(conditions)) + b"\0" * (4 * len(conditions)))
    for i, condition in enumerate(conditions):
        block.link(2 + 4 * i, 4, condition)
    return block


def feature_substitutions(substitutions):
    """A feature table substitution: (feature index, lookups) pairs."""
    block = Block(struct.pack(">HHH", 1, 0, len(substitutions)) + b"\0" * (6 * len(substitutions)))
    for i, (feature, lookups) in enumerate(substitutions):
        struct.pack_into(">H", block.head, 6 + 6 * i, feature)
        block.link(6 + 6 * i + 2, 4, struct.pack(">HH", 0, len(lookups)) + struct.pack(f">{len(lookups)}H", *lookups))
    return block


def feature_lookups(flags, records):
    """A feature lookups table: (condition or None, lookups) records."""
    block = Block(struct.pack(">HHHI", 1, 0, flags, len(records)) + b"\0" * (8 * len(records)))
    for i, (condition, lookups) in enumerate(records):
        if condition is not None:
            block.link(10 + 8 * i, 4, condition)
        block.link(10 + 8 * i + 4, 4, struct.pack(">H", len(lookups)) + struct.pack(f">{len(lookups)}H", *lookups))
    return block


def feature_variations(records, lookup_records):
    """
    Feature variations version 1.1: `records` are (conditions, substitutions), `lookup_records` (feature index,
    feature lookups table or None).
    """
    head = struct.pack(">HHI", 1, 1, len(records)) + b"\0" * (8 * len(records))
    lookups_at = len(head)
    head += struct.pack(">I", len(lookup_records)) + b"\0" * (6 * len(lookup_records))
    block = Block(head)
    for i, (conditions, substitutions) in enumerate(records):
        block.link(8 + 8 * i, 4, condition_set(conditions))
        block.link(8 + 8 * i + 4, 4, feature_substitutions(substitutions))
    for i, (feature, table) in enumerate(lookup_records):
        struct.pack_into(">H", block.head, lookups_at + 4 + 6 * i, feature)
        if table is not None:
            block.link(lookups_at + 4 + 6 * i + 2, 4, table)
    return block.bytes()


def with_variations(font, tag, build):
    """The font's `tag` table as version 1.1, with the feature variations `build` makes from its feature indices."""
    from fontTools.ttLib.tables.DefaultTable import DefaultTable

    table = font[tag].table
    features = {record.FeatureTag: i for i, record in enumerate(table.FeatureList.FeatureRecord)}
    table.Version = 0x00010001
    table.FeatureVariations = None
    data = bytearray(font[tag].compile(font))
    struct.pack_into(">I", data, 10, len(data))
    data += feature_variations(*build(features))
    raw = DefaultTable(tag)
    raw.data = bytes(data)
    font[tag] = raw


def gsub_variations(features):
    liga, rlig, zzzz = features["liga"], features["rlig"], features["zzzz"]
    records = [([axis_range("TEST", 0.75, 1)], [(liga, [0, 4])])]
    lookup_records = [
        (rlig, feature_lookups(0, [(axis_range("TEST", 0.25, 1), [5, 2]), (None, [6])])),
        (liga, feature_lookups(1, [(axis_range("DUMY", 0.5, 1), [1, 300])])),
        (liga, feature_lookups(0, [(None, [3])])),
        (len(features) + 90, feature_lookups(1, [(None, [1])])),
        (zzzz, None),
    ]
    return records, lookup_records


def gpos_variations(features):
    kern = features["kern"]
    return [], [(kern, feature_lookups(1, [(axis_range("TEST", -1, -0.5), [1]), (RESERVED, [2])]))]


def build(font_dir):
    from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
    from fontTools.ttLib import newTable
    from fontTools.ttLib.tables._f_v_a_r import Axis

    font = aat_fonts.base_font(False)
    fvar = newTable("fvar")
    fvar.axes, fvar.instances = [], []
    for tag in AXES:
        axis = Axis()
        axis.axisTag, axis.minValue, axis.defaultValue, axis.maxValue, axis.flags = tag, -1.0, 0.0, 1.0, 0
        axis.axisNameID = font["name"].addMultilingualName({"en": tag}, mac=False)
        fvar.axes.append(axis)
    font["fvar"] = fvar
    addOpenTypeFeaturesFromString(font, FEA, tables=["GSUB", "GPOS"])
    lookups = {tag: [lookup.LookupType for lookup in font[tag].table.LookupList.Lookup] for tag in ("GSUB", "GPOS")}
    assert lookups == {"GSUB": [1] * 7, "GPOS": [1] * 3}, lookups
    with_variations(font, "GSUB", gsub_variations)
    with_variations(font, "GPOS", gpos_variations)
    font.save(os.path.join(font_dir, FONT))
    return [FONT]
