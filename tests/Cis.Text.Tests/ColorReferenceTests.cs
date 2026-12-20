using System.Globalization;
using System.Numerics;
using Cis.Graphics;

namespace Cis.Text.Tests;

/// <summary>
/// Checks the paint every color glyph emits against the paint graph fontTools decodes from the same <c>COLR</c>,
/// and its bounds against ones measured from that paint, at the default instance and at variation instances. The
/// data comes from <c>Reference/make_reference.py</c>.
/// </summary>
public sealed class ColorReferenceTests
{
    /// <summary>
    /// The reference prints numbers to four decimals; variation deltas and angles add float rounding on top. Any
    /// decoding mistake moves a coordinate by whole units, a color channel by at least 1/255, or a stop by 1/16384.
    /// </summary>
    private const double AbsoluteTolerance = 2e-3;
    private const double RelativeTolerance = 1e-5;

    public static TheoryData<string> Files { get; } = new(System.IO.Directory.GetFiles(ReferenceTests.Directory, "*.colr.txt").Select(System.IO.Path.GetFileName).Order()!);

    [Theory]
    [MemberData(nameof(Files))]
    public void Paint_matches_fontTools(string file)
    {
        var (face, variations) = ReferenceTests.Open(file, removeHvar: false);
        var typeface = new Typeface(face, variations);
        var expected = Read(System.IO.Path.Combine(ReferenceTests.Directory, file));
        Assert.NotEmpty(expected);
        var failures = new List<string>();

        for (var id = 0; id < face.GlyphCount; id++)
        {
            var glyph = (ushort)id;
            var isColor = expected.TryGetValue(glyph, out var reference);
            if (typeface.IsColorGlyph(glyph) != isColor) failures.Add($"glyph {glyph}: IsColorGlyph is {!isColor}");
            var recorder = new PaintRecorder();
            if (typeface.TryGetColorGlyph(glyph, 64, recorder) != isColor)
            {
                failures.Add($"glyph {glyph}: TryGetColorGlyph returned {!isColor}");
                continue;
            }
            if (!isColor) continue;
            var bounds = typeface.GetGlyphBounds(glyph);
            var boundsText = bounds.IsEmpty ? "empty" : string.Join(' ', PaintRecorder.Number(bounds.Left), PaintRecorder.Number(bounds.Top), PaintRecorder.Number(bounds.Right), PaintRecorder.Number(bounds.Bottom));
            if (!Same(boundsText, reference.Bounds)) failures.Add($"glyph {glyph}: bounds {boundsText}, expected {reference.Bounds}");
            var actual = recorder.Lines;
            var lines = reference.Lines;
            var count = Math.Max(actual.Count, lines.Count);
            for (var i = 0; i < count; i++)
            {
                var a = i < actual.Count ? actual[i] : "<end>";
                var e = i < lines.Count ? lines[i] : "<end>";
                if (Same(a, e)) continue;
                failures.Add($"glyph {glyph}, line {i + 1}:\n  actual   {a}\n  expected {e}");
                break;
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count} mismatches:\n" + string.Join("\n", failures.Take(20)));
    }

    /// <summary>Whether two lines have the same words, numbers within tolerance.</summary>
    internal static bool Same(string actual, string expected)
    {
        var a = actual.Split(' ');
        var e = expected.Split(' ');
        if (a.Length != e.Length) return false;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] == e[i]) continue;
            if (!double.TryParse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(e[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || Math.Abs(x - y) > AbsoluteTolerance + (RelativeTolerance * Math.Abs(y)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Reads "glyph &lt;id&gt; &lt;line count&gt; &lt;bounds&gt;" headers, each followed by that many lines of paint;
    /// the bounds are "xMin yMin xMax yMax", or "empty".
    /// </summary>
    private static Dictionary<ushort, (string Bounds, List<string> Lines)> Read(string path)
    {
        var glyphs = new Dictionary<ushort, (string, List<string>)>();
        var lines = File.ReadAllLines(path);
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i++];
            if (line.Length == 0 || line[0] == '#') continue;
            var head = line.Split(' ');
            Assert.Equal("glyph", head[0]);
            var count = int.Parse(head[2], CultureInfo.InvariantCulture);
            glyphs.Add(ushort.Parse(head[1], CultureInfo.InvariantCulture), (string.Join(' ', head[3..]), lines[i..(i + count)].ToList()));
            i += count;
        }
        return glyphs;
    }
}

/// <summary>Writes paint calls in the line format of <c>make_reference.py</c>'s <c>ColrWriter</c>.</summary>
internal sealed class PaintRecorder : IColorGlyphSink
{
    public List<string> Lines { get; } = new();

    public void PushTransform(Matrix3x2 transform) =>
        Emit("transform", N(transform.M11), N(transform.M12), N(transform.M21), N(transform.M22), N(transform.M31), N(transform.M32));

    public void PopTransform() => Lines.Add("pop-transform");

    public void PushClipGlyph(ushort glyphId) => Emit("clip-glyph", glyphId.ToString(CultureInfo.InvariantCulture));

    public void PushClipRect(Rect rect) => Emit("clip-rect", N(rect.Left), N(rect.Top), N(rect.Right), N(rect.Bottom));

    public void PopClip() => Lines.Add("pop-clip");

    public void PushLayer() => Lines.Add("layer");

    public void PopLayer(CompositeMode mode) => Emit("pop-layer", ((int)mode).ToString(CultureInfo.InvariantCulture));

    public void FillSolid(GlyphColor color) => Emit("solid", Color(color));

    public void FillLinearGradient(Point p0, Point p1, Point p2, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        Emit("linear", N(p0.X), N(p0.Y), N(p1.X), N(p1.Y), N(p2.X), N(p2.Y), Extend(extend), Count(stops));
        Stops(stops);
    }

    public void FillRadialGradient(Point c0, float r0, Point c1, float r1, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        Emit("radial", N(c0.X), N(c0.Y), N(r0), N(c1.X), N(c1.Y), N(r1), Extend(extend), Count(stops));
        Stops(stops);
    }

    public void FillSweepGradient(Point center, float startAngle, float endAngle, ReadOnlySpan<GradientStop> stops, GradientExtend extend)
    {
        Emit("sweep", N(center.X), N(center.Y), N(startAngle), N(endAngle), Extend(extend), Count(stops));
        Stops(stops);
    }

    public void DrawImage(Bitmap image, Rect destination) =>
        Emit("image", image.Width.ToString(CultureInfo.InvariantCulture), image.Height.ToString(CultureInfo.InvariantCulture), N(destination.Left), N(destination.Top), N(destination.Right), N(destination.Bottom));

    private void Stops(ReadOnlySpan<GradientStop> stops)
    {
        foreach (var stop in stops) Emit("stop", N(stop.Offset), Color(stop.Color));
    }

    private void Emit(params string[] parts) => Lines.Add(string.Join(' ', parts));

    private static string Color(GlyphColor color)
    {
        if (color.IsForeground) return "fg " + N(color.Color.A);
        var c = color.Color;
        return string.Join(' ', Byte(c.R), Byte(c.G), Byte(c.B), N(c.A));
    }

    private static string Byte(float channel) => ((int)MathF.Round(channel * 255)).ToString(CultureInfo.InvariantCulture);

    private static string Extend(GradientExtend extend) => ((int)extend).ToString(CultureInfo.InvariantCulture);

    private static string Count(ReadOnlySpan<GradientStop> stops) => stops.Length.ToString(CultureInfo.InvariantCulture);

    /// <summary>A number as <c>make_reference.py</c> prints one: at most four decimals, no trailing zeros.</summary>
    public static string Number(float value) => N(value);

    private static string N(float value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
