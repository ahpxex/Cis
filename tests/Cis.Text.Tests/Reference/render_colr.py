"""Draws every color glyph of Synthetic/colr.ttf with a browser, for ColorRenderTests to compare against.

Run from the repository root after changing colr.ttf (needs Chrome; set CHROME to its executable if it is not in
the usual macOS place):

    python3 -I tests/Cis.Text.Tests/Reference/render_colr.py

Chrome draws COLR glyphs with its own implementation (Skia), an independent reading of the format. It writes
colr-chrome.png, a grid of cells, and colr-chrome.txt, the glyph each cell holds. Each cell is CELL pixels square,
with the glyph's origin at ORIGIN and an em of EM pixels; colors are straight sRGB, drawn with a black foreground.
"""

import base64
import html
import os
import re
import subprocess
import sys
import tempfile

from fontTools.ttLib import TTFont

HERE = os.path.dirname(os.path.abspath(__file__))
FONT = os.path.join(HERE, "..", "Synthetic", "colr.ttf")
CHROME = os.environ.get("CHROME", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome")
CELL, ORIGIN, EM, COLUMNS = 200, (40, 120), 75, 8


def main():
    font = TTFont(FONT)
    order = font.getGlyphOrder()
    colr = font["COLR"]
    names = {r.BaseGlyph for r in colr.table.BaseGlyphList.BaseGlyphPaintRecord}
    if colr.table.BaseGlyphRecordArray is not None:
        names |= {r.BaseGlyph for r in colr.table.BaseGlyphRecordArray.BaseGlyphRecord}
    cmap = {name: code for code, name in font.getBestCmap().items()}
    glyphs = sorted(names, key=order.index)
    rows = (len(glyphs) + COLUMNS - 1) // COLUMNS
    data = base64.b64encode(open(FONT, "rb").read()).decode()
    page = f"""<!doctype html><meta charset="utf-8">
<style>@font-face {{ font-family: colr; src: url(data:font/ttf;base64,{data}); }}</style>
<body><pre id="out"></pre><script>
(async () => {{
  await document.fonts.load("{EM}px colr");
  const canvas = document.createElement("canvas");
  canvas.width = {COLUMNS * CELL};
  canvas.height = {rows * CELL};
  const context = canvas.getContext("2d");
  context.font = "{EM}px colr";
  context.fillStyle = "black";
  const codes = {[cmap[g] for g in glyphs]};
  codes.forEach((code, i) => context.fillText(String.fromCodePoint(code),
    (i % {COLUMNS}) * {CELL} + {ORIGIN[0]}, Math.floor(i / {COLUMNS}) * {CELL} + {ORIGIN[1]}));
  document.getElementById("out").textContent = canvas.toDataURL("image/png");
}})();
</script>"""
    with tempfile.TemporaryDirectory() as work:
        path = os.path.join(work, "page.html")
        with open(path, "w", encoding="utf-8") as file:
            file.write(page)
        dom = subprocess.run([CHROME, "--headless=new", "--disable-gpu", "--no-first-run", f"--user-data-dir={work}/profile",
                              "--virtual-time-budget=10000", "--dump-dom", "file://" + path],
                             capture_output=True, text=True, check=True).stdout
        version = subprocess.run([CHROME, "--version"], capture_output=True, text=True).stdout.strip()
    url = html.unescape(re.search(r'<pre id="out">(.*?)</pre>', dom, re.S).group(1))
    if not url.startswith("data:image/png;base64,"):
        raise SystemExit("Chrome drew nothing: " + url[:200])
    with open(os.path.join(HERE, "colr-chrome.png"), "wb") as file:
        file.write(base64.b64decode(url.split(",", 1)[1]))
    with open(os.path.join(HERE, "colr-chrome.txt"), "w", encoding="utf-8", newline="\n") as file:
        file.write(f"# Synthetic/colr.ttf drawn by {version}: cell {CELL}, origin {ORIGIN[0]} {ORIGIN[1]}, em {EM}\n")
        for name in glyphs:
            file.write(f"{order.index(name)} {name}\n")
    print(f"{len(glyphs)} glyphs in {rows} rows")
    return 0


if __name__ == "__main__":
    sys.exit(main())
