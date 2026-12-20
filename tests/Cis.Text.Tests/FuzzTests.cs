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
/// advances, bounds, outlines, at several instances) and shape text without throwing, within a time and allocation
/// budget, and with sane answers: finite geometry within range, which the CPU renderer then draws, and glyphs whose
/// clusters stay in the text and in order.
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
    /// The fonts with the most layout: every lookup type (the synthetic font), the script fonts (Thai's also with the
    /// private-use glyphs it falls back to, three Indic ones also with only their old tags, and the synthetic Indic
    /// and Universal Shaping Engine ones), the legacy kern table's subtable formats in its OpenType and Apple forms, kerx's formats with ankr, and
    /// every subtable type of morx and of mort, with feat, and records of morx turned on by the languages of ltag.
    /// </summary>
    private static readonly string[] s_layoutFonts =
    [
        "NotoSans-Synthetic.ttf", "NotoSans-Subset.ttf", "NotoSansArabic-Subset.ttf", "NotoSansArabic-Synthetic.ttf", "NotoSansHebrew-Subset.ttf",
        "NotoSansSyriac-Subset.ttf", "NotoSansKR-Subset.ttf", "AatTest-Kern.ttf", "AatTest-KernCross.ttf", "AatTest-KernApple.ttf",
        "AatTest-Kerx.ttf", "AatTest-Morx.ttf", "AatTest-Mort.ttf", "AatTest-MorxLtag.ttf", "AatTest-Trak.ttf",
        "NotoSansThai-Subset.ttf", "NotoSansThai-Pua.ttf", "NotoSansLao-Subset.ttf", "NotoSansKhmer-Subset.ttf",
        "NotoSansMyanmar-Subset.ttf", "NotoSansMyanmar-Synthetic.ttf", "NotoSansDevanagari-Subset.ttf", "NotoSansDevanagari-Old.ttf",
        "NotoSansBengali-Subset.ttf", "NotoSansGurmukhi-Subset.ttf", "NotoSansOriya-Subset.ttf", "NotoSansTamil-Subset.ttf",
        "NotoSansTelugu-Subset.ttf", "NotoSansKannada-Subset.ttf", "NotoSansKannada-Old.ttf", "NotoSansMalayalam-Subset.ttf",
        "NotoSansMalayalam-Old.ttf", "IndicTest-New.ttf", "IndicTest-Old.ttf", "NotoSansNewa-Subset.ttf", "NotoSansSinhala-Subset.ttf",
        "NotoSansMongolian-Subset.ttf", "UseTest.ttf", "UseTest-Dev3.ttf", "VariationTest-Lookups.ttf",
    ];

    /// <summary>
    /// The real test fonts, and synthetic ones for tables they barely use: the Noto emoji subsets have COLR layers,
    /// solid fills and one gradient, and CBDT bitmaps in one index format, while these reach every paint format,
    /// variable paints and clip boxes, sbix bitmaps in several strikes, CBDT bitmaps in every index format, and a
    /// collection of variable faces with named instances. Then the layout fonts.
    /// </summary>
    private static readonly string[] s_corpus =
    [
        .. TestFonts.All,
        .. new[] { "colr.ttf", "colr-variable.ttf", "colr-variable-nomap.ttf", "sbix.ttf", "cbdt.ttf", "instances.ttc" }.Select(name => System.IO.Path.Combine(SyntheticTests.Directory, name)),
        .. s_layoutFonts.Select(TestFonts.Font),
    ];

    /// <summary>Names <see cref="FontFile.LoadFace(ReadOnlyMemory{byte}, string, string?)"/> looks up in a collection: by face, by instance, by family, and none.</summary>
    private static readonly (string PostScriptName, string? FamilyName)[] s_faceNames =
    [
        ("SourceSans3-Regular", null), ("NotoSans-Bold", null), ("NotoSansCJKsc-Black", null), ("Made-Up", "Noto Sans CJK SC"), ("Made-Up", null),
    ];

    public static TheoryData<string> Fonts { get; } = new(s_corpus.Select(System.IO.Path.GetFileName)!);

    public static TheoryData<string> LayoutFonts { get; } = new(s_layoutFonts);

    /// <summary>Tables that shaping reads, which <see cref="Mutated_layout_tables_fail_only_with_InvalidFontException"/> aims at.</summary>
    private static readonly string[] s_layoutTables = ["GSUB", "GPOS", "GDEF", "cmap", "kern", "kerx", "ankr", "morx", "mort", "feat", "trak", "STAT"];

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
    [MemberData(nameof(LayoutFonts))]
    public void Mutated_layout_tables_fail_only_with_InvalidFontException(string font)
    {
        var original = File.ReadAllBytes(PathOf(font));
        var iterations = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_ITERATIONS"), CultureInfo.InvariantCulture, out var n) ? n : DefaultIterations;
        var fontSeed = StableHash(font) ^ 0x5A5A5A5;
        var loaded = 0;
        for (var i = 0; i < iterations; i++)
        {
            var seed = fontSeed + i;
            var (mutant, description) = Mutator.Mutate(original, seed, s_layoutTables);
            if (Run(mutant, font, seed, description, shapeOnly: true)) loaded++;
        }
        Assert.True(loaded >= iterations / 2, $"Only {loaded} of {iterations} mutants of {font} loaded; few reach shaping.");
    }

    /// <summary>
    /// An Arabic font without GSUB, whose forms and ligatures shaping makes from the presentation forms in its cmap:
    /// mutated in the tables that fallback reads.
    /// </summary>
    [Theory]
    [InlineData("NotoSansArabic-Subset.ttf")]
    public void Mutated_fonts_without_GSUB_fail_only_with_InvalidFontException(string font)
    {
        var original = ShapingReferenceTests.WithoutTables(File.ReadAllBytes(PathOf(font)), ["GSUB"]);
        var iterations = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_ITERATIONS"), CultureInfo.InvariantCulture, out var n) ? n : DefaultIterations;
        var fontSeed = StableHash(font) ^ 0x3C3C3C3;
        var loaded = 0;
        for (var i = 0; i < iterations; i++)
        {
            var seed = fontSeed + i;
            var (mutant, description) = Mutator.Mutate(original, seed, ["cmap", "GDEF", "GPOS"]);
            if (Run(mutant, font, seed, description, shapeOnly: true)) loaded++;
        }
        Assert.True(loaded >= iterations / 2, $"Only {loaded} of {iterations} mutants of {font} without GSUB loaded; few reach shaping.");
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

    /// <summary>
    /// Mutated and truncated fonts load from a file read a range at a time (as fonts that may not be mapped are) as
    /// from their bytes in memory: the same face with the same tables, or the same error, and nothing else thrown.
    /// </summary>
    [Theory]
    [MemberData(nameof(Fonts))]
    public void Files_read_a_range_at_a_time_load_as_their_bytes_in_memory(string font)
    {
        var original = File.ReadAllBytes(PathOf(font));
        var fontSeed = StableHash(font) ^ 0x1F1F1F1;
        var random = new Random(fontSeed);
        var inputs = Enumerable.Range(0, 60).Select(i => Mutator.Mutate(original, fontSeed + i))
            .Concat(Enumerable.Range(0, 30).Select(_ => random.Next(original.Length)).Prepend(11).Prepend(0).Select(length => (original[..length], $"truncated to {length} bytes")))
            .Prepend((original, "unmutated"));
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-ranges-{Guid.NewGuid():N}.bin");
        try
        {
            foreach (var (data, description) in inputs)
            {
                File.WriteAllBytes(path, data);
                foreach (var (postScriptName, familyName) in s_faceNames)
                {
                    try
                    {
                        LoadingTests.AssertSameOutcome(data, path, postScriptName, familyName);
                    }
                    catch (Exception e)
                    {
                        File.WriteAllBytes(path + ".input", data);
                        throw new InvalidOperationException($"{font} ({description}), face {postScriptName}: {e.Message} The input is saved at {path}.input.", e);
                    }
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unmutated_fonts_load_and_exercise_cleanly()
    {
        foreach (var path in s_corpus) Assert.True(Run(File.ReadAllBytes(path), System.IO.Path.GetFileName(path), 0, "unmutated"));
    }

    /// <summary>Exercises one input on its own thread, failing on a foreign exception, a hang or a runaway allocation.</summary>
    /// <returns>Whether the input loaded as a font.</returns>
    private static bool Run(byte[] data, string font, int seed, string description, bool shapeOnly = false)
    {
        Exception? failure = null;
        var loaded = false;
        long allocated = 0;
        var thread = new Thread(() =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                loaded = Exercise(data, shapeOnly);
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

    /// <summary>Loads a font and queries everything (or only shapes text with it); returns false if no face of it loaded.</summary>
    private static bool Exercise(byte[] data, bool shapeOnly)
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

        var shaper = new TextShaper();
        foreach (var face in faces)
        {
            if (shapeOnly)
            {
                foreach (var typeface in Instances(face)) Shape(shaper, typeface);
                continue;
            }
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
                Shape(shaper, typeface);
                // Drawing is the slow part; the default instance exercises the renderer's side of every glyph.
                if (!typeface.IsVariationInstance) Render(typeface);
            }
        }
        return true;
    }

    /// <summary>Texts in the scripts the shapers handle, with marks, joiners, contexts and the characters the fonts' rules look for.</summary>
    private static readonly (string Text, Script Script, TextDirection Direction)[] s_shapingTexts =
    [
        ("office affix fluffiest f\u0301i x\u0301yz", Script.Latin, TextDirection.LeftToRight),
        ("abcdefghijklmnopqrstuvwxyz Wave AVATAR eat bet nmnmuvw", Script.Latin, TextDirection.LeftToRight),
        ("a\u0301\u0300 e\u0303\u0323 \u1EC7 \u00E9 \u0301 1/2 \u2003 \u200D\u200C", Script.Latin, TextDirection.RightToLeft),
        ("AVA Tote TTo T-o Te-a abcd bcd K, Ka LT P, P. Wa, x T\u0301o", Script.Latin, TextDirection.LeftToRight),
        ("AVA Tote TTo abcd bcd K, Ka LT P, P. x", Script.Latin, TextDirection.RightToLeft),
        ("Tea Wa Yo Ka Qa Fa La a\u0300 a,\u0300 A\u0323 i\u0323 \u0323A", Script.Latin, TextDirection.LeftToRight),
        ("pabq pabcdr qab fg hx xyz x\u0301yz xy. stu mn mxn i kk LW KE abcde onj", Script.Latin, TextDirection.LeftToRight),
        ("pabcdv fxg hfg xxyz st\u0300u m n k LW WL EK ik", Script.Latin, TextDirection.RightToLeft),
        ("oT eT aW aY aK oF a\u0300 i\u0323", Script.Hebrew, TextDirection.RightToLeft),
        ("\u0645\u0631\u062D\u0628\u0627 \u0644\u0627 \u0628\u0651\u064E \u0640\u0640 \u0661\u0662", Script.Arabic, TextDirection.RightToLeft),
        ("\u0628\u0644\u0622 \u0628\u0651\u064C \u0644\u0645\u062D\u0628 \u0627\u064F\u0654\u0655 \u0601\u0661\u0662\u0663 \u0628\u200D\u0627\u0628\u0631", Script.Arabic, TextDirection.RightToLeft),
        ("\u05E9\u05C1\u05B8\u05DC\u05D5\u05B9\u05DD \uFB2A", Script.Hebrew, TextDirection.RightToLeft),
        ("\u0710\u0712\u0713\u0718 \u0715\u0308 \u070F\u0712\u0710\u072A\u0710", Script.Syriac, TextDirection.RightToLeft),
        ("\u1100\u1161\u11A8 \u1100\u1161 \uAC00\u302E \u3131", Script.Hangul, TextDirection.LeftToRight),
        ("\u0E19\u0E49\u0E33 \u0E1B\u0E31\u0E49\u0E33 \u0E0D\u0E38 \u0E1B\u0E34\u0E49 \u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35", Script.Thai, TextDirection.LeftToRight),
        ("\u0E99\u0EC9\u0EB3 \u0E81\u0EB1\u0EC9\u0EB3 \u0EAA\u0EB0\u0E9A\u0EB2\u0E8D", Script.Lao, TextDirection.LeftToRight),
        ("\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A \u1784\u17D2\u1782\u17D2\u179A\u17BE \u17C1\u17D2\u1780", Script.Khmer, TextDirection.LeftToRight),
        ("\u1019\u103C\u1014\u103A\u1019\u102C \u1004\u103A\u1039\u1000\u103C\u1031\u1031 \u1031\u1000\u1039\u1001\u103C", Script.Myanmar, TextDirection.LeftToRight),
        ("\u0939\u093F\u0928\u094D\u0926\u0940 \u0930\u094D\u0915\u093F \u0924\u094D\u0930\u094D\u0915 \u091F\u094D\u200C\u092F\u093F \u093F \u0905\u093E", Script.Devanagari, TextDirection.LeftToRight),
        ("\u09AC\u09BE\u0982\u09B2\u09BE \u09B0\u09CD\u09AF \u0995\u09CB \u0995\u09BF \u09B0\u09CD\u0995\u09BF", Script.Bengali, TextDirection.LeftToRight),
        ("\u0A2A\u0A70\u0A1C\u0A3E\u0A2C\u0A40 \u0A15\u0A4D\u0A30\u0A3F \u0A71\u0A15", Script.Gurmukhi, TextDirection.LeftToRight),
        ("\u0B30\u0B4D\u0B15\u0B4D\u0B5F \u0B15\u0B4C \u0B15\u0B4D\u0B30\u0B47", Script.Oriya, TextDirection.LeftToRight),
        ("\u0BA4\u0BAE\u0BBF\u0BB4\u0BCD \u0B95\u0BCA \u0BB8\u0BCD\u0BB0\u0BC0", Script.Tamil, TextDirection.LeftToRight),
        ("\u0C30\u0C4D\u200D\u0C15 \u0C15\u0C4D\u0C37 \u0C15\u0C48 \u0C38\u0C4D\u0C24\u0C4D\u0C30", Script.Telugu, TextDirection.LeftToRight),
        ("\u0CB0\u0CCD\u200D\u0C95 \u0C9A\u0CCD\u0C9A\u0CCD \u0C95\u0CCA \u0C95\u0CA8\u0CCD\u0CA8\u0CA1", Script.Kannada, TextDirection.LeftToRight),
        ("\u0D4E\u0D15 \u0D15\u0D4D\u0D30\u0D46 \u0D15\u0D4D\u0D32 \u0D2E\u0D32\u0D2F\u0D3E\u0D33\u0D02 \u0D4E", Script.Malayalam, TextDirection.LeftToRight),
        ("\U00011423\U00011442\U00011421\U00011436 \U0001142C\U00011442\U0001140E\U0001143E\U00011444 \U0001140E\U00011442\u200D\U00011432 \U00011436 \U0001144B", Script.Newa, TextDirection.LeftToRight),
        ("\u0DC1\u0DCA\u200D\u0DBB\u0DD3 \u0DBD\u0D82\u0D9A\u0DCF \u0DBB\u0DCA\u200D\u0D9A \u0D9A\u0DD9\u0DDB \u0DD9", Script.Sinhala, TextDirection.LeftToRight),
        ("\u182E\u1823\u1828\u182D\u1823\u182F \u182A\u1822\u1842\u1822\u182D\u180B \u1820\u180E\u1820 \u1828\u200D \u18A9", Script.Mongolian, TextDirection.LeftToRight),
        ("\u0930\u094D\u0915\u1BAB \u0915\u1C34\u0902 \u00B2\u034F \u092C\u092C \u092A\u092A\u092A \u0915\uAA34\u1A60\u0915 \u0915\u1B03\u17CB", Script.Devanagari, TextDirection.LeftToRight),
        ("\u6C49\u5B57 \u300C\u300D ABC \uD83D\uDE00\uD83D\uDC4D\uD83C\uDFFD", Script.Han, TextDirection.LeftToRight),
    ];

    private static readonly FeatureSetting[][] s_shapingFeatures =
    [
        [],
        [.. Enumerable.Range(1, 23).Select(i => new FeatureSetting(Tags.Make($"ss{i:00}"), 1))],
        [new(Tags.Make("aalt"), 2), new(Tags.Make("smcp"), 1), new(Tags.Make("liga"), 0, 2, 6), new(Tags.Make("ss03"), 3), new(Tags.Make("dlig"), 1)],
    ];

    /// <summary>
    /// Shapes the texts with a few feature sets, checking what shaping promises whatever the font says: clusters inside
    /// the text and in order (ascending, or descending for right-to-left), and no more glyphs than the buffer's limit
    /// (a font may legitimately multiply glyphs up to it).
    /// </summary>
    private static void Shape(TextShaper shaper, Typeface typeface)
    {
        foreach (var (text, script, direction) in s_shapingTexts)
        {
            foreach (var features in s_shapingFeatures)
            {
                // Shape the middle of the text, so contexts on both sides are read too.
                var start = Math.Min(2, text.Length);
                var length = text.Length - (2 * start);
                // In a language, so that ltag's languages are read and matched (mutated, against one that is valid).
                shaper.Shape(typeface, text, start, length, script, direction, default, features, languageTag: "pl-pl");
                var glyphs = shaper.Glyphs;
                if (glyphs.Length > GlyphBuffer.MaxLengthFor(length)) throw new InvalidOperationException($"Shaping {length} characters made {glyphs.Length} glyphs.");
                if (shaper.Positions.Length != glyphs.Length) throw new InvalidOperationException("Shaping made a different number of positions than glyphs.");
                for (var i = 0; i < glyphs.Length; i++)
                {
                    var cluster = glyphs[i].Cluster;
                    if (cluster < start || cluster >= start + Math.Max(length, 1)) throw new InvalidOperationException($"Glyph {i} has cluster {cluster}, outside the text.");
                    if (i > 0 && (direction == TextDirection.LeftToRight ? cluster < glyphs[i - 1].Cluster : cluster > glyphs[i - 1].Cluster))
                        throw new InvalidOperationException($"Glyph {i}'s cluster {cluster} is out of order after {glyphs[i - 1].Cluster}.");
                }
            }
        }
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

    /// <summary>Mutates <paramref name="original"/>, aiming at the tables <paramref name="only"/> names when it's given.</summary>
    public static (byte[] Data, string Description) Mutate(byte[] original, int seed, string[]? only = null)
    {
        var random = new Random(seed);
        var data = (byte[])original.Clone();
        var tables = Tables(data);
        if (only is not null) tables = tables.FindAll(t => Array.IndexOf(only, t.Name) >= 0);
        var steps = 1 + random.Next(4);
        var description = new List<string>();
        for (var s = 0; s < steps; s++)
        {
            // Pick a table to aim at (or, sometimes, anywhere in the file).
            var (name, start, length) = tables.Count > 0 && (only is not null || random.Next(8) != 0) ? tables[random.Next(tables.Count)] : ("file", 0, data.Length);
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
