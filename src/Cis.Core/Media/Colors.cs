namespace Cis;

/// <summary>A small palette of named colors.</summary>
public static class Colors
{
    public static Color Transparent => Color.Transparent;
    public static readonly Color Black = new(0, 0, 0);
    public static readonly Color White = new(1, 1, 1);
    public static readonly Color Red = Color.FromArgb(0xFF3B30);
    public static readonly Color Orange = Color.FromArgb(0xFF9500);
    public static readonly Color Yellow = Color.FromArgb(0xFFCC00);
    public static readonly Color Green = Color.FromArgb(0x34C759);
    public static readonly Color Teal = Color.FromArgb(0x30B0C7);
    public static readonly Color Blue = Color.FromArgb(0x007AFF);
    public static readonly Color Indigo = Color.FromArgb(0x5856D6);
    public static readonly Color Purple = Color.FromArgb(0xAF52DE);
    public static readonly Color Pink = Color.FromArgb(0xFF2D55);
    public static readonly Color Gray = Color.FromArgb(0x8E8E93);
}
