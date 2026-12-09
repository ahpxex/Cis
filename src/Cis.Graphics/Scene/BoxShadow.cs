namespace Cis.Graphics;

/// <summary>A CSS-style outer box shadow.</summary>
public readonly record struct BoxShadow(Color Color, float OffsetX, float OffsetY, float Blur, float Spread = 0)
{
    public bool IsVisible => !Color.IsTransparent;

    /// <summary>
    /// The area the shadow of <paramref name="box"/> can draw into: the box moved by the offset, grown by the spread
    /// (a negative spread is not counted) and by three standard deviations of the blur (half the blur radius each).
    /// </summary>
    public Rect Extent(Rect box) =>
        box.Offset(OffsetX, OffsetY).Inflate(MathF.Max(0, Spread) + (MathF.Max(0, Blur) * 1.5f));
}
