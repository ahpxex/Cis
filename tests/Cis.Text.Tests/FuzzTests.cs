using System.Globalization;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Feeds corrupted and randomly mutated fonts to the reader. A font may fail to load, but only with
/// <see cref="InvalidFontException"/>; one that loads must answer every query (names, metrics, character map,
/// advances, bounds, outlines, at several instances) without throwing, within a time and allocation budget.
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

    public static TheoryData<string> Fonts { get; } = new(TestFonts.All.Select(System.IO.Path.GetFileName)!);

    [Theory]
    [MemberData(nameof(Fonts))]
    public void Mutated_fonts_fail_only_with_InvalidFontException(string font)
    {
        var original = File.ReadAllBytes(TestFonts.Font(font));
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
        var original = File.ReadAllBytes(TestFonts.Font(font));
        var random = new Random(StableHash(font));
        // Every short prefix, then prefixes throughout the file (cutting tables, then glyph data, short).
        var lengths = Enumerable.Range(0, 64).Concat(Enumerable.Range(0, 200).Select(_ => random.Next(original.Length)));
        foreach (var length in lengths) Run(original[..length], font, length, $"truncated to {length} bytes");
    }

    [Fact]
    public void Unmutated_fonts_load_and_exercise_cleanly()
    {
        foreach (var path in TestFonts.All) Assert.True(Run(File.ReadAllBytes(path), System.IO.Path.GetFileName(path), 0, "unmutated"));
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
        }, 16 << 20)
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

    /// <summary>Loads a font and queries everything; returns false if it did not load.</summary>
    private static bool Exercise(byte[] data)
    {
        FontFile file;
        try
        {
            file = FontFile.Load(data);
        }
        catch (InvalidFontException)
        {
            return false;
        }

        foreach (var face in file.Faces)
        {
            _ = (face.FamilyName, face.SubfamilyName, face.FullName, face.PostScriptName, face.Weight, face.Width, face.Style, face.Metrics);
            for (var c = 0; c < 0x3000; c++)
            {
                face.TryGetGlyph(c, out _);
                face.TryGetGlyph(c, 0xFE0F, out _);
            }
            foreach (var c in (ReadOnlySpan<int>)[0x1F600, 0x1F44D, 0x1F3FD, 0x2764, 0x1F389, 0x10FFFF, -1, 0x110000, int.MaxValue]) face.TryGetGlyph(c, out _);

            foreach (var typeface in Instances(face))
            {
                _ = typeface.Metrics;
                var sink = new CountingSink();
                for (var g = 0; g <= face.GlyphCount; g++)
                {
                    var glyph = (ushort)Math.Min(g, ushort.MaxValue);
                    _ = typeface.GetGlyphBounds(glyph);
                    _ = typeface.GetAdvanceWidth(glyph);
                    typeface.TryGetGlyphOutline(glyph, sink);
                }
                // Asking again reads the caches the first pass filled.
                for (var g = 0; g < face.GlyphCount; g++) _ = typeface.GetGlyphBounds((ushort)g);
            }
        }
        return true;
    }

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
    }

    private static int StableHash(string text)
    {
        var hash = 17;
        foreach (var c in text) hash = unchecked((hash * 31) + c);
        return hash & 0x3FFFFFFF;
    }

    private sealed class CountingSink : IPathSink
    {
        public long Count { get; private set; }

        public void MoveTo(Point p) => Count++;

        public void LineTo(Point p) => Count++;

        public void QuadTo(Point control, Point end) => Count++;

        public void CubicTo(Point control1, Point control2, Point end) => Count++;

        public void Close() => Count++;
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
    private static List<(string Name, int Start, int Length)> Tables(byte[] data)
    {
        var tables = new List<(string, int, int)>();
        if (data.Length < 12) return tables;
        var count = (data[4] << 8) | data[5];
        for (var i = 0; i < count && 12 + (16 * (i + 1)) <= data.Length; i++)
        {
            var record = 12 + (16 * i);
            var name = System.Text.Encoding.ASCII.GetString(data, record, 4);
            var start = (data[record + 8] << 24) | (data[record + 9] << 16) | (data[record + 10] << 8) | data[record + 11];
            var length = (data[record + 12] << 24) | (data[record + 13] << 16) | (data[record + 14] << 8) | data[record + 15];
            if (start >= 0 && length > 0 && start + (long)length <= data.Length) tables.Add((name, start, length));
        }
        tables.Add(("table directory", 0, Math.Min(data.Length, 12 + (16 * count))));
        return tables;
    }
}
