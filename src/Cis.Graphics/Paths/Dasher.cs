namespace Cis.Graphics;

/// <summary>Cuts a path into dashes, each a piece of its own; curves stay curves, so the result scales as the path does.</summary>
internal static class Dasher
{
    /// <summary>More dashes than this aren't cut: they would be too small to see apart, and the path may come from anywhere.</summary>
    private const int MaxDashes = 100_000;

    /// <summary>How many steps a curve's length is measured in.</summary>
    private const int Steps = 32;

    /// <summary>A line (two points) or a curve (three or four).</summary>
    private readonly record struct Segment(Point P0, Point P1, Point P2, Point P3, int Count, float Length);

    public static Path Dash(Path path, ReadOnlySpan<float> pattern, float offset)
    {
        float sum = 0;
        foreach (var length in pattern)
        {
            if (!(length >= 0)) throw new ArgumentOutOfRangeException(nameof(pattern), "Dashes and gaps aren't negative.");
            sum += length;
        }
        if (!(sum > 0) || !float.IsFinite(sum) || !float.IsFinite(offset)) return path;
        // A pattern of an odd number goes round twice, what was a dash being a gap the second time.
        var lengths = new float[pattern.Length % 2 == 0 ? pattern.Length : 2 * pattern.Length];
        pattern.CopyTo(lengths);
        if (pattern.Length % 2 != 0)
        {
            pattern.CopyTo(lengths.AsSpan(pattern.Length));
            sum *= 2;
        }

        var contours = Read(path);
        double total = 0;
        foreach (var (segments, _) in contours)
        {
            foreach (var segment in segments) total += segment.Length;
        }
        if (!(total / sum * lengths.Length <= MaxDashes)) return path;

        // Where the pattern is at the start of every contour.
        var into = offset % sum;
        if (into < 0) into += sum;
        var first = 0;
        while (into > 0 && into >= lengths[first])
        {
            into -= lengths[first];
            first = (first + 1) % lengths.Length;
        }

        var builder = new PathBuilder().SetFillRule(path.FillRule);
        foreach (var (segments, isClosed) in contours) Cut(builder, segments, isClosed, lengths, first, Math.Max(0, into));
        return builder.Build();
    }

    /// <summary>The length of all of a path's contours.</summary>
    public static float Length(Path path)
    {
        double total = 0;
        foreach (var (segments, _) in Read(path))
        {
            foreach (var segment in segments) total += segment.Length;
        }
        return (float)total;
    }

    private static void Cut(PathBuilder builder, List<Segment> segments, bool isClosed, float[] lengths, int first, float into)
    {
        var index = first;
        var left = lengths[index] - into;
        var isDash = index % 2 == 0;
        // A closed contour that starts and ends in a dash has one dash there: the first is put off, to follow the last.
        var startsInDash = isClosed && isDash;
        var opening = startsInDash ? new PathBuilder() : null;
        var target = opening ?? builder;
        var isDrawing = false;
        foreach (var segment in segments)
        {
            float at = 0;
            while (true)
            {
                var step = Math.Min(left, segment.Length - at);
                if (isDash)
                {
                    if (!isDrawing) target.MoveTo(PointAt(segment, at));
                    isDrawing = true;
                    Add(target, segment, at, at + step);
                }
                at += step;
                left -= step;
                if (left > 0) break;
                if (isDash)
                {
                    target = builder;
                    isDrawing = false;
                }
                index = (index + 1) % lengths.Length;
                left = lengths[index];
                isDash = !isDash;
                // The next dash starts with the next segment.
                if (at >= segment.Length) break;
            }
        }
        if (opening is null) return;
        var start = opening.Build();
        if (target == opening && isDrawing)
        {
            // One dash went all the way round.
            builder.AddPath(start).Close();
            return;
        }
        if (isDrawing) start.Replay(new Continuation(builder));
        else builder.AddPath(start);
    }

    /// <summary>Adds a path to where another ended.</summary>
    private sealed class Continuation(PathBuilder builder) : IPathSink
    {
        public void MoveTo(Point p)
        {
        }

        public void LineTo(Point p) => builder.LineTo(p);

        public void QuadTo(Point control, Point end) => builder.QuadTo(control, end);

        public void CubicTo(Point control1, Point control2, Point end) => builder.CubicTo(control1, control2, end);

        public void Close() => builder.Close();
    }

    private static void Add(PathBuilder builder, in Segment segment, float from, float to)
    {
        if (segment.Count == 2)
        {
            builder.LineTo(PointAt(segment, to));
            return;
        }
        float t0 = ParameterAt(segment, from), t1 = ParameterAt(segment, to);
        if (segment.Count == 3)
        {
            // The piece of a curve from one parameter to another, by blossoming.
            builder.QuadTo(Blossom(segment, t0, t1), Blossom(segment, t1, t1));
            return;
        }
        builder.CubicTo(Blossom(segment, t0, t0, t1), Blossom(segment, t0, t1, t1), Blossom(segment, t1, t1, t1));
    }

    private static Point Mix(Point a, Point b, float t) => a + ((b - a) * t);

    private static Point Blossom(in Segment s, float u, float v) => Mix(Mix(s.P0, s.P1, u), Mix(s.P1, s.P2, u), v);

    private static Point Blossom(in Segment s, float u, float v, float w)
    {
        Point a = Mix(s.P0, s.P1, u), b = Mix(s.P1, s.P2, u), c = Mix(s.P2, s.P3, u);
        return Mix(Mix(a, b, v), Mix(b, c, v), w);
    }

    private static Point PointAt(in Segment segment, float length) => segment.Count == 2
        ? Mix(segment.P0, segment.P1, segment.Length > 0 ? Math.Clamp(length / segment.Length, 0, 1) : 0)
        : At(segment, ParameterAt(segment, length));

    private static Point At(in Segment segment, float t) => segment.Count == 3
        ? Flattener.EvaluateQuad(segment.P0, segment.P1, segment.P2, t)
        : Flattener.EvaluateCubic(segment.P0, segment.P1, segment.P2, segment.P3, t);

    /// <summary>The parameter a curve reaches a length at.</summary>
    private static float ParameterAt(in Segment segment, float length)
    {
        if (length <= 0) return 0;
        if (length >= segment.Length) return 1;
        float walked = 0;
        var previous = segment.P0;
        for (var i = 1; i <= Steps; i++)
        {
            var next = At(segment, i / (float)Steps);
            var step = (next - previous).Length;
            if (walked + step >= length) return (i - 1 + (step > 0 ? (length - walked) / step : 0)) / Steps;
            walked += step;
            previous = next;
        }
        return 1;
    }

    private static List<(List<Segment> Segments, bool IsClosed)> Read(Path path)
    {
        var contours = new List<(List<Segment> Segments, bool IsClosed)>();
        List<Segment>? open = null;
        Point start = default, current = default;
        var points = path.Points;
        var at = 0;
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    End(isClosed: false);
                    start = current = points[at++];
                    break;
                case PathVerb.LineTo:
                    Line(points[at]);
                    at++;
                    break;
                case PathVerb.QuadTo:
                    Curve(points[at], points[at + 1], default, 3);
                    at += 2;
                    break;
                case PathVerb.CubicTo:
                    Curve(points[at], points[at + 1], points[at + 2], 4);
                    at += 3;
                    break;
                default:
                    if (current != start) Line(start);
                    End(isClosed: true);
                    current = start;
                    break;
            }
        }
        End(isClosed: false);
        return contours;

        void Line(Point end)
        {
            (open ??= []).Add(new Segment(current, end, default, default, 2, (end - current).Length));
            current = end;
        }

        void Curve(Point p1, Point p2, Point p3, int count)
        {
            var segment = new Segment(current, p1, p2, p3, count, 0);
            float length = 0;
            var previous = current;
            for (var i = 1; i <= Steps; i++)
            {
                var next = At(segment, i / (float)Steps);
                length += (next - previous).Length;
                previous = next;
            }
            (open ??= []).Add(segment with { Length = length });
            current = count == 3 ? p2 : p3;
        }

        void End(bool isClosed)
        {
            if (open is not null) contours.Add((open, isClosed));
            open = null;
        }
    }
}
