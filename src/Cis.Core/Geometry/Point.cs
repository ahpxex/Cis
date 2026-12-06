using System.Numerics;

namespace Cis;

/// <summary>A point (or offset) in a two-dimensional coordinate space, in logical units.</summary>
public readonly record struct Point(float X, float Y)
{
    public static readonly Point Zero = new(0, 0);

    public float Length => MathF.Sqrt(X * X + Y * Y);
    public float LengthSquared => X * X + Y * Y;

    public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
    public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
    public static Point operator -(Point a) => new(-a.X, -a.Y);
    public static Point operator *(Point a, float s) => new(a.X * s, a.Y * s);
    public static Point operator *(float s, Point a) => new(a.X * s, a.Y * s);
    public static Point operator /(Point a, float s) => new(a.X / s, a.Y / s);

    public static implicit operator Vector2(Point p) => new(p.X, p.Y);
    public static implicit operator Point(Vector2 v) => new(v.X, v.Y);

    public static float Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y;
    public static float Cross(Point a, Point b) => a.X * b.Y - a.Y * b.X;
    public static Point Lerp(Point a, Point b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    public static float Distance(Point a, Point b) => (a - b).Length;

    public Point Transform(in Matrix3x2 m) => Vector2.Transform(this, m);

    public override string ToString() => $"({X}, {Y})";
}
