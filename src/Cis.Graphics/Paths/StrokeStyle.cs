namespace Cis.Graphics;

public enum LineCap : byte
{
    Butt,
    Round,
    Square,
}

public enum LineJoin : byte
{
    Miter,
    Round,
    Bevel,
}

/// <summary>Geometry of a stroked outline.</summary>
public readonly record struct StrokeStyle(float Width, LineCap Cap = LineCap.Butt, LineJoin Join = LineJoin.Miter, float MiterLimit = 4f)
{
    private const float Sqrt2 = 1.41421356f;

    /// <summary>
    /// How far the stroked outline can reach from the path, in the path's units: miter joins reach
    /// <see cref="MiterLimit"/> half-widths, square caps sqrt(2) half-widths.
    /// </summary>
    public float OutlineReach => Width * 0.5f * MathF.Max(MiterLimit, Sqrt2);

    public static implicit operator StrokeStyle(float width) => new(width);
}
