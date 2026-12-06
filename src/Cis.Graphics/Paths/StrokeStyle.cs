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
    public static implicit operator StrokeStyle(float width) => new(width);
}
