"""Builds the shaping test fonts the reference data is written for that Cis.Generators shaping-fonts doesn't build yet
(Cis.Generators shaping-reference takes the path of an hb-shape of the HarfBuzz release Cis.Text's shaper is ported
from):

    python3 -I tests/Cis.Text.Tests/Shaping/make_shaping_reference.py
    dotnet run -c Release --project tools/Cis.Generators -- shaping-fonts
    dotnet run -c Release --project tools/Cis.Generators -- shaping-reference <hb-shape>

It compiles synthetic.fea onto NotoSans-Subset.ttf's glyphs, replacing its layout tables, into NotoSans-Synthetic.ttf;
synthetic-arabic.fea onto NotoSansArabic-Subset.ttf, replacing only its GSUB, into NotoSansArabic-Synthetic.ttf, and
synthetic-myanmar.fea likewise onto NotoSansMyanmar-Subset.ttf into NotoSansMyanmar-Synthetic.ttf; makes
NotoSansThai-Pua.ttf; and builds the fonts of aat_fonts.py, variation_fonts.py and use_fonts.py.
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "Cis.Testing", "Fonts")

SYNTHETIC = "NotoSans-Synthetic.ttf"
SYNTHETIC_ARABIC = "NotoSansArabic-Synthetic.ttf"
THAI_PUA = "NotoSansThai-Pua.ttf"
MYANMAR = "NotoSansMyanmar-Subset.ttf"
SYNTHETIC_MYANMAR = "NotoSansMyanmar-Synthetic.ttf"

# The private-use characters THAI_PUA maps, for the Thai shaper's fallback to them, with the letters whose glyphs it
# maps them to so that each shows: Windows' for shifting marks down and left, the Mac's for shifting them down-left
# and for consonants without descenders (whose Windows code points it leaves out, as old Mac fonts do).
THAI_PUA_CHARACTERS = {
    0xF70A: "A", 0xF70B: "B", 0xF70C: "C", 0xF70D: "D", 0xF70E: "E", 0xF718: "F", 0xF719: "G", 0xF71A: "H",  # down
    0xF713: "I", 0xF714: "J", 0xF715: "K", 0xF716: "L", 0xF717: "M", 0xF710: "N", 0xF701: "O", 0xF702: "P",  # left
    0xF703: "Q", 0xF704: "R", 0xF712: "S", 0xF711: "T",
    0xF88C: "a", 0xF88F: "b", 0xF892: "c", 0xF895: "d", 0xF898: "e",  # down-left, Mac
    0xF89A: "f", 0xF89E: "g",  # without descender, Mac
}


def build_synthetic_fonts():
    from fontTools.feaLib.builder import addOpenTypeFeatures
    from fontTools.ttLib import TTFont

    sys.path.insert(0, HERE)
    sys.dont_write_bytecode = True
    import aat_fonts
    import use_fonts
    import variation_fonts
    aat_fonts.build(FONTS)
    variation_fonts.build(FONTS)
    use_fonts.build(FONTS)

    for source, fea, tables, target in (("NotoSans-Subset.ttf", "synthetic.fea", ("GSUB", "GPOS", "GDEF"), SYNTHETIC),
                                        ("NotoSansArabic-Subset.ttf", "synthetic-arabic.fea", ("GSUB",), SYNTHETIC_ARABIC),
                                        (MYANMAR, "synthetic-myanmar.fea", ("GSUB",), SYNTHETIC_MYANMAR)):
        font = TTFont(os.path.join(FONTS, source), recalcTimestamp=False)
        # Write context positioning without backtrack or lookahead as GPOS 7, not as chained GPOS 8.
        font.cfg["fontTools.otlLib.builder:WRITE_GPOS7"] = True
        for tag in tables:
            if tag in font:
                del font[tag]
        addOpenTypeFeatures(font, os.path.join(HERE, fea), tables=list(tables))
        font.save(os.path.join(FONTS, target))

    # NotoSansThai-Subset.ttf without GSUB, and with THAI_PUA_CHARACTERS.
    font = TTFont(os.path.join(FONTS, "NotoSansThai-Subset.ttf"), recalcTimestamp=False)
    del font["GSUB"]
    cmap = font.getBestCmap()
    for table in font["cmap"].tables:
        if table.isUnicode():
            table.cmap.update({u: cmap[ord(letter)] for u, letter in THAI_PUA_CHARACTERS.items()})
    font.save(os.path.join(FONTS, THAI_PUA))


if __name__ == "__main__":
    build_synthetic_fonts()
