namespace Cis;

/// <summary>A two-dimensional size in logical units. Either dimension may be <see cref="float.PositiveInfinity"/>.</summary>
public readonly record struct Size(float Width, float Height)
{
    public static readonly Size Zero = new(0, 0);
    public static readonly Size Infinite = new(float.PositiveInfinity, float.PositiveInfinity);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public Size Deflate(Thickness t) => new(MathF.Max(0, Width - t.Horizontal), MathF.Max(0, Height - t.Vertical));
    public Size Inflate(Thickness t) => new(Width + t.Horizontal, Height + t.Vertical);

    public static Size operator *(Size s, float f) => new(s.Width * f, s.Height * f);
    public static Size operator /(Size s, float f) => new(s.Width / f, s.Height / f);

    public static Size Max(Size a, Size b) => new(MathF.Max(a.Width, b.Width), MathF.Max(a.Height, b.Height));
    public static Size Min(Size a, Size b) => new(MathF.Min(a.Width, b.Width), MathF.Min(a.Height, b.Height));

    public override string ToString() => $"{Width} x {Height}";
}
