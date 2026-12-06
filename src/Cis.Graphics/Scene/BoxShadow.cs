namespace Cis.Graphics;

/// <summary>A CSS-style outer box shadow.</summary>
public readonly record struct BoxShadow(Color Color, float OffsetX, float OffsetY, float Blur, float Spread = 0)
{
    public bool IsVisible => !Color.IsTransparent;
}
