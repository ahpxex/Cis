using System.Globalization;

namespace Cis;

/// <summary>
/// An sRGB color with straight (non-premultiplied) alpha. Components are in [0, 1].
/// Renderers convert to premultiplied alpha at the GPU boundary via <see cref="ToPremultiplied"/>.
/// </summary>
public readonly record struct Color(float R, float G, float B, float A = 1f)
{
    public static readonly Color Transparent = new(0, 0, 0, 0);

    public static Color FromRgb(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f);
    public static Color FromRgba(byte r, byte g, byte b, byte a) => new(r / 255f, g / 255f, b / 255f, a / 255f);

    /// <summary>Creates a color from a packed <c>0xRRGGBB</c> or <c>0xAARRGGBB</c> value.</summary>
    public static Color FromArgb(uint argb) =>
        FromRgba((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, argb > 0xFFFFFF ? (byte)(argb >> 24) : (byte)255);

    /// <summary>Parses <c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    public static Color Parse(string hex)
    {
        if (!TryParse(hex, out var c)) throw new FormatException($"Invalid color '{hex}'.");
        return c;
    }

    public static bool TryParse(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrEmpty(hex)) return false;
        var s = hex.AsSpan();
        if (s[0] == '#') s = s[1..];
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        switch (s.Length)
        {
            case 3:
                color = FromRgb((byte)((v >> 8 & 0xF) * 17), (byte)((v >> 4 & 0xF) * 17), (byte)((v & 0xF) * 17));
                return true;
            case 4:
                color = FromRgba((byte)((v >> 12 & 0xF) * 17), (byte)((v >> 8 & 0xF) * 17), (byte)((v >> 4 & 0xF) * 17), (byte)((v & 0xF) * 17));
                return true;
            case 6:
                color = FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            case 8:
                color = FromRgba((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Creates a color from hue (degrees), saturation and lightness in [0, 1].</summary>
    public static Color FromHsl(float hue, float saturation, float lightness, float alpha = 1f)
    {
        hue = ((hue % 360f) + 360f) % 360f / 360f;
        if (saturation <= 0) return new Color(lightness, lightness, lightness, alpha);
        var q = lightness < 0.5f ? lightness * (1 + saturation) : lightness + saturation - lightness * saturation;
        var p = 2 * lightness - q;
        static float Hue(float p, float q, float t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1f / 6) return p + (q - p) * 6 * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3) return p + (q - p) * (2f / 3 - t) * 6;
            return p;
        }
        return new Color(Hue(p, q, hue + 1f / 3), Hue(p, q, hue), Hue(p, q, hue - 1f / 3), alpha);
    }

    public bool IsTransparent => A <= 0f;
    public bool IsOpaque => A >= 1f;

    public Color WithAlpha(float alpha) => this with { A = alpha };
    public Color MultiplyAlpha(float factor) => this with { A = A * factor };

    /// <summary>Linear interpolation in straight-alpha sRGB space.</summary>
    public static Color Lerp(Color a, Color b, float t) => new(
        a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    /// <summary>Mixes towards white (positive amount) or black (negative amount).</summary>
    public Color Lighten(float amount) =>
        amount >= 0 ? Lerp(this, new Color(1, 1, 1, A), amount) : Lerp(this, new Color(0, 0, 0, A), -amount);

    /// <summary>Source-over composite of <paramref name="top"/> onto this color.</summary>
    public Color Over(Color top)
    {
        var a = top.A + A * (1 - top.A);
        if (a <= 0) return Transparent;
        return new Color(
            (top.R * top.A + R * A * (1 - top.A)) / a,
            (top.G * top.A + G * A * (1 - top.A)) / a,
            (top.B * top.A + B * A * (1 - top.A)) / a,
            a);
    }

    /// <summary>
    /// How light the color looks, as WCAG 2 defines it: the sRGB channels made linear and weighed by how bright each
    /// looks, from 0 for black to 1 for white. Alpha is ignored: composite a translucent color over what is behind it
    /// first (<see cref="Over"/>).
    /// </summary>
    public float RelativeLuminance
    {
        get
        {
            static float Linear(float channel)
            {
                var c = Math.Clamp(channel, 0, 1);
                return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            }
            return (0.2126f * Linear(R)) + (0.7152f * Linear(G)) + (0.0722f * Linear(B));
        }
    }

    /// <summary>
    /// How far apart two colors look, as WCAG 2 defines it: from 1, for colors equally light, to 21, for black and white
    /// (text wants at least 4.5, large text and the edges of controls at least 3). Alpha is ignored, as in
    /// <see cref="RelativeLuminance"/>.
    /// </summary>
    public static float ContrastRatio(Color a, Color b)
    {
        var la = a.RelativeLuminance;
        var lb = b.RelativeLuminance;
        return (MathF.Max(la, lb) + 0.05f) / (MathF.Min(la, lb) + 0.05f);
    }

    /// <summary>Returns (r*a, g*a, b*a, a), the representation used for GPU blending.</summary>
    public (float R, float G, float B, float A) ToPremultiplied() => (R * A, G * A, B * A, A);

    /// <summary>Packs to 8-bit RGBA (straight alpha).</summary>
    public uint ToRgba32()
    {
        static uint B(float v) => (uint)Math.Clamp(MathF.Round(v * 255f), 0, 255);
        return B(R) << 24 | B(G) << 16 | B(this.B) << 8 | B(A);
    }

    public override string ToString() => $"#{ToRgba32():X8}";
}
