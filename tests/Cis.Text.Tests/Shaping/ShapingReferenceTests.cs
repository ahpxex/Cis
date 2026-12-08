using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Shapes the texts of the reference data (<c>make_shaping_reference.py</c>, from HarfBuzz's hb-shape) and checks every
/// glyph: its id, cluster, advance, offsets and unsafe-to-break flag. Each text is shaped as HarfBuzz shapes it, then
/// with the clusters merged into order (<see cref="TextShaper.OrderClusters"/>), which must change nothing but the
/// clusters HarfBuzz leaves out of order.
/// </summary>
/// <remarks>
/// Setting <c>CIS_SHAPING_REFERENCE</c> to a file the script wrote for other fonts (by absolute path) checks those
/// too: that is how the system's fonts, which can't be committed, are compared locally.
/// </remarks>
public class ShapingReferenceTests
{
    private static readonly string s_directory = System.IO.Path.Combine(SourceDirectory(), "Shaping");

    [Fact]
    public void Shaping_matches_harfbuzz_on_the_test_fonts() => Check(System.IO.Path.Combine(s_directory, "shaping-reference.txt.gz"));

    [Fact]
    public void Shaping_matches_harfbuzz_on_local_fonts()
    {
        var path = Environment.GetEnvironmentVariable("CIS_SHAPING_REFERENCE");
        Assert.SkipWhen(string.IsNullOrEmpty(path), "CIS_SHAPING_REFERENCE names no local reference file.");
        Check(path!);
    }

    private static void Check(string path)
    {
        var shaper = new TextShaper();
        var fonts = new Dictionary<string, FontFace?>();
        var rejected = new Dictionary<string, string>();
        var typefaces = new Dictionary<(string, string), Typeface>();
        var failures = new List<string>();
        var checkedCount = 0;
        Group? group = null;
        foreach (var line in ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '@')
            {
                group = Group.Parse(line);
                continue;
            }
            Assert.NotNull(group);
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            var text = Unescape(line[..tab]);
            var expected = line[(tab + 1)..];

            var fontKey = group.Font + "|" + string.Join(",", group.Drop);
            if (!fonts.TryGetValue(fontKey, out var face))
            {
                var fontPath = System.IO.Path.IsPathRooted(group.Font) ? group.Font : TestFonts.Font(group.Font);
                try
                {
                    var data = File.ReadAllBytes(fontPath);
                    face = FontFile.Load(group.Drop.Length == 0 ? data : WithoutTables(data, group.Drop)).Faces[0];
                }
                catch (InvalidFontException e)
                {
                    // Reported as one failure per text, so a rejected font counts like the texts it would have shaped.
                    face = null;
                    rejected[fontKey] = e.Message;
                }
                fonts[fontKey] = face;
            }
            if (face is null)
            {
                checkedCount++;
                failures.Add($"{group.Header}\n  rejected: {rejected[fontKey]}");
                continue;
            }
            if (!typefaces.TryGetValue((fontKey, group.Variations), out var typeface))
            {
                typeface = new Typeface(face, ParseVariations(group.Variations));
                typefaces[(fontKey, group.Variations)] = typeface;
            }

            var full = group.Before + text + group.After;
            var offset = group.Before.Length;
            var features = group.Features.Select(f => f.IsGlobal ? f : f with { Start = f.Start + offset, End = f.End == int.MaxValue ? int.MaxValue : f.End + offset }).ToArray();
            // As HarfBuzz shapes, clusters out of order and all; then with them merged into order, which changes
            // nothing where HarfBuzz's are in order.
            checkedCount++;
            shaper.OrderClusters = false;
            shaper.Shape(typeface, full, offset, text.Length, group.Script, group.Direction, group.Language, features,
                group.BeginningOfText, group.EndOfText, group.PointSize, group.LanguageTag);
            var actual = Format(shaper, offset);
            if (actual != expected)
            {
                failures.Add($"{group.Header}\n  text:     {Escape(text)}\n  expected: {expected}\n  actual:   {actual}");
                continue;
            }
            shaper.OrderClusters = true;
            shaper.Shape(typeface, full, offset, text.Length, group.Script, group.Direction, group.Language, features,
                group.BeginningOfText, group.EndOfText, group.PointSize, group.LanguageTag);
            var ordered = Format(shaper, offset);
            var falling = group.Direction == TextDirection.RightToLeft;
            if (InOrder(expected, falling) ? ordered != expected : !InOrder(ordered, falling) || WithoutClusters(ordered) != WithoutClusters(expected))
            {
                failures.Add($"{group.Header}\n  text:     {Escape(text)}\n  expected: {expected}\n  ordered:  {ordered}");
            }
        }
        Assert.True(checkedCount > 0, "The reference file holds no texts.");
        if (failures.Count > 0)
        {
            var groups = failures.GroupBy(f => f[..f.IndexOf('\n', StringComparison.Ordinal)]).Select(g => $"{g.Count(),5} {g.Key}");
            Assert.Fail($"{failures.Count} of {checkedCount} texts shape differently from HarfBuzz, by group:\n" + string.Join("\n", groups) +
                "\n\nThe first of them:\n\n" + string.Join("\n\n", failures.Take(40)));
        }
    }

    /// <summary>The shaped glyphs in the reference format, clusters relative to the text after the context before it.</summary>
    private static string Format(TextShaper shaper, int offset)
    {
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var builder = new StringBuilder();
        for (var i = 0; i < glyphs.Length; i++)
        {
            if (i > 0) builder.Append(' ');
            var flags = glyphs[i].Mask & GlyphFlags.UnsafeToBreak;
            builder.Append(CultureInfo.InvariantCulture, $"{glyphs[i].Codepoint},{glyphs[i].Cluster - offset},{positions[i].XAdvance},{positions[i].XOffset},{positions[i].YOffset},{flags}");
        }
        return builder.ToString();
    }

    private static int[] Clusters(string glyphs) =>
        [.. glyphs.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(g => int.Parse(g.Split(',')[1], CultureInfo.InvariantCulture))];

    /// <summary>Whether the glyphs' clusters rise (or fall) from first to last.</summary>
    private static bool InOrder(string glyphs, bool falling)
    {
        var clusters = Clusters(glyphs);
        for (var i = 1; i < clusters.Length; i++)
        {
            if (falling ? clusters[i] > clusters[i - 1] : clusters[i] < clusters[i - 1]) return false;
        }
        return true;
    }

    /// <summary>The glyphs in the reference format without their clusters and flags: ids and positions.</summary>
    private static string WithoutClusters(string glyphs) =>
        string.Join(' ', glyphs.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Split(',')).Select(f => $"{f[0]},{f[2]},{f[3]},{f[4]}"));

    private static IEnumerable<string> ReadLines(string path)
    {
        using var stream = path.EndsWith(".gz", StringComparison.Ordinal)
            ? (Stream)new GZipStream(File.OpenRead(path), CompressionMode.Decompress)
            : File.OpenRead(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>
    /// The sfnt <paramref name="font"/> without the tables <paramref name="drop"/> names, every other table's bytes
    /// unchanged: what <c>make_shaping_reference.py</c>'s <c>without_tables</c> writes for hb-shape.
    /// </summary>
    internal static byte[] WithoutTables(byte[] font, string[] drop)
    {
        static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var kept = new List<(uint Tag, uint Checksum, int Offset, int Length)>();
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (16 * i);
            var tag = U32(font, record);
            if (Array.IndexOf(drop, Encoding.Latin1.GetString(font, record, 4)) >= 0) continue;
            kept.Add((tag, U32(font, record + 4), (int)U32(font, record + 8), (int)U32(font, record + 12)));
        }
        var power = 1 << (BitOperations.Log2((uint)kept.Count));
        var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(header, U32(font, 0));
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)kept.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], (ushort)(power * 16));
        BinaryPrimitives.WriteUInt16BigEndian(header[8..], (ushort)BitOperations.Log2((uint)power));
        BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)((kept.Count - power) * 16));
        output.Write(header);
        var offset = 12 + (16 * kept.Count);
        Span<byte> entry = stackalloc byte[16];
        foreach (var (tag, checksum, _, length) in kept)
        {
            BinaryPrimitives.WriteUInt32BigEndian(entry, tag);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], checksum);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)length);
            output.Write(entry);
            offset += (length + 3) & ~3;
        }
        foreach (var (_, _, at, length) in kept)
        {
            output.Write(font, at, length);
            output.Write(new byte[(4 - (length % 4)) % 4]);
        }
        return output.ToArray();
    }

    private static FontVariation[] ParseVariations(string variations) => variations == "-"
        ? []
        : [.. variations.Split(',').Select(pair => pair.Split('=')).Select(kv => new FontVariation(kv[0], float.Parse(kv[1], CultureInfo.InvariantCulture)))];

    internal static string Unescape(string escaped)
    {
        if (escaped == "-") return "";
        var builder = new StringBuilder(escaped.Length);
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] != '\\')
            {
                builder.Append(escaped[i]);
            }
            else if (escaped[i + 1] == '\\')
            {
                builder.Append('\\');
                i++;
            }
            else
            {
                builder.Append((char)int.Parse(escaped.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 5;
            }
        }
        return builder.ToString();
    }

    private static string Escape(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text)
        {
            if (c is >= ' ' and < (char)0x7F) builder.Append(c);
            else builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
        }
        return builder.ToString();
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(path))!;

    /// <summary>The settings a group of texts is shaped with.</summary>
    private sealed class Group
    {
        public required string Header { get; init; }
        public required string Font { get; init; }
        public required Script Script { get; init; }
        public required TextDirection Direction { get; init; }
        public required OpenTypeLanguage Language { get; init; }
        /// <summary>
        /// The language as hb-shape's <c>--language</c> gives it to HarfBuzz, canonical: the BCP 47 tag, or for an
        /// OpenType tag (and for none, <c>dflt</c>) the private-use tag that names it.
        /// </summary>
        public required string? LanguageTag { get; init; }
        public required FeatureSetting[] Features { get; init; }
        public required string Variations { get; init; }
        public required bool BeginningOfText { get; init; }
        public required bool EndOfText { get; init; }
        public required string Before { get; init; }
        public required string After { get; init; }
        /// <summary>The tables removed from the font, in the order the header lists them.</summary>
        public required string[] Drop { get; init; }
        /// <summary>The size in points the text is set at (hb-shape's <c>--font-ptem</c>), or 0 when not set.</summary>
        public required float PointSize { get; init; }

        public static Group Parse(string header)
        {
            // "@ <font> key=value ...": the font path may hold spaces, the values don't.
            var keys = header.IndexOf(" script=", StringComparison.Ordinal);
            var font = header[2..keys];
            var values = header[(keys + 1)..].Split(' ').Select(pair => pair.Split('=', 2)).ToDictionary(kv => kv[0], kv => kv[1]);
            return new Group
            {
                Header = header,
                Font = font,
                Script = ScriptOf(values["script"]),
                Direction = values["direction"] == "rtl" ? TextDirection.RightToLeft : TextDirection.LeftToRight,
                Language = values["language"] switch
                {
                    "-" => OpenTypeLanguage.Default,
                    ['b', 'c', 'p', '4', '7', ':', .. var tag] => OpenTypeLanguage.FromBcp47(tag),
                    var tag => OpenTypeLanguage.FromTag(Tags.Make(tag.PadRight(4))),
                },
                LanguageTag = LanguageTags.Canonical(values["language"] switch
                {
                    ['b', 'c', 'p', '4', '7', ':', .. var tag] => tag,
                    var tag => "x-hbot" + (tag == "-" ? "dflt" : tag).PadRight(4),
                }),
                Features = ParseFeatures(values["features"]),
                Variations = values["variations"],
                BeginningOfText = values["bot"] == "1",
                EndOfText = values["eot"] == "1",
                Before = Unescape(values["before"]),
                After = Unescape(values["after"]),
                Drop = values.TryGetValue("drop", out var drop) ? drop.Split(',') : [],
                PointSize = values.TryGetValue("ptem", out var ptem) ? float.Parse(ptem, CultureInfo.InvariantCulture) : 0f,
            };
        }

        private static Script ScriptOf(string code)
        {
            foreach (var script in Enum.GetValues<Script>())
            {
                if (CharacterData.ScriptCode(script) == code) return script;
            }
            throw new FormatException($"Unknown script code {code}.");
        }

        private static FeatureSetting[] ParseFeatures(string features)
        {
            if (features == "-") return [];
            return [.. features.Split(',').Select(item =>
            {
                var at = item.IndexOf('@', StringComparison.Ordinal);
                var setting = at < 0 ? item : item[..at];
                var (tag, value) = (setting.Split('=')[0], int.Parse(setting.Split('=')[1], CultureInfo.InvariantCulture));
                if (at < 0) return new FeatureSetting(Tags.Make(tag), value);
                var range = item[(at + 1)..].Split(':');
                return new FeatureSetting(Tags.Make(tag), value, int.Parse(range[0], CultureInfo.InvariantCulture), int.Parse(range[1], CultureInfo.InvariantCulture));
            })];
        }
    }
}
