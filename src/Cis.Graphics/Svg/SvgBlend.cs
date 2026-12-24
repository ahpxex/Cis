using System.Numerics;

namespace Cis.Graphics.Svg;

/// <summary>How one picture goes onto another, in a filter or as an element's <c>mix-blend-mode</c> says. Colors are multiplied by alpha, 0 to 1; what comes out is written over the first picture.</summary>
internal static class SvgBlend
{
    /// <summary>The operators of <c>feComposite</c>; one there isn't is <c>over</c>.</summary>
    public static void Compose(Span<Vector4> pixels, ReadOnlySpan<Vector4> under, string name, float[]? numbers)
    {
        switch (name)
        {
            case "in":
                for (var i = 0; i < pixels.Length; i++) pixels[i] *= under[i].W;
                break;
            case "out":
                for (var i = 0; i < pixels.Length; i++) pixels[i] *= 1 - under[i].W;
                break;
            case "atop":
                for (var i = 0; i < pixels.Length; i++) pixels[i] = (pixels[i] * under[i].W) + (under[i] * (1 - pixels[i].W));
                break;
            case "xor":
                for (var i = 0; i < pixels.Length; i++) pixels[i] = (pixels[i] * (1 - under[i].W)) + (under[i] * (1 - pixels[i].W));
                break;
            case "lighter":
                for (var i = 0; i < pixels.Length; i++) pixels[i] = Vector4.Min(pixels[i] + under[i], Vector4.One);
                break;
            case "arithmetic" when numbers is not null:
                for (var i = 0; i < pixels.Length; i++)
                {
                    var made = (pixels[i] * under[i] * numbers[0]) + (pixels[i] * numbers[1]) + (under[i] * numbers[2]) + new Vector4(numbers[3]);
                    // No color is more than its alpha, or it would shine through what it is over.
                    var alpha = Kept(made.W, 1);
                    pixels[i] = new Vector4(Kept(made.X, alpha), Kept(made.Y, alpha), Kept(made.Z, alpha), alpha);
                }
                break;
            default:
                for (var i = 0; i < pixels.Length; i++) pixels[i] += under[i] * (1 - pixels[i].W);
                break;
        }

        static float Kept(float value, float most) => value > 0 ? MathF.Min(value, most) : 0;
    }

    /// <summary>Whether CSS has a blend mode of that name, <c>normal</c> aside.</summary>
    public static bool IsMode(string name) => Each(name) is not null || Whole(name) is not null;

    /// <summary>The blend modes of CSS (Compositing and Blending, section 10); one there isn't is <c>normal</c>.</summary>
    public static void Mix(Span<Vector4> pixels, ReadOnlySpan<Vector4> backdrop, string name)
    {
        var each = Each(name);
        var whole = Whole(name);
        for (var i = 0; i < pixels.Length; i++)
        {
            Vector4 top = pixels[i], under = backdrop[i];
            var made = top + (under * (1 - top.W));
            if ((each is not null || whole is not null) && top.W > 0 && under.W > 0)
            {
                Vector3 s = Color(top), b = Color(under);
                var mixed = each is not null ? new Vector3(each(b.X, s.X), each(b.Y, s.Y), each(b.Z, s.Z)) : whole!(b, s);
                made = (top * (1 - under.W)) + (under * (1 - top.W)) + new Vector4(mixed * (top.W * under.W), top.W * under.W);
            }
            pixels[i] = made;
        }
    }

    /// <summary>The mode, if it works on each channel by itself: of the backdrop's and the source's.</summary>
    private static Func<float, float, float>? Each(string name) => name switch
    {
        "multiply" => static (b, s) => b * s,
        "screen" => static (b, s) => b + s - (b * s),
        "overlay" => static (b, s) => HardLight(s, b),
        "darken" => MathF.Min,
        "lighten" => MathF.Max,
        "color-dodge" => static (b, s) => b <= 0 ? 0 : s >= 1 ? 1 : MathF.Min(1, b / (1 - s)),
        "color-burn" => static (b, s) => b >= 1 ? 1 : s <= 0 ? 0 : 1 - MathF.Min(1, (1 - b) / s),
        "hard-light" => HardLight,
        "soft-light" => SoftLight,
        "difference" => static (b, s) => MathF.Abs(b - s),
        "exclusion" => static (b, s) => b + s - (2 * b * s),
        _ => null,
    };

    /// <summary>The mode, if it takes a color as a whole.</summary>
    private static Func<Vector3, Vector3, Vector3>? Whole(string name) => name switch
    {
        "hue" => static (b, s) => WithLight(WithSaturation(s, Saturation(b)), Light(b)),
        "saturation" => static (b, s) => WithLight(WithSaturation(b, Saturation(s)), Light(b)),
        "color" => static (b, s) => WithLight(s, Light(b)),
        "luminosity" => static (b, s) => WithLight(b, Light(s)),
        _ => null,
    };

    private static Vector3 Color(Vector4 pixel) => Vector3.Clamp(new Vector3(pixel.X, pixel.Y, pixel.Z) / pixel.W, Vector3.Zero, Vector3.One);

    private static float HardLight(float b, float s) => s <= 0.5f ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s));

    private static float SoftLight(float b, float s)
    {
        if (s <= 0.5f) return b - ((1 - (2 * s)) * b * (1 - b));
        var d = b <= 0.25f ? ((((16 * b) - 12) * b) + 4) * b : MathF.Sqrt(b);
        return b + (((2 * s) - 1) * (d - b));
    }

    private static float Light(Vector3 color) => Vector3.Dot(color, new Vector3(0.3f, 0.59f, 0.11f));

    private static float Least(Vector3 color) => MathF.Min(color.X, MathF.Min(color.Y, color.Z));

    private static float Most(Vector3 color) => MathF.Max(color.X, MathF.Max(color.Y, color.Z));

    private static float Saturation(Vector3 color) => Most(color) - Least(color);

    private static Vector3 WithSaturation(Vector3 color, float saturation)
    {
        var range = Saturation(color);
        return range > 0 ? (color - new Vector3(Least(color))) * (saturation / range) : Vector3.Zero;
    }

    private static Vector3 WithLight(Vector3 color, float light)
    {
        color += new Vector3(light - Light(color));
        float least = Least(color), most = Most(color), own = Light(color);
        var middle = new Vector3(own);
        if (least < 0) color = middle + ((color - middle) * (own / (own - least)));
        if (most > 1) color = middle + ((color - middle) * ((1 - own) / (most - own)));
        return color;
    }
}
