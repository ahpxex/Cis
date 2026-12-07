using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Measures a color glyph: the union of what its fills and images can touch, in font units. A fill covers its
/// whole clip, so it contributes the clip's bounds; clip outlines are measured by their control points, so the
/// result is conservative.
/// </summary>
/// <remarks>
/// A fill with no clip at all is unbounded, which COLR forbids; it contributes nothing rather than an infinite
/// rectangle. Not thread-safe: use an instance per thread, or per measurement.
/// </remarks>
public sealed class ColorGlyphBounds : IColorGlyphSink
{
    private readonly List<Matrix3x2> _transforms = new();

    /// <summary>The bounds of each open clip in glyph space; null for no clip.</summary>
    private readonly List<Rect?> _clips = new();
    private readonly PointBounds _outline = new();

    private IGlyphTypeface? _face;
    private Rect _result;

    /// <summary>
    /// The bounds of <paramref name="face"/>'s color glyph drawn at <paramref name="pixelsPerEm"/>, or
    /// <see cref="Rect.Empty"/> when it draws nothing.
    /// </summary>
    public Rect Measure(IGlyphTypeface face, ushort glyphId, float pixelsPerEm)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
        _transforms.Clear();
        _transforms.Add(Matrix3x2.Identity);
        _clips.Clear();
        _clips.Add(null);
        _result = Rect.Empty;
        try
        {
            face.TryGetColorGlyph(glyphId, pixelsPerEm, this);
        }
        finally
        {
            _face = null;
        }
        return _result;
    }

    public void PushTransform(Matrix3x2 transform) => _transforms.Add(transform * _transforms[^1]);

    public void PopTransform()
    {
        if (_transforms.Count > 1) _transforms.RemoveAt(_transforms.Count - 1);
    }

    public void PushClipGlyph(ushort glyphId)
    {
        _outline.Begin(_transforms[^1]);
        _face?.TryGetGlyphOutline(glyphId, _outline);
        PushClip(_outline.Bounds);
    }

    public void PushClipRect(Rect rect) => PushClip(rect.IsEmpty ? Rect.Empty : rect.TransformBounds(_transforms[^1]));

    public void PopClip()
    {
        if (_clips.Count > 1) _clips.RemoveAt(_clips.Count - 1);
    }

    public void PushLayer()
    {
    }

    public void PopLayer(CompositeMode mode)
    {
    }

    public void FillSolid(GlyphColor color) => Fill();

    public void FillLinearGradient(Point p0, Point p1, Point p2, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fill();

    public void FillRadialGradient(Point c0, float r0, Point c1, float r1, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fill();

    public void FillSweepGradient(Point center, float startAngle, float endAngle, ReadOnlySpan<GradientStop> stops, GradientExtend extend) => Fill();

    public void DrawImage(Bitmap image, Rect destination)
    {
        if (destination.IsEmpty) return;
        var drawn = destination.TransformBounds(_transforms[^1]);
        if (_clips[^1] is { } clip) drawn = drawn.Intersect(clip);
        Add(drawn);
    }

    private void PushClip(Rect bounds) => _clips.Add(_clips[^1] is { } outer ? outer.Intersect(bounds) : bounds);

    private void Fill()
    {
        if (_clips[^1] is { } clip) Add(clip);
    }

    private void Add(Rect r)
    {
        if (r.IsEmpty) return;
        _result = _result.IsEmpty ? r : _result.Union(r);
    }

    /// <summary>The bounds of an outline's transformed points, control points included.</summary>
    private sealed class PointBounds : IPathSink
    {
        private Matrix3x2 _transform;
        private float _left, _top, _right, _bottom;

        public Rect Bounds => _right >= _left ? Rect.FromLTRB(_left, _top, _right, _bottom) : Rect.Empty;

        public void Begin(Matrix3x2 transform)
        {
            _transform = transform;
            (_left, _top, _right, _bottom) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        }

        public void MoveTo(Point p) => Add(p);

        public void LineTo(Point p) => Add(p);

        public void QuadTo(Point control, Point end)
        {
            Add(control);
            Add(end);
        }

        public void CubicTo(Point control1, Point control2, Point end)
        {
            Add(control1);
            Add(control2);
            Add(end);
        }

        public void Close()
        {
        }

        private void Add(Point p)
        {
            var t = p.Transform(_transform);
            _left = MathF.Min(_left, t.X);
            _top = MathF.Min(_top, t.Y);
            _right = MathF.Max(_right, t.X);
            _bottom = MathF.Max(_bottom, t.Y);
        }
    }
}
