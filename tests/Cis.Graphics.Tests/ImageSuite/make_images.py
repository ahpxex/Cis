"""Makes the GIF, APNG, WebP, BMP and ICO images here, and JPEGs and PNGs with an Exif orientation, and the pixels each should decode to, as Pillow decodes them.

The images are drawn here and encoded by Pillow, by libwebp's tools (cwebp, webpmux) and, for the BMP variants nobody
writes any more, by hand; ffmpeg's libvpx makes the one WebP with several token partitions, which cwebp can't. The
expected pixels are Pillow's, whose WebP decoder is libwebp, but for two images it gets wrong (see main); a JPEG or PNG
with an orientation is turned by its ImageOps.exif_transpose. Run from the repository root:

    python3 -I tests/Cis.Graphics.Tests/ImageSuite/make_images.py            # the expected pixels, of the images here
    python3 -I tests/Cis.Graphics.Tests/ImageSuite/make_images.py --encode   # the images too, with today's encoders

expected/<name>.gz holds, gzipped, 32-bit big-endian numbers and pixels: the width, the height, how often it plays (0
for ever, -1 for a still image) and the number of frames, then for each frame its milliseconds and its pixels as
straight-alpha RGBA, 8 bits. resized/23x17-to-61x58.gz holds a picture and it grown, as premultiplied RGBA.
"""

import gzip
import io
import math
import os
import random
import struct
import subprocess
import sys
import tempfile

from PIL import Image, ImageDraw, ImageOps

HERE = os.path.dirname(os.path.abspath(__file__))


def photo(width, height, alpha=False, seed=1):
    """Smooth areas, hard edges and noise, which is what the coding tools each care about."""
    noise = random.Random(seed)
    image = Image.new("RGBA" if alpha else "RGB", (width, height))
    pixels = []
    for y in range(height):
        for x in range(width):
            r = int(127 + 120 * math.sin(x / 9 + y / 17))
            g = int(255 * y / max(1, height - 1))
            b = int(127 + 120 * math.cos((x * x + y * y) / 400))
            if (x // 8 + y // 8) % 5 == 0:
                r, g, b = [min(255, max(0, v + noise.randint(-60, 60))) for v in (r, g, b)]
            if (x - width / 2) ** 2 + (y - height / 2) ** 2 < (min(width, height) / 4) ** 2:
                r, g, b = 230, 40, 60
            pixels.append((r, g, b, min(255, max(0, int(255 * x / max(1, width - 1) * 1.3 - 20)))) if alpha else (r, g, b))
    image.putdata(pixels)
    return image


def flat(width, height, colors, alpha=False):
    noise = random.Random(colors)
    table = [tuple(noise.randint(0, 255) for _ in range(3)) + ((noise.choice([0, 90, 255]),) if alpha else ()) for _ in range(colors)]
    image = Image.new("RGBA" if alpha else "RGB", (width, height))
    image.putdata([table[(x // 3 * 7 + y // 2 * 3 + (x * y) // 11) % colors] for y in range(height) for x in range(width)])
    return image


def frames(count, width=48, height=36, soft=False):
    """A disc crossing a transparent canvas, over a bar that stays."""
    result = []
    for i in range(count):
        image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        draw.rectangle((4, 24, 40, 30), fill=(20, 120, 220, 128 if soft else 255))
        x = 2 + i * 8
        draw.ellipse((x, 6 + i % 3, x + 14, 22 + i % 3), fill=(220, 60 + i * 20, 40, 200 if soft else 255))
        result.append(image)
    return result


def save(name, data):
    with open(os.path.join(HERE, name), "wb") as file:
        file.write(data)


def pillow(name, image, **options):
    buffer = io.BytesIO()
    image.save(buffer, os.path.splitext(name)[1][1:].replace("apng", "png").replace("cur", "ico"), **options)
    save(name, buffer.getvalue())


def cwebp(name, image, *options):
    with tempfile.TemporaryDirectory() as folder:
        source, target = os.path.join(folder, "in.png"), os.path.join(folder, "out.webp")
        image.save(source)
        subprocess.run(["cwebp", "-quiet", *options, source, "-o", target], check=True)
        with open(target, "rb") as file:
            save(name, file.read())


def partitioned(name, image):
    """A VP8 key frame with eight token partitions, in a WebP file."""
    with tempfile.TemporaryDirectory() as folder:
        source, target = os.path.join(folder, "in.png"), os.path.join(folder, "out.ivf")
        image.save(source)
        subprocess.run(["ffmpeg", "-v", "error", "-i", source, "-pix_fmt", "yuv420p", "-c:v", "libvpx", "-slices", "8", "-b:v", "2M", "-frames:v", "1", target], check=True)
        with open(target, "rb") as file:
            data = file.read()
    size = struct.unpack_from("<I", data, 32)[0]
    frame = data[44 : 44 + size] + b"\0" * (size & 1)
    save(name, b"RIFF" + struct.pack("<I", 12 + len(frame)) + b"WEBPVP8 " + struct.pack("<I", size) + frame)


def dib(width, height, bits, compression, body, palette=b"", masks=b"", header=40, top_down=False):
    fields = struct.pack("<IiiHHIIiiII", header, width, -height if top_down else height, 1, bits, compression, len(body), 2835, 2835, len(palette) // 4, 0)
    if header > 40:
        fields += masks + b"\0" * (header - 40 - len(masks))
        masks = b""
    return fields + masks + palette + body


def bmp(name, *arguments, **options):
    body = dib(*arguments, **options)
    pixels = 14 + len(body) - len(arguments[4])
    save(name, b"BM" + struct.pack("<IHHI", 14 + len(body), 0, 0, pixels) + body)


def rows(image, pack, bits, top_down=False):
    width, height = image.size
    order = range(height) if top_down else range(height - 1, -1, -1)
    result = b""
    for y in order:
        row = b"".join(pack(image.getpixel((x, y))) for x in range(width))
        result += row + b"\0" * (-len(row) % 4)
    return result


def run_lengths(indices, width, height, nibbles):
    """Runs, literal pixels and ends of rows, in turn."""
    out = bytearray()
    for y in range(height - 1, -1, -1):
        row = indices[y * width : (y + 1) * width]
        x = 0
        while x < width:
            run = 1
            while x + run < width and row[x + run] == row[x]:
                run += 1
            if run >= 3:
                out += bytes([run, row[x] * 17 if nibbles else row[x]])
                x += run
                continue
            literal = min(width - x, 5)
            if literal >= 3:
                part = row[x : x + literal]
                packed = bytes((part[i] << 4) | (part[i + 1] if i + 1 < literal else 0) for i in range(0, literal, 2)) if nibbles else bytes(part)
                out += bytes([0, literal]) + packed + b"\0" * (len(packed) & 1)
                x += literal
            else:
                out += bytes([1, row[x] * 17 if nibbles else row[x]])
                x += 1
        out += b"\0\0"
    return bytes(out) + b"\0\1"


def encode_images():
    # GIF: one frame, in rows and interlaced, few colors, transparent pixels; then disposal of each kind.
    picture = photo(61, 47)
    pillow("still.gif", picture.quantize(256), interlace=0)
    pillow("interlaced.gif", picture.quantize(64), interlace=1)
    pillow("two-colors.gif", flat(33, 9, 2).quantize(2), interlace=0)
    pillow("transparent.gif", frames(1)[0])
    moving = frames(5)
    pillow("keep.gif", photo(48, 36).quantize(32), save_all=True, append_images=[photo(48, 36, seed=2).quantize(32)], duration=[40, 70], loop=0, disposal=1)
    pillow("clear.gif", moving[0], save_all=True, append_images=moving[1:], duration=[100, 50, 0, 10, 20], loop=3, disposal=2)
    pillow("previous.gif", moving[0], save_all=True, append_images=moving[1:], duration=60, disposal=3)

    # APNG.
    soft = frames(5, soft=True)
    pillow("keep.apng", moving[0], save_all=True, append_images=moving[1:], duration=[100, 50, 30, 20, 500], loop=0)
    pillow("over.apng", soft[0], save_all=True, append_images=soft[1:], duration=40, loop=2, disposal=[0, 1, 2, 0, 1], blend=[0, 1, 1, 0, 1])
    pillow("poster.apng", photo(48, 36, alpha=True), save_all=True, append_images=soft, duration=40, loop=1, default_image=True)
    pillow("palette.apng", moving[0].quantize(16), save_all=True, append_images=[m.quantize(16) for m in moving[1:]], duration=80, loop=0)

    # WebP, lossless: each transform, a color cache, packed palettes, and many code groups.
    cwebp("lossless.webp", photo(61, 47), "-lossless", "-z", "9", "-exact")
    cwebp("lossless-fast.webp", photo(61, 47), "-lossless", "-z", "0", "-exact")
    cwebp("lossless-alpha.webp", photo(40, 30, alpha=True), "-lossless", "-m", "6", "-q", "100", "-exact")
    cwebp("lossless-large.webp", photo(300, 210), "-lossless", "-m", "6", "-q", "100")
    for colors in (2, 4, 16, 100):
        cwebp(f"palette-{colors}.webp", flat(53, 21, colors), "-lossless", "-m", "6", "-q", "100")
    cwebp("palette-alpha.webp", flat(37, 18, 12, alpha=True), "-lossless", "-exact")
    cwebp("one-pixel.webp", Image.new("RGBA", (1, 1), (10, 200, 30, 128)), "-lossless")

    # WebP, lossy: quality, both filters with and without sharpness, segments, sizes about a macroblock's, alpha.
    cwebp("lossy-low.webp", photo(61, 47), "-q", "5", "-m", "6")
    cwebp("lossy.webp", photo(64, 48), "-q", "60", "-m", "4")
    cwebp("lossy-high.webp", photo(61, 48), "-q", "97", "-m", "6", "-sharp_yuv")
    cwebp("lossy-simple-filter.webp", photo(50, 35), "-q", "20", "-f", "70", "-nostrong", "-sharpness", "3")
    cwebp("lossy-sharp-filter.webp", photo(50, 35), "-q", "20", "-f", "100", "-strong", "-sharpness", "7")
    cwebp("lossy-no-filter.webp", photo(35, 50), "-q", "20", "-f", "0", "-segments", "1")
    cwebp("lossy-large.webp", photo(300, 210), "-q", "40", "-segments", "4", "-m", "6", "-af")
    cwebp("lossy-1x1.webp", photo(1, 1), "-q", "80")
    cwebp("lossy-16x17.webp", photo(16, 17), "-q", "80")
    cwebp("lossy-2x9.webp", photo(2, 9), "-q", "80")
    cwebp("alpha.webp", photo(61, 47, alpha=True), "-q", "70", "-alpha_q", "100", "-alpha_filter", "best")
    cwebp("alpha-raw.webp", photo(30, 22, alpha=True), "-q", "70", "-alpha_method", "0", "-alpha_filter", "none")
    cwebp("alpha-levels.webp", photo(61, 47, alpha=True), "-q", "70", "-alpha_q", "30", "-alpha_filter", "fast")
    partitioned("partitions.webp", photo(200, 160))

    pillow("lossless-frames.webp", soft[0], save_all=True, append_images=soft[1:], duration=[100, 50, 40, 5, 60], loop=0, lossless=True)
    pillow("mixed-frames.webp", photo(48, 36, alpha=True), save_all=True, append_images=[photo(48, 36, alpha=True, seed=s) for s in (2, 3)] + soft, duration=40, loop=4, allow_mixed=True, quality=60)

    # BMP: what Pillow writes, then the rest by hand.
    pillow("bits-1.bmp", picture.convert("1"))
    pillow("bits-8.bmp", picture.quantize(200))
    pillow("bits-24.bmp", picture)
    small = photo(19, 14)
    bmp("bits-16.bmp", 19, 14, 16, 0, rows(small, lambda p: struct.pack("<H", (p[0] >> 3) << 10 | (p[1] >> 3) << 5 | p[2] >> 3), 16))
    bmp("masks-565.bmp", 19, 14, 16, 3, rows(small, lambda p: struct.pack("<H", (p[0] >> 3) << 11 | (p[1] >> 2) << 5 | p[2] >> 3), 16), masks=struct.pack("<III", 0xF800, 0x7E0, 0x1F))
    bmp("bits-32.bmp", 19, 14, 32, 0, rows(small, lambda p: bytes((p[2], p[1], p[0], 0)), 32))
    veil = photo(19, 14, alpha=True)
    bmp("alpha-v5.bmp", 19, 14, 32, 3, rows(veil, lambda p: bytes((p[2], p[1], p[0], p[3])), 32), masks=struct.pack("<IIII", 0xFF0000, 0xFF00, 0xFF, 0xFF000000), header=124)
    bmp("top-down.bmp", 19, 14, 24, 0, rows(small, lambda p: bytes((p[2], p[1], p[0])), 24, top_down=True), top_down=True)
    for nibbles, colors in ((False, 40), (True, 16)):
        indexed = flat(31, 12, colors).quantize(colors)
        palette = indexed.getpalette()[: colors * 3]
        table = b"".join(bytes((palette[i + 2], palette[i + 1], palette[i], 0)) for i in range(0, len(palette), 3))
        body = run_lengths(list(indexed.get_flattened_data()), 31, 12, nibbles)
        bmp("runs-4.bmp" if nibbles else "runs-8.bmp", 31, 12, 4 if nibbles else 8, 2 if nibbles else 1, body, palette=table)

    # Icons: PNGs, BMPs with alpha, and one whose mask says what is transparent.
    icon = photo(64, 64, alpha=True)
    pillow("png.ico", icon, sizes=[(16, 16), (64, 64), (32, 32)])
    pillow("bmp.ico", icon, sizes=[(16, 16), (48, 48)], bitmap_format="bmp")
    width, height = 20, 12
    colors = photo(width, height)
    mask = b"".join(bytes(sum((0x80 >> i) for i in range(8) if x + i < width and (x + i + y) % 3 == 0) for x in range(0, 32, 8)) for y in range(height - 1, -1, -1))
    body = rows(colors, lambda p: bytes((p[2], p[1], p[0])), 24) + mask
    data = dib(width, height * 2, 24, 0, body)
    save("mask.ico", struct.pack("<HHHBBBBHHII", 0, 1, 1, width, height, 0, 0, 1, 24, len(data), 22) + data)

    encode_oriented()


def encode_oriented():
    """A picture stored as each Exif orientation says, in both byte orders, and one that moves."""
    for orientation in range(1, 9):
        exif = Image.Exif()
        # Neighbors of the tag, one of them with its value elsewhere, as cameras write them.
        exif[0x010F] = "A camera"
        exif[0x0112] = orientation
        exif[0x0128] = 2
        exif.endian = "<" if orientation % 2 else ">"
        # Wider and higher than the squares it is turned in.
        pillow(f"orientation-{orientation}.jpeg", photo(45, 35), quality=85, exif=exif)
        pillow(f"orientation-{orientation}.png", photo(45, 35, alpha=True).quantize(64), exif=exif.tobytes()[6:])
        if orientation == 6:
            moving = frames(3)
            pillow("orientation-6.apng", moving[0], save_all=True, append_images=moving[1:], duration=50, loop=0, disposal=1, exif=exif.tobytes()[6:])
            # Chromium doesn't turn these, so nor is it expected here.
            pillow("orientation-6.webp", photo(45, 35), lossless=True, exif=exif)


def ffmpeg_frame(name, index):
    everything = subprocess.run(
        ["ffmpeg", "-v", "error", "-i", os.path.join(HERE, name), "-fps_mode", "passthrough", "-pix_fmt", "rgba", "-f", "rawvideo", "-"],
        check=True, capture_output=True).stdout
    size = Image.open(os.path.join(HERE, name)).size
    length = size[0] * size[1] * 4
    return everything[index * length : (index + 1) * length]


def main():
    if "--encode" in sys.argv:
        encode_images()
    out = os.path.join(HERE, "expected")
    os.makedirs(out, exist_ok=True)
    os.makedirs(os.path.join(HERE, "resized"), exist_ok=True)
    count = 0
    for name in sorted(os.listdir(HERE)):
        if os.path.splitext(name)[1] not in (".gif", ".apng", ".webp", ".bmp", ".ico", ".jpeg", ".png"):
            continue
        image = Image.open(os.path.join(HERE, name))
        size = image.size
        exif = image.getexif() if name.startswith("orientation-") and not name.endswith(".webp") else {}
        total = getattr(image, "n_frames", 1)
        # Pillow says how often a GIF repeats after its first play, if it says.
        plays = image.info.get("loop") if total > 1 else -1
        if name.endswith(".gif") and total > 1:
            plays = 1 if plays is None else plays + 1 if plays else 0
        first = 1 if image.info.get("default_image") else 0
        data = b""
        if first:
            total -= 1
        for i in range(total):
            image.seek(i + first)
            image.load()
            shown = image.convert("RGBA")
            if exif:
                shown.getexif()[0x0112] = exif[0x0112]
                shown = ImageOps.exif_transpose(shown)
                size = shown.size
            pixels = shown.tobytes()
            if name == "runs-4.bmp":
                # Pillow 12.2 misreads literal pixels at four bits; ffmpeg and ImageIO read what was encoded.
                pixels = flat(31, 12, 16).quantize(16).convert("RGBA").tobytes()
            if name == "over.apng":
                # Pillow puts a soft frame over a soft one with its paste, which mixes their alphas as if they were colors.
                pixels = ffmpeg_frame(name, i)
            data += struct.pack(">i", int(round(image.info.get("duration", 0)))) + pixels
        with gzip.GzipFile(os.path.join(out, name + ".gz"), "wb", mtime=0) as file:
            file.write(struct.pack(">iiii", *size, plays, total) + data)
        count += 1
    # A picture grown with the same cubic, of its premultiplied colors.
    grown = photo(23, 17, alpha=True).convert("RGBa").resize((61, 58), Image.Resampling.BICUBIC)
    with gzip.GzipFile(os.path.join(HERE, "resized", "23x17-to-61x58.gz"), "wb", mtime=0) as file:
        file.write(photo(23, 17, alpha=True).convert("RGBa").tobytes() + grown.tobytes())
    print(f"{count} images")
    return 0


if __name__ == "__main__":
    sys.exit(main())
