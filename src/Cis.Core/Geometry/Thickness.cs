namespace Cis;

/// <summary>Edge distances (margin, padding, border widths) in logical units.</summary>
public readonly record struct Thickness(float Left, float Top, float Right, float Bottom)
{
    public static readonly Thickness Zero = new(0, 0, 0, 0);

    public Thickness(float uniform) : this(uniform, uniform, uniform, uniform) { }
    public Thickness(float horizontal, float vertical) : this(horizontal, vertical, horizontal, vertical) { }

    public float Horizontal => Left + Right;
    public float Vertical => Top + Bottom;
    public bool IsZero => Left == 0 && Top == 0 && Right == 0 && Bottom == 0;
    public bool IsUniform => Left == Top && Top == Right && Right == Bottom;

    public static implicit operator Thickness(float uniform) => new(uniform);

    public static Thickness operator +(Thickness a, Thickness b) =>
        new(a.Left + b.Left, a.Top + b.Top, a.Right + b.Right, a.Bottom + b.Bottom);
}
