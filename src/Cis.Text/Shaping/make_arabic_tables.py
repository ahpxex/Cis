"""Generates ArabicShaper.g.cs, the Arabic presentation forms and joining groups the Arabic shaper needs, from the UCD.

Run from the repository root with the path of an unpacked UCD.zip of the version named below:

    python3 -I src/Cis.Text/Shaping/make_arabic_tables.py /path/to/ucd

The tables are those HarfBuzz's gen-arabic-table.py makes, built the same way so the fallback forms match it:

* the initial, medial, final and isolated presentation forms of each character from U+0621 to U+06D3, from the
  compatibility decompositions of the presentation forms;
* the ligatures HarfBuzz synthesizes (only those in its LIGATURES list), keyed by the presentation forms of their
  components, plus the three private-use ligatures it adds: two-component, three-component and mark ligatures,
  grouped by first component in ascending order, each group in the order HarfBuzz lists it;
* the code points of the ALAPH and DALATH RISH joining groups, which Syriac joining tells apart.
"""

import os
import sys

VERSION = "18.0.0"
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "ArabicShaper.g.cs")

# HarfBuzz's gen-arabic-table.py: the ligatures it synthesizes, and the private-use ones it adds to UnicodeData.txt.
LIGATURES = (
    0xF2EE, 0xFC08, 0xFC0E, 0xFC12, 0xFC32, 0xFC3F, 0xFC40, 0xFC41, 0xFC42,
    0xFC43, 0xFC44, 0xFC4E, 0xFC5E, 0xFC60, 0xFC61, 0xFC62, 0xFC6A, 0xFC6D,
    0xFC6F, 0xFC70, 0xFC73, 0xFC75, 0xFC86, 0xFC8F, 0xFC91, 0xFC94, 0xFC9C,
    0xFC9D, 0xFC9E, 0xFC9F, 0xFCA1, 0xFCA2, 0xFCA3, 0xFCA4, 0xFCA8, 0xFCAA,
    0xFCAC, 0xFCB0, 0xFCC9, 0xFCCA, 0xFCCB, 0xFCCC, 0xFCCD, 0xFCCE, 0xFCCF,
    0xFCD0, 0xFCD1, 0xFCD2, 0xFCD3, 0xFCD5, 0xFCDA, 0xFCDB, 0xFCDC, 0xFCDD,
    0xFD30, 0xFD88, 0xFEF5, 0xFEF6, 0xFEF7, 0xFEF8, 0xFEF9, 0xFEFA, 0xFEFB,
    0xFEFC, 0xF201, 0xF211, 0xF2EE,
)
EXTRA_LINES = [
    "F201;PUA ARABIC LIGATURE LELLAH ISOLATED FORM;Lo;0;AL;<isolated> 0644 0644 0647;;;;N;;;;;",
    "F211;PUA ARABIC LIGATURE LAM WITH MEEM WITH JEEM INITIAL FORM;Lo;0;AL;<initial> 0644 0645 062C;;;;N;;;;;",
    "F2EE;PUA ARABIC LIGATURE SHADDA WITH FATHATAN ISOLATED FORM;Lo;0;AL;<isolated> 0020 064B 0651;;;;N;;;;;",
]
SHAPES = ["initial", "medial", "final", "isolated"]


def read(ucd, name):
    with open(os.path.join(ucd, name), encoding="utf-8") as f:
        return f.read().splitlines()


def shaping_tables(lines):
    """The presentation forms of each character and the ligatures, as gen-arabic-table.py's read_shaping_table."""
    shapes = {}
    ligatures = {}
    for line in lines + EXTRA_LINES:
        fields = [x.strip() for x in line.split(";")]
        if fields[5][0:1] != "<":
            continue
        items = fields[5].split(" ")
        shape, items = items[0][1:-1], tuple(int(x, 16) for x in items[1:])
        c = int(fields[0], 16)
        if shape not in SHAPES:
            continue
        if len(items) != 1:
            # Mark ligatures start with a space and are in visual order: drop the space and reverse them.
            if items[0] == 0x0020:
                items = items[:0:-1]
                shape = None
            if c not in LIGATURES:
                continue
            ligatures.setdefault(items, {})[shape] = c
        else:
            shapes.setdefault(items[0], {})[shape] = c

    ligatures2, ligatures3, mark_ligatures = {}, {}, {}
    for key, forms in ligatures.items():
        for shape, c in forms.items():
            if len(key) == 3:
                if shape == "isolated":
                    liga = (shapes[key[0]]["initial"], shapes[key[1]]["medial"], shapes[key[2]]["final"])
                elif shape == "final":
                    liga = (shapes[key[0]]["medial"], shapes[key[1]]["medial"], shapes[key[2]]["final"])
                elif shape == "initial":
                    liga = (shapes[key[0]]["initial"], shapes[key[1]]["medial"], shapes[key[2]]["medial"])
                else:
                    raise ValueError(f"unexpected shape {shape}")
                ligatures3.setdefault(liga[0], []).append((liga[1], liga[2], c))
            elif len(key) == 2:
                if shape is None:
                    mark_ligatures.setdefault(key[0], []).append((key[1], c))
                    continue
                if shape == "isolated":
                    liga = (shapes[key[0]]["initial"], shapes[key[1]]["final"])
                elif shape == "final":
                    liga = (shapes[key[0]]["medial"], shapes[key[1]]["final"])
                elif shape == "initial":
                    liga = (shapes[key[0]]["initial"], shapes[key[1]]["medial"])
                else:
                    raise ValueError(f"unexpected shape {shape}")
                ligatures2.setdefault(liga[0], []).append((liga[1], c))
            else:
                raise ValueError(f"unexpected number of ligature components: {key}")
    return shapes, ligatures2, ligatures3, mark_ligatures


def joining_groups(lines):
    groups = {"ALAPH": [], "DALATH RISH": []}
    for line in lines:
        if line.startswith("#") or ";" not in line:
            continue
        fields = [x.strip() for x in line.split(";")]
        if fields[3] in groups:
            groups[fields[3]].append(int(fields[0], 16))
    return groups


def hex_rows(rows, per_line):
    out = []
    for i in range(0, len(rows), per_line):
        out.append("        " + " ".join(", ".join(f"0x{v:04X}" for v in row) + "," for row in rows[i:i + per_line]))
    return "\n".join(out)


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    ucd = sys.argv[1]
    header = read(ucd, "ArabicShaping.txt")[0]
    if VERSION not in header:
        sys.exit(f"expected UCD {VERSION}, got: {header}")

    shapes, ligatures2, ligatures3, mark_ligatures = shaping_tables(read(ucd, "UnicodeData.txt"))
    first, last = min(shapes), max(shapes)
    forms = [[shapes.get(u, {}).get(shape, 0) for shape in SHAPES] for u in range(first, last + 1)]
    rows2 = [(f, s, c) for f in sorted(ligatures2) for s, c in ligatures2[f]]
    rows3 = [(f, s, t, c) for f in sorted(ligatures3) for s, t, c in ligatures3[f]]
    rows_mark = [(f, s, c) for f in sorted(mark_ligatures) for s, c in mark_ligatures[f]]
    groups = joining_groups(read(ucd, "ArabicShaping.txt"))
    alaph = " or ".join(f"0x{u:04X}" for u in groups["ALAPH"])
    dalath_rish = " or ".join(f"0x{u:04X}" for u in groups["DALATH RISH"])

    text = f"""// <auto-generated>
// Generated by make_arabic_tables.py from the Unicode Character Database {VERSION}, as HarfBuzz's gen-arabic-table.py
// makes its tables. Do not edit.
// Unicode data: Copyright © 1991-2026 Unicode, Inc. Distributed under the Unicode License v3 (see ../Unicode/UNICODE-LICENSE).
// </auto-generated>

namespace Cis.Text;

internal sealed partial class ArabicShaper
{{
    /// <summary>The first and last character <see cref="PresentationForms"/> covers.</summary>
    private const int FormsFirst = 0x{first:04X}, FormsLast = 0x{last:04X};

    /// <summary>The joining groups Syriac joining tells apart.</summary>
    private const byte AlaphGroup = 1, DalathRishGroup = 2;

    /// <summary>
    /// The presentation forms of each character from <see cref="FormsFirst"/> to <see cref="FormsLast"/>, four per
    /// character: initial, medial, final and isolated (0 where none is encoded).
    /// </summary>
    private static ReadOnlySpan<ushort> PresentationForms =>
    [
{hex_rows(forms, 4)}
    ];

    /// <summary>
    /// Two-component ligatures of presentation forms, three values each: the first component, the second, the
    /// ligature. Grouped by first component in ascending order.
    /// </summary>
    private static ReadOnlySpan<ushort> TwoComponentLigatures =>
    [
{hex_rows(rows2, 4)}
    ];

    /// <summary>Three-component ligatures of presentation forms, four values each: the components and the ligature.</summary>
    private static ReadOnlySpan<ushort> ThreeComponentLigatures =>
    [
{hex_rows(rows3, 3)}
    ];

    /// <summary>Ligatures of two marks, three values each: the first mark, the second, the ligature.</summary>
    private static ReadOnlySpan<ushort> MarkLigatures =>
    [
{hex_rows(rows_mark, 4)}
    ];

    /// <summary>The joining group of <paramref name="u"/> among ALAPH and DALATH RISH, or 0.</summary>
    private static byte JoiningGroup(int u) => u switch
    {{
        {alaph} => AlaphGroup,
        {dalath_rish} => DalathRishGroup,
        _ => 0,
    }};
}}
"""
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print(f"{len(forms)} characters, {len(rows2)} + {len(rows3)} + {len(rows_mark)} ligatures")
    return 0


if __name__ == "__main__":
    sys.exit(main())
