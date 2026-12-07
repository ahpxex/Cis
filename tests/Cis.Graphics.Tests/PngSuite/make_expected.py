"""Writes the pixels each PngSuite image should decode to, as Pillow decodes it, for PngDecoderTests.

PngSuite (http://www.schaik.com/pngsuite/, see LICENSE) holds an image for every color type, bit depth and
interlace method of PNG, with transparency, gamma, ancillary chunks and odd sizes, plus corrupted files whose names
start with "x". Run from the repository root after adding images:

    python3 -I tests/Cis.Graphics.Tests/PngSuite/make_expected.py

Each valid image gets expected/<name>.rgba.gz: its width and height (32-bit big-endian), then its pixels as
straight-alpha RGBA, 8 bits, gzipped. Color-space chunks are ignored, as the
decoder ignores them. Sixteen-bit gray is scaled to eight bits by rounding here; Pillow truncates 16-bit color
samples to their high byte, so those can be one level below the decoder's rounding.
"""

import gzip
import os
import struct
import sys

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))


def expected(path):
    image = Image.open(path)
    image.load()
    if image.mode.startswith("I"):
        # 16-bit gray: Pillow keeps the samples; the color key compares them before scaling.
        key = image.info.get("transparency")
        values = list(image.get_flattened_data())
        rgba = Image.new("RGBA", image.size)
        rgba.putdata([(g, g, g, 0 if v == key else 255) for v in values for g in [round(v / 257)]])
        return rgba
    depth = open(path, "rb").read()[24]
    if image.mode == "L" and depth < 8 and "transparency" in image.info:
        # Pillow scales gray samples below 8 bits up to 8 but compares them with the color key unscaled, so a key
        # other than 0 never matches; the PNG specification compares samples at the image's bit depth.
        key = image.info["transparency"] * 255 // ((1 << depth) - 1)
        rgba = Image.new("RGBA", image.size)
        rgba.putdata([(g, g, g, 0 if g == key else 255) for g in image.get_flattened_data()])
        return rgba
    return image.convert("RGBA")


def main():
    out = os.path.join(HERE, "expected")
    os.makedirs(out, exist_ok=True)
    count = 0
    for name in sorted(os.listdir(HERE)):
        if not name.endswith(".png") or name.startswith("x"):
            continue
        image = expected(os.path.join(HERE, name))
        with gzip.GzipFile(os.path.join(out, name[:-4] + ".rgba.gz"), "wb", mtime=0) as file:
            file.write(struct.pack(">II", *image.size) + image.tobytes())
        count += 1
    print(f"{count} images")
    return 0


if __name__ == "__main__":
    sys.exit(main())
