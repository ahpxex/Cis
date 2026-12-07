namespace Cis.Graphics;

public enum BrushKind : byte
{
    Solid,
    LinearGradient,
    RadialGradient,
}

/// <summary>
/// How a shape is filled: a solid color or a two-stop gradient. A value type so scenes store it inline.
/// Gradient coordinates are in the local coordinate space of the shape being drawn.
/// </summary>
public readonly record struct Brush
{
    private Brush(BrushKind kind, Color color0, Color color1, Point point0, Point point1, float radius)
    {
        Kind = kind;
        Color0 = color0;
        Color1 = color1;
        Point0 = point0;
        Point1 = point1;
        Radius = radius;
    }

    public BrushKind Kind { get; }

    /// <summary>The solid color, or the gradient's start color.</summary>
    public Color Color0 { get; }

    /// <summary>The gradient's end color (unused for solid brushes).</summary>
    public Color Color1 { get; }

    /// <summary>Linear: start point. Radial: center.</summary>
    public Point Point0 { get; }

    /// <summary>Linear: end point.</summary>
    public Point Point1 { get; }

    /// <summary>Radial: radius at which <see cref="Color1"/> is reached.</summary>
    public float Radius { get; }

    public static Brush Solid(Color color) => new(BrushKind.Solid, color, color, default, default, 0);

    public static Brush LinearGradient(Point start, Point end, Color startColor, Color endColor) =>
        new(BrushKind.LinearGradient, startColor, endColor, start, end, 0);

    public static Brush RadialGradient(Point center, float radius, Color centerColor, Color edgeColor) =>
        new(BrushKind.RadialGradient, centerColor, edgeColor, center, default, radius);

    public bool IsTransparent => Kind == BrushKind.Solid ? Color0.IsTransparent : Color0.IsTransparent && Color1.IsTransparent;

    public static implicit operator Brush(Color color) => Solid(color);

    /// <summary>
    /// The brush's color at <paramref name="point"/> (in the brush's local space), as renderers fill with it:
    /// gradients interpolate premultiplied colors, clamp beyond their ends, and show their end color when they have
    /// no length. Color glyphs draw in one color per glyph, the brush's at the glyph's origin.
    /// </summary>
    public Color ColorAt(Point point)
    {
        float t;
        switch (Kind)
        {
            case BrushKind.LinearGradient:
                {
                    var d = Point1 - Point0;
                    var lengthSquared = d.LengthSquared;
                    if (lengthSquared <= 1e-12f) return Color1;
                    var v = point - Point0;
                    t = ((v.X * d.X) + (v.Y * d.Y)) / lengthSquared;
                    break;
                }
            case BrushKind.RadialGradient:
                if (Radius <= 1e-6f) return Color1;
                t = (point - Point0).Length / Radius;
                break;
            default:
                return Color0;
        }
        t = Math.Clamp(float.IsNaN(t) ? 0 : t, 0, 1);
        float a0 = Math.Clamp(Color0.A, 0, 1), a1 = Math.Clamp(Color1.A, 0, 1);
        var a = a0 + ((a1 - a0) * t);
        if (a <= 0) return Color.Transparent;
        float Channel(float c0, float c1) => ((Math.Clamp(c0, 0, 1) * a0) + (((Math.Clamp(c1, 0, 1) * a1) - (Math.Clamp(c0, 0, 1) * a0)) * t)) / a;
        return new Color(Channel(Color0.R, Color1.R), Channel(Color0.G, Color1.G), Channel(Color0.B, Color1.B), a);
    }

    /// <summary>Returns a brush whose gradient geometry is moved by <paramref name="offset"/>.</summary>
    public Brush Offset(Point offset) =>
        Kind == BrushKind.Solid ? this : new Brush(Kind, Color0, Color1, Point0 + offset, Point1 + offset, Radius);
}
