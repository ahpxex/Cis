using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using Cis.Graphics;
using Cis.Rendering.Software;

namespace Cis.Generators;

/// <summary>
/// Writes <c>samples/Cis.Gallery/Assets/orbit.png</c>, the animated picture the gallery's image page plays: a planet
/// going round a star, in front of it and behind it, as an animated PNG of 30 frames, 50 ms each, for ever. It is drawn
/// with the framework, on a transparent ground.
/// </summary>
internal static class SampleAnimation
{
    /// <summary>The picture's size in points, and its pixels to a point.</summary>
    private const int Size = 80;
    private const int Density = 2;
    private const int Frames = 30;
    private const ushort Milliseconds = 50;

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        using var renderer = new SoftwareRenderer();
        const int Pixels = Size * Density;

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Pixels);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Pixels);
        header[8] = 8;
        header[9] = 6;
        // How many frames, and how many times to play them: 0 for ever.
        var control = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(control, Frames);
        var png = new List<byte>([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        StablePng.Chunk(png, "IHDR", header);
        StablePng.Chunk(png, "acTL", control);
        var sequence = 0;
        for (var frame = 0; frame < Frames; frame++)
        {
            StablePng.Chunk(png, "fcTL", FrameControl(sequence++, Pixels));
            var data = Compress(Draw(renderer, frame), Pixels);
            if (frame == 0)
            {
                StablePng.Chunk(png, "IDAT", data);
                continue;
            }
            var numbered = new byte[4 + data.Length];
            BinaryPrimitives.WriteInt32BigEndian(numbered, sequence++);
            data.CopyTo(numbered, 4);
            StablePng.Chunk(png, "fdAT", numbered);
        }
        StablePng.Chunk(png, "IEND", []);
        var path = Sources.InRepository("samples/Cis.Gallery/Assets/orbit.png");
        File.WriteAllBytes(path, [.. png]);
        return $"wrote {path} ({png.Count} bytes, {Frames} frames of {Pixels}×{Pixels})";
    }

    /// <summary>A whole frame, taking the place of the one before it (dispose none, blend source).</summary>
    private static byte[] FrameControl(int sequence, int pixels)
    {
        var chunk = new byte[26];
        BinaryPrimitives.WriteInt32BigEndian(chunk, sequence);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4), pixels);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(8), pixels);
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(20), Milliseconds);
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(22), 1000);
        return chunk;
    }

    private static byte[] Compress(byte[] rgba, int pixels)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize))
        {
            var stride = pixels * 4;
            for (var y = 0; y < pixels; y++)
            {
                // Unfiltered: flat colors repeat as they are.
                zlib.WriteByte(0);
                zlib.Write(rgba, y * stride, stride);
            }
        }
        return output.ToArray();
    }

    /// <summary>Frame <paramref name="index"/>, straight-alpha RGBA.</summary>
    private static byte[] Draw(SoftwareRenderer renderer, int index)
    {
        var context = new DrawingContext();
        var center = new Point(Size / 2f, Size / 2f);
        // The orbit seen from a little above: an ellipse, tilted.
        const float A = 33, B = 11, Tilt = -0.35f;
        var angle = MathF.Tau * index / Frames;
        var (sin, cos) = MathF.SinCos(Tilt);
        Point At(float t)
        {
            var (y, x) = MathF.SinCos(t);
            (x, y) = (x * A, y * B);
            return new Point(center.X + (x * cos) - (y * sin), center.Y + (x * sin) + (y * cos));
        }
        // The half further away (above) goes under the star, and so does the planet on it.
        var behind = MathF.Sin(angle) < 0;
        DrawHalf(MathF.PI);
        if (behind) DrawPlanet();
        context.FillRectangle(new Rect(center.X - 14, center.Y - 14, 28, 28),
            Brush.LinearGradient(new Point(0, center.Y - 14), new Point(0, center.Y + 14), Color.FromRgb(0xFF, 0xC4, 0x3D), Color.FromRgb(0xF5, 0x8A, 0x1F)), new CornerRadius(14));
        DrawHalf(0);
        // Beside the star it is on the line, whichever half it is on.
        var planet = At(angle);
        if (!behind || Vector2.Distance(new Vector2(planet.X, planet.Y), new Vector2(center.X, center.Y)) > 20) DrawPlanet();
        var scene = new Scene();
        context.FinishScene(scene, Colors.Transparent);
        _ = renderer.Render(scene, new Size(Size, Size), Density, damage: null);
        var rgba = new byte[Size * Density * Size * Density * 4];
        PngEncoder.StraightRgba(renderer.Pixels, rgba);
        return rgba;

        void DrawHalf(float from)
        {
            var path = new PathBuilder();
            path.MoveTo(At(from));
            for (var i = 1; i <= 32; i++) path.LineTo(At(from + (MathF.PI * i / 32)));
            context.StrokePath(path.Build(), new StrokeStyle(1.25f), Color.FromRgb(0x8A, 0x93, 0xA6));
        }

        void DrawPlanet()
        {
            var at = At(angle);
            // Nearer, it is larger.
            var radius = 5 + (1.2f * MathF.Sin(angle));
            context.FillRectangle(new Rect(at.X - radius, at.Y - radius, radius * 2, radius * 2), Color.FromRgb(0x2F, 0x7C, 0xF6), new CornerRadius(radius));
        }
    }
}
