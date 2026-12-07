using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Checks every glyph of the test fonts against fontTools: the character map, advances, bounds and outlines, at the
/// default instance and at several variation instances. The data comes from <c>Reference/make_reference.py</c>.
/// </summary>
public sealed class ReferenceTests
{
    /// <summary>
    /// How far a coordinate may stray from fontTools, in font units: float rounding over a glyph's accumulated deltas
    /// stays far below it, while any decoding mistake moves points by whole units.
    /// </summary>
    private const float Tolerance = 0.01f;

    public static string Directory { get; } = System.IO.Path.Combine(SourceDirectory(), "Reference");

    public static TheoryData<string> Files { get; } = new(System.IO.Directory.GetFiles(Directory, "*.txt.gz").Select(System.IO.Path.GetFileName).Order()!);

    public static TheoryData<string> PhantomFiles { get; } = new(System.IO.Directory.GetFiles(Directory, "*.no-hvar.txt").Select(System.IO.Path.GetFileName).Order()!);

    [Theory]
    [MemberData(nameof(Files))]
    public void Glyphs_match_fontTools(string file)
    {
        var (face, variations) = Open(file, removeHvar: false);
        var typeface = new Typeface(face, variations);
        var reference = Reference.Read(System.IO.Path.Combine(Directory, file));
        var failures = new List<string>();
        CheckFace(face, typeface, reference, failures);
        if (!typeface.IsVariationInstance) Assert.Equal(typeface.Metrics, face.Metrics);

        foreach (var (codePoint, glyph) in reference.Cmap)
        {
            face.TryGetGlyph(codePoint, out var actual);
            if (actual != glyph) failures.Add($"U+{codePoint:X4} maps to {actual}, expected {glyph}");
        }
        Assert.Equal(reference.Glyphs.Count, face.GlyphCount);

        foreach (var expected in reference.Glyphs)
        {
            var id = (ushort)expected.Id;
            var advance = typeface.GetAdvanceWidth(id);
            if (MathF.Abs(advance - expected.Advance) > Tolerance) failures.Add($"glyph {id}: advance {advance}, expected {expected.Advance}");
            // The face's own advances are the default instance's.
            if (!typeface.IsVariationInstance && face.GetAdvanceWidth(id) != advance) failures.Add($"glyph {id}: face advance {face.GetAdvanceWidth(id)}, typeface {advance}");

            var bounds = typeface.GetGlyphBounds(id);
            if (!SameBounds(bounds, expected.Bounds)) failures.Add($"glyph {id}: bounds {bounds}, expected {expected.Bounds}");

            var recorder = new OutlineRecorder();
            var drawn = typeface.TryGetGlyphOutline(id, recorder);
            var actualOutline = recorder.Commands;
            if (drawn != expected.Outline.Count > 0) failures.Add($"glyph {id}: TryGetGlyphOutline returned {drawn}");
            if (!SameOutline(actualOutline, expected.Outline))
            {
                failures.Add($"glyph {id}: outline\n  actual   {OutlineRecorder.Format(actualOutline)}\n  expected {OutlineRecorder.Format(expected.Outline)}");
            }
            if (failures.Count >= 8) break;
        }

        Assert.True(failures.Count == 0, $"{file}:\n{string.Join("\n", failures)}");
    }

    [Theory]
    [MemberData(nameof(PhantomFiles))]
    public void Advances_without_HVAR_come_from_phantom_points(string file)
    {
        var (face, variations) = Open(file, removeHvar: true);
        Assert.Null(face.Hvar);
        var typeface = new Typeface(face, variations);
        var failures = new List<string>();
        foreach (var line in File.ReadLines(System.IO.Path.Combine(Directory, file)))
        {
            if (line.StartsWith('#')) continue;
            var parts = line.Split(' ');
            var id = ushort.Parse(parts[0], CultureInfo.InvariantCulture);
            var expected = float.Parse(parts[1], CultureInfo.InvariantCulture);
            // fontTools rounds phantom-point advances to integers.
            var actual = typeface.GetAdvanceWidth(id);
            if (MathF.Abs(MathF.Round(actual) - expected) > 0 || MathF.Abs(actual - expected) > 0.5f) failures.Add($"glyph {id}: advance {actual}, expected {expected}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>Checks names, style, axes and metrics against the header fontTools wrote.</summary>
    private static void CheckFace(FontFace face, Typeface typeface, Reference reference, List<string> failures)
    {
        var header = reference.Header;
        string Value(string key) => header.Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..];
        float[] Numbers(string key) => [.. Value(key).Split(' ').Select(F)];
        void Expect<T>(string what, T actual, T expected)
        {
            if (!EqualityComparer<T>.Default.Equals(actual, expected)) failures.Add($"{what} is {actual}, expected {expected}");
        }

        Expect("family", face.FamilyName, Value("name family"));
        Expect("subfamily", face.SubfamilyName, Value("name subfamily"));
        Expect("full name", face.FullName, Value("name full"));
        Expect("PostScript name", face.PostScriptName, Value("name postscript"));
        var style = Value("style").Split(' ').Select(p => p.Split('=')).ToDictionary(p => p[0], p => int.Parse(p[1], CultureInfo.InvariantCulture));
        Expect("weight", face.Weight, style["weight"]);
        Expect("width", face.Width, style["width"]);
        Expect("units per em", face.UnitsPerEm, style["upem"]);
        var selection = style["selection"];
        Expect("style", face.Style, (selection & 0x200) != 0 ? FontStyle.Oblique : (selection & 1) != 0 ? FontStyle.Italic : FontStyle.Normal);

        var axes = header.Where(l => l.StartsWith("axis ", StringComparison.Ordinal)).Select(l => l.Split(' ', 7)).ToList();
        Expect("axis count", face.Axes.Count, axes.Count);
        foreach (var (axis, record) in face.Axes.Zip(axes))
        {
            Expect("axis", axis, new VariationAxis(record[1], record[6], F(record[2]), F(record[3]), F(record[4]), record[5] == "1"));
        }

        // The metrics policy: OS/2 typographic line metrics when the font asks for them (or hhea has none), else
        // hhea; then the MVAR deltas at the instance. Values the font leaves out (zero) are derived as FontMetrics
        // documents: heights from the "x" and "H" glyphs, decorations from the em and the x-height.
        var mvar = header.Where(l => l.StartsWith("mvar ", StringComparison.Ordinal)).Select(l => l.Split(' ')).ToDictionary(p => p[1], p => F(p[2]));
        float Delta(string tag) => mvar.GetValueOrDefault(tag);
        var hhea = Numbers("hhea");
        var typo = Numbers("typo");
        var line = (selection & 0x80) != 0 || (hhea[0] == 0 && hhea[1] == 0) ? typo : hhea;
        var heights = Value("heights").Split(' ').Select(p => F(p.Split('=')[1])).ToArray();
        var underline = Numbers("underline");
        var strikeout = Numbers("strikeout");
        float em = face.UnitsPerEm;
        float Top(char c, float fallback)
        {
            var glyph = reference.Cmap.FirstOrDefault(m => m.CodePoint == c).Glyph;
            return glyph != 0 && reference.Glyphs[glyph].Bounds is { Bottom: > 0 } b ? b.Bottom : fallback;
        }
        var xHeight = heights[0] > 0 ? heights[0] + Delta("xhgt") : Top('x', em / 2);
        var capHeight = heights[1] > 0 ? heights[1] + Delta("cpht") : Top('H', em * 0.7f);
        var (underlinePosition, underlineThickness) = underline[1] > 0 ? (underline[0] + Delta("undo"), underline[1] + Delta("unds")) : (-em / 10, em / 20);
        var (strikeoutPosition, strikeoutThickness) = strikeout[1] > 0
            ? (strikeout[0] + Delta("stro"), strikeout[1] + Delta("strs"))
            : ((xHeight + underlineThickness) / 2, underlineThickness);
        var expected = new FontMetrics(
            face.UnitsPerEm,
            line[0] + Delta("hasc"),
            -line[1] - Delta("hdsc"),
            line[2] + Delta("hlgp"),
            capHeight,
            xHeight,
            underlinePosition,
            underlineThickness,
            strikeoutPosition,
            strikeoutThickness);
        var m = typeface.Metrics;
        float[] actualValues = [m.Ascent, m.Descent, m.LineGap, m.CapHeight, m.XHeight, m.UnderlinePosition, m.UnderlineThickness, m.StrikeoutPosition, m.StrikeoutThickness];
        float[] expectedValues = [expected.Ascent, expected.Descent, expected.LineGap, expected.CapHeight, expected.XHeight, expected.UnderlinePosition, expected.UnderlineThickness, expected.StrikeoutPosition, expected.StrikeoutThickness];
        if (actualValues.Zip(expectedValues).Any(p => MathF.Abs(p.First - p.Second) > Tolerance)) failures.Add($"metrics are {m}, expected {expected}");
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Opens the font a reference file describes, at the location its name gives.</summary>
    internal static (FontFace Face, FontVariation[] Variations) Open(string file, bool removeHvar)
    {
        // "<font>@<location>" and then the kind of data: .txt.gz, .no-hvar.txt or .colr.txt. Locations hold decimal
        // numbers, so the location ends at the first dot that is not between two digits.
        var at = file.IndexOf('@', StringComparison.Ordinal);
        var end = at + 1;
        while (file[end] != '.' || (char.IsAsciiDigit(file[end - 1]) && char.IsAsciiDigit(file[end + 1]))) end++;
        var fontBase = file[..at];
        var location = file[(at + 1)..end];
        var path = new[] { TestFonts.Directory, SyntheticTests.Directory }
            .SelectMany(d => System.IO.Directory.GetFiles(d, fontBase + ".*"))
            .Single(p => p.EndsWith(".ttf", StringComparison.Ordinal) || p.EndsWith(".otf", StringComparison.Ordinal));
        var data = File.ReadAllBytes(path);
        if (removeHvar) RenameTable(data, "HVAR", "XVAR");
        var face = FontFile.Load(data).Faces[0];
        var variations = location == "default"
            ? []
            : location.Split(',').Select(pair => pair.Split('=')).Select(kv => new FontVariation(kv[0], float.Parse(kv[1], CultureInfo.InvariantCulture))).ToArray();
        return (face, variations);
    }

    /// <summary>Renames a table in the directory, so readers no longer find it under its tag.</summary>
    internal static void RenameTable(byte[] font, string from, string to)
    {
        var count = (font[4] << 8) | font[5];
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (16 * i);
            if (Encoding.ASCII.GetString(font, record, 4) != from) continue;
            Encoding.ASCII.GetBytes(to).CopyTo(font, record);
            return;
        }
        throw new InvalidOperationException($"The font has no {from} table.");
    }

    private static bool SameBounds(Rect actual, Rect? expected)
    {
        if (expected is not { } e) return actual.IsEmpty;
        return MathF.Abs(actual.Left - e.Left) <= Tolerance && MathF.Abs(actual.Top - e.Top) <= Tolerance
            && MathF.Abs(actual.Right - e.Right) <= Tolerance && MathF.Abs(actual.Bottom - e.Bottom) <= Tolerance;
    }

    private static bool SameOutline(List<OutlineRecorder.Command> actual, List<OutlineRecorder.Command> expected)
    {
        if (actual.Count != expected.Count) return false;
        for (var i = 0; i < actual.Count; i++)
        {
            var (a, e) = (actual[i], expected[i]);
            if (a.Verb != e.Verb || a.Values.Length != e.Values.Length) return false;
            for (var v = 0; v < a.Values.Length; v++)
            {
                if (MathF.Abs(a.Values[v] - e.Values[v]) > Tolerance) return false;
            }
        }
        return true;
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;

    private sealed record ReferenceGlyph(int Id, float Advance, Rect? Bounds, List<OutlineRecorder.Command> Outline);

    private sealed record Reference(List<string> Header, List<(int CodePoint, ushort Glyph)> Cmap, List<ReferenceGlyph> Glyphs)
    {
        public static Reference Read(string path)
        {
            using var stream = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var header = new List<string>();
            var cmap = new List<(int, ushort)>();
            var glyphs = new List<ReferenceGlyph>();
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith('#')) continue;
                if (cmap.Count == 0 && !line.StartsWith("cmap ", StringComparison.Ordinal) && !char.IsAsciiDigit(line[0]))
                {
                    header.Add(line);
                    continue;
                }
                if (line.StartsWith("cmap ", StringComparison.Ordinal))
                {
                    var count = int.Parse(line[5..], CultureInfo.InvariantCulture);
                    for (var i = 0; i < count; i++)
                    {
                        var parts = reader.ReadLine()!.Split(' ');
                        cmap.Add((int.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture), ushort.Parse(parts[1], CultureInfo.InvariantCulture)));
                    }
                    continue;
                }
                if (line.StartsWith("glyphs ", StringComparison.Ordinal)) continue;
                var bar = line.IndexOf('|', StringComparison.Ordinal);
                var head = line[..bar].Trim().Split(' ');
                Rect? bounds = head[2] == "empty"
                    ? null
                    : Rect.FromLTRB(F(head[2]), F(head[3]), F(head[4]), F(head[5]));
                glyphs.Add(new ReferenceGlyph(int.Parse(head[0], CultureInfo.InvariantCulture), F(head[1]), bounds, OutlineRecorder.Parse(line[(bar + 1)..])));
            }
            return new Reference(header, cmap, glyphs);
        }
    }
}

/// <summary>Records an outline as commands, in the form the reference data uses.</summary>
internal sealed class OutlineRecorder : IPathSink
{
    private Point _start;

    public readonly record struct Command(char Verb, float[] Values);

    public List<Command> Commands { get; } = new();

    public void MoveTo(Point p)
    {
        _start = p;
        Commands.Add(new('M', [p.X, p.Y]));
    }

    public void LineTo(Point p) => Commands.Add(new('L', [p.X, p.Y]));

    public void QuadTo(Point control, Point end) => Commands.Add(new('Q', [control.X, control.Y, end.X, end.Y]));

    public void CubicTo(Point control1, Point control2, Point end) => Commands.Add(new('C', [control1.X, control1.Y, control2.X, control2.Y, end.X, end.Y]));

    public void Close()
    {
        // A final line back to the start is implied by closing; drop it, as the reference data does.
        if (Commands.Count > 0 && Commands[^1] is { Verb: 'L' } last && last.Values[0] == _start.X && last.Values[1] == _start.Y) Commands.RemoveAt(Commands.Count - 1);
        Commands.Add(new('Z', []));
    }

    public static List<Command> Parse(string text)
    {
        var commands = new List<Command>();
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length;)
        {
            var verb = tokens[i++][0];
            var count = verb switch { 'M' or 'L' => 2, 'Q' => 4, 'C' => 6, _ => 0 };
            var values = new float[count];
            for (var v = 0; v < count; v++) values[v] = float.Parse(tokens[i++], CultureInfo.InvariantCulture);
            commands.Add(new(verb, values));
        }
        return commands;
    }

    /// <summary>The glyph's whole outline as text (empty when it draws nothing).</summary>
    public static string Of(Typeface typeface, ushort glyph)
    {
        var recorder = new OutlineRecorder();
        typeface.TryGetGlyphOutline(glyph, recorder);
        return Text(recorder.Commands);
    }

    /// <summary>The outline as text for a failure message, cut short if long.</summary>
    public static string Format(List<Command> commands)
    {
        var text = Text(commands);
        return text.Length > 400 ? text[..400] + "…" : text;
    }

    private static string Text(List<Command> commands) =>
        string.Join(" ", commands.Select(c => c.Verb + string.Concat(c.Values.Select(v => " " + v.ToString("0.####", CultureInfo.InvariantCulture)))));
}
