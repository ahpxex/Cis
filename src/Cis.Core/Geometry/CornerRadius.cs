namespace Cis;

/// <summary>Per-corner radii of a rounded rectangle, clockwise from the top-left corner.</summary>
public readonly record struct CornerRadius(float TopLeft, float TopRight, float BottomRight, float BottomLeft)
{
    public static readonly CornerRadius Zero = new(0, 0, 0, 0);

    public CornerRadius(float uniform) : this(uniform, uniform, uniform, uniform) { }

    public bool IsZero => TopLeft == 0 && TopRight == 0 && BottomRight == 0 && BottomLeft == 0;
    public bool IsUniform => TopLeft == TopRight && TopRight == BottomRight && BottomRight == BottomLeft;
    public float Max => MathF.Max(MathF.Max(TopLeft, TopRight), MathF.Max(BottomRight, BottomLeft));

    public static implicit operator CornerRadius(float uniform) => new(uniform);

    /// <summary>Scales the radii down uniformly (as CSS does) so adjacent radii never exceed the edge they share.</summary>
    public CornerRadius ClampTo(Size size)
    {
        if (IsZero) return this;
        float f = 1f;
        static float Ratio(float edge, float r1, float r2) => r1 + r2 > edge && r1 + r2 > 0 ? edge / (r1 + r2) : 1f;
        f = MathF.Min(f, Ratio(size.Width, TopLeft, TopRight));
        f = MathF.Min(f, Ratio(size.Width, BottomLeft, BottomRight));
        f = MathF.Min(f, Ratio(size.Height, TopLeft, BottomLeft));
        f = MathF.Min(f, Ratio(size.Height, TopRight, BottomRight));
        f = MathF.Max(f, 0);
        return f >= 1f ? this : new CornerRadius(TopLeft * f, TopRight * f, BottomRight * f, BottomLeft * f);
    }

    /// <summary>The radii of a rounded rectangle inset by <paramref name="t"/> (inner edge of a border).</summary>
    public CornerRadius Deflate(Thickness t) => new(
        MathF.Max(0, TopLeft - MathF.Max(t.Left, t.Top)),
        MathF.Max(0, TopRight - MathF.Max(t.Right, t.Top)),
        MathF.Max(0, BottomRight - MathF.Max(t.Right, t.Bottom)),
        MathF.Max(0, BottomLeft - MathF.Max(t.Left, t.Bottom)));
}
