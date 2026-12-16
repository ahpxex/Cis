using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using Cis.Graphics;
using Cis.Rendering.Software;

namespace Cis.Generators;

/// <summary>
/// Draws the app icons of the samples and of DevTools and writes, for each, <c>Assets/AppIcon.png</c> (512 pixels, set as the app's icon
/// while it runs), <c>Assets/AppIcon.icns</c> (every size macOS asks a bundle's icon for, 16 to 1024 pixels) and
/// <c>Assets/AppIcon.ico</c> (the sizes Windows shows an executable's icon at, 16 to 256 pixels). Each
/// size is drawn from the shapes rather than scaled from the largest, with the framework's own drawing and CPU
/// renderer, so the files are the same byte for byte each time they are written.
/// </summary>
/// <remarks>
/// The artwork follows macOS's icon grid: the tile is 824 points square in the 1024 canvas, with corners of 185 and a
/// shadow below. An icon set at run time gets no mask from the system, so the tile's shape and shadow are in the picture.
/// Windows has no such grid: its icons fill their square, so there the tile is drawn to the canvas's edges, less a
/// margin of one part in 32, without the shadow (cut off by the edge, it would read as a dirty border).
/// </remarks>
internal static class AppIcons
{
    private const float Canvas = 1024;

    /// <summary>The size of the picture an app sets as its icon while it runs: the Dock shows it at up to 256 points.</summary>
    private const int RuntimeSize = 512;

    private static readonly Rect s_tile = new(100, 100, 824, 824);
    private static readonly CornerRadius s_tileCorners = new(185);

    /// <summary>
    /// The images of an <c>.icns</c>, as <c>iconutil</c> writes them: 16 and 32 points at one and two pixels to the
    /// point, then 128, 256 and 512. macOS reads the two smallest only as uncompressed ARGB (<c>ic04</c>, <c>ic05</c>),
    /// so they are; the rest are PNG.
    /// </summary>
    private static readonly (string Type, int Pixels, bool Png)[] s_icnsEntries =
    [
        ("ic04", 16, false), ("ic11", 32, true), ("ic05", 32, false), ("ic12", 64, true), ("ic07", 128, true),
        ("ic13", 256, true), ("ic08", 256, true), ("ic14", 512, true), ("ic09", 512, true), ("ic10", 1024, true),
    ];

    /// <summary>
    /// The images of an <c>.ico</c>: the sizes the Windows shell shows an executable's icon at across display scales,
    /// small (16 to 32), large (32 to 64) and extra large (256). The 256-pixel image is PNG, the rest uncompressed
    /// 32-bit bitmaps, as Microsoft's icon guidelines give them.
    /// </summary>
    private static readonly int[] s_icoSizes = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>The margin around the tile in the Windows artwork, in canvas points.</summary>
    private const float WindowsMargin = Canvas / 32;

    /// <summary>Each app's project folder, from the repository's root, and its artwork.</summary>
    private static readonly (string Project, Action<DrawingContext> Draw)[] s_icons =
    [
        ("samples/Cis.Gallery", Gallery),
        ("samples/Cis.Todo", Todo),
        ("samples/Cis.Books", Books),
        ("samples/Cis.Counter", Counter),
        ("samples/Cis.Form", Form),
        ("samples/Cis.Settings", Settings),
        ("tools/Cis.DevTools", DevTools),
    ];

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        using var renderer = new SoftwareRenderer();
        var written = new List<string>();
        foreach (var (project, draw) in s_icons)
        {
            var folder = Sources.InRepository($"{project}/Assets");
            Directory.CreateDirectory(folder);
            var scene = Record(draw, windows: false);
            var images = new Dictionary<int, byte[]>();
            byte[] Image(int pixels) => images.TryGetValue(pixels, out var rgba) ? rgba : images[pixels] = Render(renderer, scene, pixels);
            byte[] Png(int pixels) => PngEncoder.Encode(pixels, pixels, Image(pixels), CompressionLevel.SmallestSize);

            File.WriteAllBytes(System.IO.Path.Combine(folder, "AppIcon.png"), Png(RuntimeSize));
            var icns = Icns.Write(s_icnsEntries.Select(e => (e.Type, e.Png ? Png(e.Pixels) : Icns.Argb(Image(e.Pixels)))));
            File.WriteAllBytes(System.IO.Path.Combine(folder, "AppIcon.icns"), icns);

            var windowsScene = Record(draw, windows: true);
            var ico = Ico.Write(s_icoSizes.Select(pixels =>
            {
                var rgba = Render(renderer, windowsScene, pixels);
                return (pixels, pixels == 256 ? PngEncoder.Encode(pixels, pixels, rgba, CompressionLevel.SmallestSize) : Ico.Bitmap(pixels, rgba));
            }));
            File.WriteAllBytes(System.IO.Path.Combine(folder, "AppIcon.ico"), ico);
            written.Add($"{System.IO.Path.GetFileName(project)} ({icns.Length} bytes of icns, {ico.Length} of ico)");
        }
        return $"wrote the app icons of {string.Join(", ", written)}";
    }

    private static Scene Record(Action<DrawingContext> draw, bool windows)
    {
        var context = new DrawingContext();
        if (windows)
        {
            // The tile to the canvas's edges, less the margin.
            var scale = (Canvas - (2 * WindowsMargin)) / s_tile.Width;
            using (context.PushTransform(Matrix3x2.CreateTranslation(-s_tile.X, -s_tile.Y) * Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(WindowsMargin, WindowsMargin)))
                draw(context);
        }
        else
        {
            // The tile's shadow, then the tile itself; the artwork draws on it.
            context.DrawBoxShadow(s_tile, s_tileCorners, new BoxShadow(Color.FromRgba(0, 0, 0, 77), 0, 10, 20), outsideOnly: true);
            draw(context);
        }
        var scene = new Scene();
        context.FinishScene(scene, Colors.Transparent);
        return scene;
    }

    /// <summary>The icon at <paramref name="pixels"/> pixels square, straight-alpha RGBA.</summary>
    private static byte[] Render(SoftwareRenderer renderer, Scene scene, int pixels)
    {
        var result = renderer.Render(scene, new Size(Canvas, Canvas), pixels / Canvas, damage: null);
        if (result != RenderResult.Presented || renderer.PixelWidth != pixels || renderer.PixelHeight != pixels)
            throw new GeneratorException($"rendering at {pixels} pixels gave {result}, {renderer.PixelWidth}×{renderer.PixelHeight}");
        var rgba = new byte[pixels * pixels * 4];
        PngEncoder.StraightRgba(renderer.Pixels, rgba);
        return rgba;
    }

    private static Brush Vertical(Color top, Color bottom) =>
        Brush.LinearGradient(new Point(0, s_tile.Y), new Point(0, s_tile.Bottom), top, bottom);

    /// <summary>The gallery: what the framework draws, three shapes overlapping on a dark tile.</summary>
    private static void Gallery(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x2C, 0x30, 0x40), Color.FromRgb(0x14, 0x16, 0x1F)), s_tileCorners);
        var shadow = new BoxShadow(Color.FromRgba(0, 0, 0, 90), 0, 10, 24);
        // A rounded square, low and to the right.
        var square = new Rect(470, 450, 300, 300);
        context.DrawBoxShadow(square, new CornerRadius(64), shadow);
        context.FillRectangle(square, Brush.LinearGradient(new Point(470, 450), new Point(770, 750),
            Color.FromRgb(0xF4, 0x5C, 0xA6), Color.FromRgb(0xD9, 0x30, 0x7F)), new CornerRadius(64));
        // A circle over it, high and to the left, letting it show through.
        using (context.PushOpacity(0.92f))
        {
            context.FillCircle(new Point(420, 420), 170, Brush.RadialGradient(new Point(370, 360), 260,
                Color.FromRgb(0x8A, 0x97, 0xFF), Color.FromRgb(0x4F, 0x5B, 0xE8)));
        }
        // A triangle at the bottom left, over both.
        var triangle = new PathBuilder().MoveTo(250, 790).LineTo(420, 520).LineTo(590, 790).Close().Build();
        using (context.PushOpacity(0.9f))
        {
            context.FillPath(triangle, Brush.LinearGradient(new Point(420, 520), new Point(420, 790),
                Color.FromRgb(0xFF, 0xC2, 0x4B), Color.FromRgb(0xFF, 0x8A, 0x00)));
        }
    }

    /// <summary>The to-do list: a check box, ticked, on a green tile.</summary>
    private static void Todo(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x3F, 0xD1, 0x8C), Color.FromRgb(0x0E, 0x9A, 0x8A)), s_tileCorners);
        var box = new Rect(287, 287, 450, 450);
        var corners = new CornerRadius(104);
        context.DrawBoxShadow(box, corners, new BoxShadow(Color.FromRgba(0, 0x40, 0x30, 80), 0, 16, 36));
        context.FillRectangle(box, Vertical(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xEE, 0xF6, 0xF2)), corners);
        var tick = new PathBuilder().MoveTo(392, 526).LineTo(484, 616).LineTo(648, 418).Build();
        context.StrokePath(tick, new StrokeStyle(70, LineCap.Round, LineJoin.Round), Brush.Solid(Color.FromRgb(0x12, 0xA5, 0x80)));
    }

    /// <summary>The counter: five counted as a tally, four strokes and one across them, on an orange tile.</summary>
    private static void Counter(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0xFF, 0xA9, 0x3A), Color.FromRgb(0xF0, 0x6A, 0x1E)), s_tileCorners);
        var tally = new PathBuilder();
        for (var i = 0; i < 4; i++)
        {
            var x = 342 + (i * 113);
            tally.MoveTo(x, 300).LineTo(x, 724);
        }
        tally.MoveTo(262, 640).LineTo(762, 384);
        var strokes = tally.Build();
        var stroke = new StrokeStyle(64, LineCap.Round, LineJoin.Round);
        // A soft shadow under the strokes, then the strokes.
        using (context.PushTransform(Matrix3x2.CreateTranslation(0, 12)))
        {
            context.StrokePath(strokes, stroke, Brush.Solid(Color.FromRgba(0x9A, 0x3A, 0x00, 70)));
        }
        context.StrokePath(strokes, stroke, Brush.Solid(Colors.White));
    }

    /// <summary>The form: a card with two fields, the second checked, and the button that sends it, on a violet tile.</summary>
    private static void Form(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x8B, 0x6C, 0xF6), Color.FromRgb(0x5B, 0x3D, 0xD6)), s_tileCorners);
        var card = new Rect(242, 222, 540, 580);
        var cardCorners = new CornerRadius(56);
        context.DrawBoxShadow(card, cardCorners, new BoxShadow(Color.FromRgba(0x20, 0x08, 0x60, 100), 0, 16, 36));
        context.FillRectangle(card, Vertical(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF1, 0xEE, 0xFB)), cardCorners);
        // Two fields, each a caption over a box; the second's box holds a tick.
        var caption = Brush.Solid(Color.FromRgb(0xB3, 0xA8, 0xD8));
        var edge = Brush.Solid(Color.FromRgb(0xC9, 0xC0, 0xEA));
        var boxFill = Brush.Solid(Colors.White);
        for (var i = 0; i < 2; i++)
        {
            var top = 292 + (i * 172);
            context.FillRectangle(new Rect(312, top, 150, 24), caption, new CornerRadius(12));
            var field = new Rect(312, top + 48, 400, 78);
            context.FillRectangle(field, edge, new CornerRadius(22));
            context.FillRectangle(field.Inflate(-7, -7), boxFill, new CornerRadius(15));
        }
        var tick = new PathBuilder().MoveTo(636, 553).LineTo(658, 575).LineTo(694, 533).Build();
        context.StrokePath(tick, new StrokeStyle(16, LineCap.Round, LineJoin.Round), Brush.Solid(Color.FromRgb(0x2E, 0xB8, 0x72)));
        // The text typed into the fields.
        var typed = Brush.Solid(Color.FromRgb(0x6E, 0x62, 0x9A));
        context.FillRectangle(new Rect(340, 380, 210, 22), typed, new CornerRadius(11));
        context.FillRectangle(new Rect(340, 552, 250, 22), typed, new CornerRadius(11));
        // The button.
        context.FillRectangle(new Rect(312, 664, 400, 80), Brush.LinearGradient(new Point(312, 664), new Point(712, 744),
            Color.FromRgb(0x8B, 0x6C, 0xF6), Color.FromRgb(0x6A, 0x4A, 0xE6)), new CornerRadius(26));
        context.FillRectangle(new Rect(442, 694, 140, 20), Brush.Solid(Colors.White), new CornerRadius(10));
    }

    /// <summary>The settings: a gear, its teeth round a hub with a hole through it, on a graphite tile.</summary>
    private static void Settings(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x8E, 0x93, 0x9E), Color.FromRgb(0x4E, 0x53, 0x5E)), s_tileCorners);
        var center = new Point(512, 512);
        var gear = new PathBuilder();
        const int Teeth = 9;
        // Each tooth is a trapezoid round the rim, flat at its tip; the rim joins them.
        for (var i = 0; i < Teeth * 2; i++)
        {
            var tooth = i % 2 == 0;
            var middle = (i + 0.5f) * MathF.PI / Teeth;
            var half = MathF.PI / Teeth / 2;
            var (inner, outer) = (236f, 300f);
            var radius = tooth ? outer : inner;
            var spread = tooth ? half * 0.62f : half;
            var from = middle - spread;
            var to = middle + spread;
            var a = new Point(center.X + (radius * MathF.Cos(from)), center.Y + (radius * MathF.Sin(from)));
            var b = new Point(center.X + (radius * MathF.Cos(to)), center.Y + (radius * MathF.Sin(to)));
            if (i == 0) gear.MoveTo(a.X, a.Y);
            else gear.LineTo(a.X, a.Y);
            gear.LineTo(b.X, b.Y);
        }
        gear.Close();
        // The hole, wound the other way so it is left out.
        gear.AddEllipse(new Rect(center.X - 96, center.Y - 96, 192, 192));
        gear.SetFillRule(FillRule.EvenOdd);
        var path = gear.Build();
        using (context.PushTransform(Matrix3x2.CreateTranslation(0, 14)))
        {
            context.FillPath(path, Brush.Solid(Color.FromRgba(0x20, 0x22, 0x28, 80)));
        }
        context.FillPath(path, Brush.LinearGradient(new Point(0, 212), new Point(0, 812), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xDD, 0xE0, 0xE6)));
    }

    /// <summary>The books: a page of text, a ribbon marking the place, on an ink-blue tile.</summary>
    private static void Books(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x2F, 0x55, 0x8C), Color.FromRgb(0x16, 0x2A, 0x4C)), s_tileCorners);
        var corners = new CornerRadius(26);
        // The page under it, and the page.
        var page = new Rect(262, 214, 480, 600);
        var under = page.Offset(22, 22);
        var shadow = new BoxShadow(Color.FromRgba(0, 0x0A, 0x20, 110), 0, 14, 30);
        context.DrawBoxShadow(under, corners, shadow);
        context.FillRectangle(under, Brush.Solid(Color.FromRgb(0xD9, 0xCC, 0xB0)), corners);
        context.FillRectangle(page, Vertical(Color.FromRgb(0xFB, 0xF5, 0xE7), Color.FromRgb(0xF0, 0xE6, 0xCF)), corners);
        // Its lines: a heading, then text, the last line of the paragraph short.
        var ink = Brush.Solid(Color.FromRgb(0x9A, 0x8C, 0x70));
        context.FillRectangle(new Rect(322, 300, 220, 30), Brush.Solid(Color.FromRgb(0x6E, 0x60, 0x48)), new CornerRadius(15));
        // The lines stop short of the ribbon.
        float[] widths = [296, 280, 292, 250, 288, 150];
        for (var i = 0; i < widths.Length; i++)
        {
            context.FillRectangle(new Rect(322, 384 + (i * 60), widths[i], 22), ink, new CornerRadius(11));
        }
        // The ribbon, coming from above the page and ending in a notch.
        var ribbon = new PathBuilder().MoveTo(652, 190).LineTo(712, 190).LineTo(712, 470).LineTo(682, 440).LineTo(652, 470).Close().Build();
        context.FillPath(ribbon, Brush.LinearGradient(new Point(652, 190), new Point(712, 470),
            Color.FromRgb(0xF2, 0x6B, 0x4F), Color.FromRgb(0xD2, 0x3F, 0x2C)));
    }

    /// <summary>
    /// DevTools: an element's box as it shows it (margin, border, padding and content, one in another) on a graphite
    /// tile, and the pointer that picks it.
    /// </summary>
    private static void DevTools(DrawingContext context)
    {
        context.FillRectangle(s_tile, Vertical(Color.FromRgb(0x3A, 0x3E, 0x48), Color.FromRgb(0x18, 0x1A, 0x20)), s_tileCorners);
        Color[] layers = [Color.FromRgb(0xF9, 0xB7, 0x7A), Color.FromRgb(0xFD, 0xD8, 0x86), Color.FromRgb(0xB5, 0xCC, 0x74), Color.FromRgb(0x6F, 0xB1, 0xD6)];
        var box = new Rect(252, 252, 520, 520);
        context.DrawBoxShadow(box, new CornerRadius(72), new BoxShadow(Color.FromRgba(0, 0, 0, 110), 0, 14, 30));
        for (var i = 0; i < layers.Length; i++)
        {
            var inset = i * 58f;
            context.FillRectangle(new Rect(box.X + inset, box.Y + inset, box.Width - (2 * inset), box.Height - (2 * inset)),
                Brush.Solid(layers[i]), new CornerRadius(MathF.Max(18, 72 - (i * 16))));
        }
        // The pointer, its tip in the content, white with a dark edge as the system's is.
        var pointer = new PathBuilder().MoveTo(560, 560).LineTo(560, 790).LineTo(618, 736).LineTo(660, 826).LineTo(702, 808)
            .LineTo(661, 720).LineTo(740, 720).Close().Build();
        context.StrokePath(pointer, new StrokeStyle(26, LineCap.Round, LineJoin.Round), Brush.Solid(Color.FromRgb(0x14, 0x15, 0x1A)));
        context.FillPath(pointer, Brush.Solid(Colors.White));
    }

    /// <summary>Apple's icon container: a header, then each image with its four-letter type and length, big-endian.</summary>
    private static class Icns
    {
        /// <summary>
        /// An image of the ARGB kind: "ARGB", then the alpha, red, green and blue planes one after another, straight
        /// alpha, each run-length encoded: a byte below 128 is followed by that many plus one bytes as they are; one of
        /// 128 or more by a single byte repeated that many less 125 times.
        /// </summary>
        public static byte[] Argb(ReadOnlySpan<byte> rgba)
        {
            var output = new List<byte>(rgba.Length) { (byte)'A', (byte)'R', (byte)'G', (byte)'B' };
            var plane = new byte[rgba.Length / 4];
            foreach (var channel in (ReadOnlySpan<int>)[3, 0, 1, 2])
            {
                for (var i = 0; i < plane.Length; i++) plane[i] = rgba[(i * 4) + channel];
                Encode(plane, output);
            }
            return [.. output];
        }

        private static void Encode(ReadOnlySpan<byte> plane, List<byte> output)
        {
            var literalStart = 0;
            var i = 0;
            while (i < plane.Length)
            {
                var run = 1;
                while (i + run < plane.Length && run < 130 && plane[i + run] == plane[i]) run++;
                if (run >= 3)
                {
                    Literals(plane[literalStart..i], output);
                    output.Add((byte)(0x80 + run - 3));
                    output.Add(plane[i]);
                    i += run;
                    literalStart = i;
                }
                else
                {
                    i++;
                }
            }
            Literals(plane[literalStart..], output);
        }

        private static void Literals(ReadOnlySpan<byte> bytes, List<byte> output)
        {
            for (var start = 0; start < bytes.Length; start += 128)
            {
                var chunk = bytes.Slice(start, Math.Min(128, bytes.Length - start));
                output.Add((byte)(chunk.Length - 1));
                foreach (var b in chunk) output.Add(b);
            }
        }

        public static byte[] Write(IEnumerable<(string Type, byte[] Png)> entries)
        {
            var list = entries.ToList();
            var length = 8 + list.Sum(e => 8 + e.Png.Length);
            var bytes = new byte[length];
            "icns"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), length);
            var at = 8;
            foreach (var (type, png) in list)
            {
                if (type.Length != 4) throw new GeneratorException($"'{type}' is not an icns type");
                for (var i = 0; i < 4; i++) bytes[at + i] = (byte)type[i];
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(at + 4), 8 + png.Length);
                png.CopyTo(bytes, at + 8);
                at += 8 + png.Length;
            }
            return bytes;
        }
    }

    /// <summary>
    /// Windows's icon container: a directory of entries (each with its size, bits per pixel, length and offset), then
    /// the images, little-endian. An image is a PNG file or a bitmap as a <c>BITMAPINFOHEADER</c> describes it.
    /// </summary>
    private static class Ico
    {
        private const int DirectoryLength = 6;
        private const int EntryLength = 16;
        private const int BitmapHeaderLength = 40;

        /// <summary>
        /// An image as a 32-bit bitmap: the header (with the height doubled, as an icon's counts its mask), the colors
        /// as straight-alpha BGRA rows from the bottom up, then the 1-bit mask, set where the image is fully see-through,
        /// its rows also from the bottom and each padded to four bytes. Windows draws by the alpha; the mask is for
        /// whatever reads the image without it.
        /// </summary>
        public static byte[] Bitmap(int pixels, ReadOnlySpan<byte> rgba)
        {
            var maskStride = ((pixels + 31) / 32) * 4;
            var colorLength = pixels * pixels * 4;
            var bytes = new byte[BitmapHeaderLength + colorLength + (maskStride * pixels)];
            var header = bytes.AsSpan();
            BinaryPrimitives.WriteInt32LittleEndian(header, BitmapHeaderLength);
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], pixels);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], pixels * 2);
            BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(header[14..], 32);
            // Compression BI_RGB (0), then the image's length; resolution and palette stay 0.
            BinaryPrimitives.WriteInt32LittleEndian(header[20..], colorLength + (maskStride * pixels));
            var colors = bytes.AsSpan(BitmapHeaderLength, colorLength);
            var mask = bytes.AsSpan(BitmapHeaderLength + colorLength);
            for (var y = 0; y < pixels; y++)
            {
                var row = pixels - 1 - y;
                for (var x = 0; x < pixels; x++)
                {
                    var from = ((y * pixels) + x) * 4;
                    var to = ((row * pixels) + x) * 4;
                    colors[to] = rgba[from + 2];
                    colors[to + 1] = rgba[from + 1];
                    colors[to + 2] = rgba[from];
                    colors[to + 3] = rgba[from + 3];
                    if (rgba[from + 3] == 0) mask[(row * maskStride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
            return bytes;
        }

        public static byte[] Write(IEnumerable<(int Pixels, byte[] Image)> entries)
        {
            var list = entries.ToList();
            var bytes = new byte[DirectoryLength + (EntryLength * list.Count) + list.Sum(e => e.Image.Length)];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), checked((ushort)list.Count));
            var at = DirectoryLength + (EntryLength * list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                var (pixels, image) = list[i];
                if (pixels is < 1 or > 256) throw new GeneratorException($"an icon image of {pixels} pixels doesn't fit an ico entry");
                var entry = bytes.AsSpan(DirectoryLength + (EntryLength * i), EntryLength);
                // Width and height, where 0 stands for 256; no palette; one plane of 32 bits.
                entry[0] = entry[1] = (byte)(pixels & 0xFF);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], 1);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 32);
                BinaryPrimitives.WriteInt32LittleEndian(entry[8..], image.Length);
                BinaryPrimitives.WriteInt32LittleEndian(entry[12..], at);
                image.CopyTo(bytes, at);
                at += image.Length;
            }
            return bytes;
        }
    }
}
