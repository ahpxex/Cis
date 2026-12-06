using System.Numerics;

namespace Cis;

/// <summary>An axis-aligned rectangle defined by its top-left corner and size, in logical units (y grows downward).</summary>
public readonly record struct Rect(float X, float Y, float Width, float Height)
{
    public static readonly Rect Empty = new(0, 0, 0, 0);

    /// <summary>A rectangle that contains every finite point; used as "no clip".</summary>
    public static readonly Rect Infinite = new(-1e9f, -1e9f, 2e9f, 2e9f);

    public Rect(Point position, Size size) : this(position.X, position.Y, size.Width, size.Height) { }

    public static Rect FromLTRB(float left, float top, float right, float bottom) => new(left, top, right - left, bottom - top);

    public static Rect FromPoints(Point a, Point b) =>
        FromLTRB(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));

    public float Left => X;
    public float Top => Y;
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Point Position => new(X, Y);
    public Size Size => new(Width, Height);
    public Point TopLeft => new(X, Y);
    public Point TopRight => new(Right, Y);
    public Point BottomLeft => new(X, Bottom);
    public Point BottomRight => new(Right, Bottom);
    public Point Center => new(X + Width * 0.5f, Y + Height * 0.5f);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(Point p) => p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom;
    public bool Contains(Rect r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;
    public bool Intersects(Rect r) => r.X < Right && X < r.Right && r.Y < Bottom && Y < r.Bottom;

    public Rect Intersect(Rect r)
    {
        float l = MathF.Max(X, r.X), t = MathF.Max(Y, r.Y);
        float rr = MathF.Min(Right, r.Right), b = MathF.Min(Bottom, r.Bottom);
        return rr <= l || b <= t ? new Rect(l, t, 0, 0) : FromLTRB(l, t, rr, b);
    }

    public Rect Union(Rect r)
    {
        if (IsEmpty) return r;
        if (r.IsEmpty) return this;
        return FromLTRB(MathF.Min(X, r.X), MathF.Min(Y, r.Y), MathF.Max(Right, r.Right), MathF.Max(Bottom, r.Bottom));
    }

    public Rect Offset(float dx, float dy) => new(X + dx, Y + dy, Width, Height);
    public Rect Offset(Point d) => new(X + d.X, Y + d.Y, Width, Height);
    public Rect Inflate(float d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);
    public Rect Inflate(float dx, float dy) => new(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);

    public Rect Deflate(Thickness t) =>
        new(X + t.Left, Y + t.Top, MathF.Max(0, Width - t.Horizontal), MathF.Max(0, Height - t.Vertical));

    public Rect Inflate(Thickness t) => new(X - t.Left, Y - t.Top, Width + t.Horizontal, Height + t.Vertical);

    /// <summary>The axis-aligned bounds of this rectangle after transformation.</summary>
    public Rect TransformBounds(in Matrix3x2 m)
    {
        if (m.IsIdentity) return this;
        var a = TopLeft.Transform(m);
        var b = TopRight.Transform(m);
        var c = BottomLeft.Transform(m);
        var d = BottomRight.Transform(m);
        return FromLTRB(
            MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)),
            MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)),
            MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X)),
            MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y)));
    }

    /// <summary>Rounds the edges outward to whole multiples of <c>1/scale</c> (i.e. device pixels).</summary>
    public Rect SnapOut(float scale) => FromLTRB(
        MathF.Floor(X * scale) / scale, MathF.Floor(Y * scale) / scale,
        MathF.Ceiling(Right * scale) / scale, MathF.Ceiling(Bottom * scale) / scale);

    public override string ToString() => $"[{X}, {Y}, {Width} x {Height}]";
}
