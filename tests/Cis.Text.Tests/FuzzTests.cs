using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Feeds corrupted and randomly mutated fonts to the reader. A font may fail to load, but only with
/// <see cref="InvalidFontException"/>; one that loads must answer every query (names, metrics, character map,
/// advances, bounds, outlines, at several instances) without throwing, within a time and allocation budget, and
/// with sane answers: finite geometry within range, which the CPU renderer then draws.
/// </summary>
/// <remarks>
/// Inputs are seeded, so a failure names the seed that reproduces it and saves the input. Set
/// <c>CIS_FUZZ_ITERATIONS</c> to run more mutants per font than the default (for a long local run).
/// </remarks>
public sealed class FuzzTests
{
    private const int DefaultIterations = 150;

    /// <summary>How long one input may take before it counts as a hang (generous: CI machines are slow).</summary>
    private static readonly TimeSpan s_inputTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How much one input may allocate. Exercising a valid test font allocates a few megabytes (glyph caches); a
    /// count or offset trusted from the data without checking would ask for far more.
    /// </summary>
    private const long AllocationBudget = 256L << 20;

    /// <summary>
    /// The real test fonts, and synthetic ones for tables they barely use: the Noto emoji subset has COLR layers,
    /// solid fills and one gradient, while these reach every paint format, variable paints and clip boxes, sbix
    /// bitmaps in several strikes, and a collection of variable faces with named instances.
    /// </summary>
    private static readonly string[] s_corpus =
    [
        .. TestFonts.All,
        .. new[] { "colr.ttf", "colr-variable.ttf", "colr-variable-nomap.ttf", "sbix.ttf", "instances.ttc" }.Select(name => System.IO.Path.Combine(SyntheticTests.Directory, name)),
    ];

    /// <summary>Names <see cref="FontFile.LoadFace(ReadOnlyMemory{byte}, string, string?)"/> looks up in a collection: by face, by instance, by family, and none.</summary>
    private static readonly (string PostScriptName, string? FamilyName)[] s_faceNames =
    [
        ("SourceSans3-Regular", null), ("NotoSans-Bold", null), ("NotoSansCJKsc-Black", null), ("Made-Up", "Noto Sans CJK SC"), ("Made-Up", null),
    ];

    public static TheoryData<string> Fonts { get; } = new(s_corpus.Select(System.IO.Path.GetFileName)!);

    [Theory]
    [MemberData(nameof(Fonts))]
    public void Mutated_fonts_fail_only_with_InvalidFontException(string font)
    {
        var original = File.ReadAllBytes(PathOf(font));
        var iterations = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_ITERATIONS"), CultureInfo.InvariantCulture, out var n) ? n : DefaultIterations;
        var fontSeed = StableHash(font);
        var loaded = 0;
        for (var i = 0; i < iterations; i++)
        {
            var seed = fontSeed + i;
            var (mutant, description) = Mutator.Mutate(original, seed);
            if (Run(mutant, font, seed, description)) loaded++;
        }
        // Mutations should mostly hit data past the table directory, so most mutants still load and get exercised.
        Assert.True(loaded >= iterations / 4, $"Only {loaded} of {iterations} mutants of {font} loaded; the fuzzer barely reaches the tables.");
    }

    [Theory]
    [MemberData(nameof(Fonts))]
    public void Truncated_fonts_fail_only_with_InvalidFontException(string font)
    {
        var original = File.ReadAllBytes(PathOf(font));
        var random = new Random(StableHash(font));
        // Every short prefix, then prefixes throughout the file (cutting tables, then glyph data, short).
        var lengths = Enumerable.Range(0, 64).Concat(Enumerable.Range(0, 200).Select(_ => random.Next(original.Length)));
        foreach (var length in lengths) Run(original[..length], font, length, $"truncated to {length} bytes");
    }

    [Fact]
    public void Unmutated_fonts_load_and_exercise_cleanly()
    {
        foreach (var path in s_corpus) Assert.True(Run(File.ReadAllBytes(path), System.IO.Path.GetFileName(path), 0, "unmutated"));
    }

    /// <summary>Exercises one input on its own thread, failing on a foreign exception, a hang or a runaway allocation.</summary>
    /// <returns>Whether the input loaded as a font.</returns>
    private static bool Run(byte[] data, string font, int seed, string description)
    {
        Exception? failure = null;
        var loaded = false;
        long allocated = 0;
        var thread = new Thread(() =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                loaded = Exercise(data);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        })
        { IsBackground = true, Name = "Fuzz input" };
        thread.Start();
        var finished = thread.Join(s_inputTimeout);
        if (finished && failure is null && allocated <= AllocationBudget) return loaded;

        var saved = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-fuzz-{System.IO.Path.GetFileNameWithoutExtension(font)}-{seed}.bin");
        File.WriteAllBytes(saved, data);
        var problem = !finished ? $"did not finish within {s_inputTimeout.TotalSeconds} s"
            : failure is not null ? $"threw {failure}"
            : $"allocated {allocated >> 20} MB";
        Assert.Fail($"{font}, seed {seed} ({description}) {problem}. The input is saved at {saved}.");
        return false;
    }

    /// <summary>Loads a font and queries everything; returns false if no face of it loaded.</summary>
    private static bool Exercise(byte[] data)
    {
        // In a collection, finding one face reads only the others' directories, names and instances, so faces load
        // one by one even where a malformed one keeps the whole file from loading: exercise each face found.
        var faces = new List<FontFace>();
        if (data.AsSpan().StartsWith("ttcf"u8))
        {
            foreach (var (postScriptName, familyName) in s_faceNames)
            {
                try
                {
                    var face = FontFile.LoadFace(data, postScriptName, familyName);
                    if (!faces.Exists(f => f.Index == face.Index)) faces.Add(face);
                }
                catch (InvalidFontException)
                {
                }
            }
        }
        try
        {
            faces = [.. FontFile.Load(data).Faces];
        }
        catch (InvalidFontException)
        {
            if (faces.Count == 0) return false;
        }

        foreach (var face in faces)
        {
            _ = (face.FamilyName, face.SubfamilyName, face.FullName, face.PostScriptName, face.Weight, face.Width, face.Style, face.Metrics);
            foreach (var instance in face.NamedInstances) _ = (instance.Name, instance.PostScriptName, instance.Variations.Count);
            for (var c = 0; c < 0x3000; c++)
            {
                face.TryGetGlyph(c, out _);
                face.TryGetGlyph(c, 0xFE0F, out _);
            }
            foreach (var c in (ReadOnlySpan<int>)[0x1F600, 0x1F44D, 0x1F3FD, 0x2764, 0x1F389, 0x10FFFF, -1, 0x110000, int.MaxValue]) face.TryGetGlyph(c, out _);

            foreach (var typeface in Instances(face))
            {
                var m = typeface.Metrics;
                Sane("metrics", m.Ascent, m.Descent, m.LineGap, m.CapHeight, m.XHeight, m.UnderlinePosition, m.UnderlineThickness, m.StrikeoutPosition, m.StrikeoutThickness);
                var sink = new CheckingSink();
                var colorRasterizer = new ColorGlyphRasterizer();
                for (var g = 0; g <= face.GlyphCount; g++)
                {
                    var glyph = (ushort)Math.Min(g, ushort.MaxValue);
                    var bounds = typeface.GetGlyphBounds(glyph);
                    if (!bounds.IsEmpty) Sane("bounds", bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
                    var advance = typeface.GetAdvanceWidth(glyph);
                    Sane("advance", advance);
                    if (advance < 0) throw new InvalidOperationException($"Glyph {glyph} has a negative advance {advance}.");
                    typeface.TryGetGlyphOutline(glyph, sink);
                    if (typeface.IsColorGlyph(glyph)) RenderColor(colorRasterizer, typeface, glyph);
                }
                // Asking again reads the caches the first pass filled.
                for (var g = 0; g < face.GlyphCount; g++) _ = typeface.GetGlyphBounds((ushort)g);
                // Drawing is the slow part; the default instance exercises the renderer's side of every glyph.
                if (!typeface.IsVariationInstance) Render(typeface);
            }
        }
        return true;
    }

    /// <summary>The largest magnitude a reader's answer may have: the reader's own bound on glyph coordinates.</summary>
    private const float MaxMagnitude = 16 * 16384;

    private static void Sane(string what, params ReadOnlySpan<float> values)
    {
        foreach (var value in values)
        {
            if (!(MathF.Abs(value) <= MaxMagnitude)) throw new InvalidOperationException($"The {what} include {value}.");
        }
    }

    /// <summary>Draws every glyph (in runs, at two sizes) with the CPU renderer, as an app would.</summary>
    private static void Render(Typeface typeface)
    {
        using var renderer = new SoftwareRenderer();
        var placements = new GlyphPlacement[Math.Min(typeface.Face.GlyphCount, 512)];
        var scene = TestScenes.Record(context =>
        {
            for (var first = 0; first < typeface.Face.GlyphCount; first += placements.Length)
            {
                var count = Math.Min(placements.Length, typeface.Face.GlyphCount - first);
                for (var i = 0; i < count; i++) placements[i] = new GlyphPlacement((ushort)(first + i), i % 16 * 12, i / 16 * 12);
                foreach (var size in (ReadOnlySpan<float>)[9, 48])
                {
                    context.DrawGlyphRun(new GlyphRun(typeface, size, placements.AsSpan(0, count)), new Point(2, 10), Colors.Black);
                }
            }
        }, Colors.White);
        renderer.Render(scene, new Size(200, 200), 1, null);
    }

    /// <summary>
    /// Paints a color glyph into a small bitmap, as the renderers' glyph caches will: at its size, and at a smaller and
    /// a larger em, which bitmap glyphs draw from other strikes.
    /// </summary>
    private static void RenderColor(ColorGlyphRasterizer rasterizer, Typeface typeface, ushort glyph)
    {
        const int Size = 24;
        var pixels = new byte[Size * Size * 4];
        foreach (var em in (ReadOnlySpan<float>)[Size, 9, 90])
        {
            var scale = em / typeface.Face.UnitsPerEm;
            var toPixels = new Matrix3x2(scale, 0, 0, -scale, 0, Size * 0.8f);
            rasterizer.Render(typeface, glyph, toPixels, Colors.Black, pixels, Size, Size, Size * 4, out _);
        }
    }

    private static string PathOf(string font) => s_corpus.Single(path => System.IO.Path.GetFileName(path) == font);

    private static IEnumerable<Typeface> Instances(FontFace face)
    {
        yield return new Typeface(face);
        foreach (var axis in face.Axes)
        {
            yield return new Typeface(face, new FontVariation(axis.Tag, axis.Minimum));
            yield return new Typeface(face, new FontVariation(axis.Tag, axis.Maximum));
        }
        if (face.Axes.Count > 0)
        {
            yield return new Typeface(face, [.. face.Axes.Select(a => new FontVariation(a.Tag, (a.Minimum + (2 * a.Default) + a.Maximum) / 4))]);
        }
        // A named instance's values come from the data too, unchecked: the typeface clamps them to the axes.
        if (face.NamedInstances.Count > 0) yield return new Typeface(face, [.. face.NamedInstances[^1].Variations]);
    }

    private static int StableHash(string text)
    {
        var hash = 17;
        foreach (var c in text) hash = unchecked((hash * 31) + c);
        return hash & 0x3FFFFFFF;
    }

    /// <summary>Accepts outlines, failing on a coordinate that is not finite or out of range.</summary>
    private sealed class CheckingSink : IPathSink
    {
        public void MoveTo(Point p) => Sane("outline", p.X, p.Y);

        public void LineTo(Point p) => Sane("outline", p.X, p.Y);

        public void QuadTo(Point control, Point end) => Sane("outline", control.X, control.Y, end.X, end.Y);

        public void CubicTo(Point control1, Point control2, Point end) => Sane("outline", control1.X, control1.Y, control2.X, control2.Y, end.X, end.Y);

        public void Close()
        {
        }
    }
}

/// <summary>Seeded mutations of a font file, aimed at its tables' contents rather than only its header.</summary>
internal static class Mutator
{
    private static readonly uint[] s_interesting = [0, 1, 0x7F, 0x80, 0xFF, 0x7FFF, 0x8000, 0xFFFF, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF];

    public static (byte[] Data, string Description) Mutate(byte[] original, int seed)
    {
        var random = new Random(seed);
        var data = (byte[])original.Clone();
        var tables = Tables(data);
        var steps = 1 + random.Next(4);
        var description = new List<string>();
        for (var s = 0; s < steps; s++)
        {
            // Pick a table to aim at (or, sometimes, anywhere in the file).
            var (name, start, length) = tables.Count > 0 && random.Next(8) != 0 ? tables[random.Next(tables.Count)] : ("file", 0, data.Length);
            if (length <= 0) continue;
            switch (random.Next(5))
            {
                case 0:
                    {
                        var flips = 1 + random.Next(8);
                        for (var f = 0; f < flips; f++) data[start + random.Next(length)] ^= (byte)(1 << random.Next(8));
                        description.Add($"{flips} bit flips in {name}");
                        break;
                    }
                case 1:
                    {
                        var count = 1 + random.Next(16);
                        for (var f = 0; f < count; f++) data[start + random.Next(length)] = (byte)random.Next(256);
                        description.Add($"{count} random bytes in {name}");
                        break;
                    }
                case 2:
                    {
                        // A boundary value over a 16- or 32-bit field: counts, offsets and lengths are the weak spots.
                        var value = s_interesting[random.Next(s_interesting.Length)];
                        var size = random.Next(2) == 0 ? 2 : 4;
                        var at = start + (random.Next(Math.Max(1, length / size)) * size);
                        for (var b = 0; b < size && at + b < data.Length; b++) data[at + b] = (byte)(value >> (8 * (size - 1 - b)));
                        description.Add($"0x{value:X} as {size * 8} bits at {at} in {name}");
                        break;
                    }
                case 3:
                    {
                        // Copy a run of bytes from elsewhere in the table over another place in it.
                        var run = 1 + random.Next(Math.Min(64, length));
                        var from = start + random.Next(length - run + 1);
                        var to = start + random.Next(length - run + 1);
                        Array.Copy(data, from, data, to, run);
                        description.Add($"{run} bytes copied within {name}");
                        break;
                    }
                default:
                    {
                        var run = 1 + random.Next(Math.Min(32, length));
                        var at = start + random.Next(length - run + 1);
                        data.AsSpan(at, run).Fill(random.Next(2) == 0 ? (byte)0 : (byte)0xFF);
                        description.Add($"{run} bytes filled in {name}");
                        break;
                    }
            }
        }
        return (data, string.Join(", ", description));
    }

    /// <summary>The tables the original's directory lists (read leniently: these are only mutation targets).</summary>
    /// <summary>The tables of every face (each face's tables once, as collections share them), and the directories.</summary>
    private static List<(string Name, int Start, int Length)> Tables(byte[] data)
    {
        var tables = new List<(string, int, int)>();
        if (data.Length < 12) return tables;
        int[] directories = [0];
        if (data.AsSpan().StartsWith("ttcf"u8))
        {
            var faces = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)), (data.Length - 12) / 4);
            directories = [.. Enumerable.Range(0, faces).Select(i => (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + (4 * i))), int.MaxValue))];
            tables.Add(("collection header", 0, 12 + (4 * faces)));
        }
        foreach (var directory in directories)
        {
            if (directory > data.Length - 12) continue;
            var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(directory + 4));
            for (var i = 0; i < count && directory + 12 + (16L * (i + 1)) <= data.Length; i++)
            {
                var record = directory + 12 + (16 * i);
                var name = System.Text.Encoding.ASCII.GetString(data, record, 4);
                var start = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 8)), int.MaxValue);
                var length = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 12)), int.MaxValue);
                if (length > 0 && start + (long)length <= data.Length && !tables.Contains((name, start, length))) tables.Add((name, start, length));
            }
            tables.Add(("table directory", directory, (int)Math.Min(data.Length - directory, 12 + (16L * count))));
        }
        return tables;
    }
}
