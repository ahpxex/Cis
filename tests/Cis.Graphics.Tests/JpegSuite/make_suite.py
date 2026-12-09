"""Writes the JPEG images JpegDecoderTests decodes, and the pixels each should decode to, as Pillow decodes it.

The images are made from synthetic pictures (gradients, hard edges, color patches, noise) by libjpeg-turbo's cjpeg,
which can write every sampling, progressive and sequential scans, restart intervals, 16-bit quantization tables and
the modes the decoder rejects, and by Pillow for CMYK. Pillow (libjpeg-turbo, with its default accurate integer DCT
and fancy upsampling) is the reference. Run from the repository root, with cjpeg on the PATH:

    python3 -I tests/Cis.Graphics.Tests/JpegSuite/make_suite.py

Each image gets expected/<name>.rgba.gz: its width and height (32-bit big-endian), then its pixels as RGBA, 8 bits,
gzipped. Images whose names start with "u-" use what the decoder doesn't support, and have no expected pixels.
"""

import gzip
import os
import random
import shutil
import struct
import subprocess
import sys
import tempfile

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
EXPECTED = os.path.join(HERE, "expected")


def picture(width, height, seed):
    """A picture with what JPEG finds hard: smooth gradients, hard color edges, thin lines and noise."""
    rng = random.Random(seed)
    image = Image.new("RGB", (width, height))
    pixels = image.load()
    for y in range(height):
        for x in range(width):
            pixels[x, y] = (
                (x * 255) // max(1, width - 1),
                (y * 255) // max(1, height - 1),
                ((x + y) * 7) % 256,
            )
    draw = ImageDraw.Draw(image)
    for _ in range(max(1, (width * height) // 600)):
        x0, y0 = rng.randrange(width), rng.randrange(height)
        x1, y1 = x0 + rng.randrange(1, max(2, width // 3)), y0 + rng.randrange(1, max(2, height // 3))
        color = tuple(rng.randrange(256) for _ in range(3))
        if rng.random() < 0.5:
            draw.rectangle([x0, y0, x1, y1], fill=color)
        else:
            draw.line([x0, y0, x1, y1], fill=color, width=1)
    for _ in range((width * height) // 20):
        x, y = rng.randrange(width), rng.randrange(height)
        pixels[x, y] = tuple(rng.randrange(256) for _ in range(3))
    return image


# name: (width, height, cjpeg options); a picture of that size is encoded with them.
CJPEG = {
    "baseline-444": (61, 43, ["-quality", "85", "-sample", "1x1"]),
    "baseline-422": (61, 43, ["-quality", "85", "-sample", "2x1"]),
    "baseline-420": (61, 43, ["-quality", "85", "-sample", "2x2"]),
    "baseline-440": (61, 43, ["-quality", "85", "-sample", "1x2"]),
    "baseline-411": (61, 43, ["-quality", "85", "-sample", "4x1"]),
    "baseline-410": (61, 43, ["-quality", "85", "-sample", "4x2"]),
    "baseline-420-1x1": (1, 1, ["-quality", "85", "-sample", "2x2"]),
    "baseline-420-3x5": (3, 5, ["-quality", "85", "-sample", "2x2"]),
    "baseline-422-4x3": (4, 3, ["-quality", "85", "-sample", "2x1"]),
    "baseline-420-17x17": (17, 17, ["-quality", "85", "-sample", "2x2"]),
    "baseline-420-large": (160, 112, ["-quality", "90", "-sample", "2x2"]),
    "baseline-420-q100": (61, 43, ["-quality", "100", "-sample", "2x2"]),
    "baseline-420-q5": (61, 43, ["-quality", "5", "-sample", "2x2"]),
    "extended-q1-16bit-tables": (61, 43, ["-quality", "1", "-sample", "2x2"]),
    "baseline-gray": (50, 37, ["-quality", "80", "-grayscale"]),
    "baseline-rgb": (61, 43, ["-quality", "85", "-rgb"]),
    "baseline-optimized": (61, 43, ["-quality", "85", "-sample", "2x2", "-optimize"]),
    "baseline-restart-every-mcu": (61, 43, ["-quality", "85", "-sample", "2x2", "-restart", "1B"]),
    "baseline-restart-every-row": (61, 43, ["-quality", "85", "-sample", "2x1", "-restart", "1"]),
    "progressive-444": (61, 43, ["-quality", "85", "-sample", "1x1", "-progressive"]),
    "progressive-420": (61, 43, ["-quality", "85", "-sample", "2x2", "-progressive"]),
    "progressive-422": (61, 43, ["-quality", "85", "-sample", "2x1", "-progressive"]),
    "progressive-gray": (50, 37, ["-quality", "80", "-grayscale", "-progressive"]),
    "progressive-420-large": (160, 112, ["-quality", "90", "-sample", "2x2", "-progressive", "-optimize"]),
    "progressive-420-q100": (61, 43, ["-quality", "100", "-sample", "2x2", "-progressive"]),
    "progressive-restart": (61, 43, ["-quality", "85", "-sample", "2x2", "-progressive", "-restart", "3B"]),
    "u-arithmetic": (16, 16, ["-quality", "85", "-arithmetic"]),
    "u-12-bit": (16, 16, ["-quality", "85", "-precision", "12"]),
    "u-lossless": (16, 16, ["-lossless", "1"]),
}

# One component a scan, in sequence: the non-interleaved case of a sequential image.
SEQUENTIAL_SCANS = "0;\n1;\n2;\n"


def cjpeg(source, target, options):
    subprocess.run(["cjpeg", *options, "-outfile", target, source], check=True)


def write_expected(name, path):
    image = Image.open(path)
    image.load()
    rgba = image.convert("RGBA")
    data = struct.pack(">II", *rgba.size) + rgba.tobytes()
    with open(os.path.join(EXPECTED, name + ".rgba.gz"), "wb") as file:
        file.write(gzip.compress(data, compresslevel=9, mtime=0))


def main():
    if shutil.which("cjpeg") is None:
        sys.exit("cjpeg (libjpeg-turbo) must be on the PATH")
    os.makedirs(EXPECTED, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        made = []
        for seed, (name, (width, height, options)) in enumerate(sorted(CJPEG.items())):
            source = os.path.join(work, name + ".ppm")
            picture(width, height, seed).save(source)
            target = os.path.join(HERE, name + ".jpg")
            cjpeg(source, target, options)
            made.append(name)

        source = os.path.join(work, "noninterleaved.ppm")
        picture(61, 43, 100).save(source)
        scans = os.path.join(work, "scans.txt")
        with open(scans, "w") as file:
            file.write(SEQUENTIAL_SCANS)
        cjpeg(source, os.path.join(HERE, "sequential-noninterleaved.jpg"), ["-quality", "85", "-sample", "2x2", "-scans", scans])
        made.append("sequential-noninterleaved")

        # CMYK as Adobe applications write it (inverted, with an Adobe marker), from Pillow.
        cmyk = picture(40, 30, 200).convert("CMYK")
        cmyk.save(os.path.join(HERE, "adobe-cmyk.jpg"), quality=90)
        made.append("adobe-cmyk")

        # Pillow's own progressive, optimized output, as images on the web often are.
        picture(64, 48, 300).save(os.path.join(HERE, "pillow-progressive.jpg"), quality=80, progressive=True, optimize=True)
        made.append("pillow-progressive")

    for name in made:
        if not name.startswith("u-"):
            write_expected(name, os.path.join(HERE, name + ".jpg"))
    print(f"{len(made)} images")


if __name__ == "__main__":
    main()
