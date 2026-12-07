using System.Numerics;

namespace Cis.Graphics.Rasterization;

/// <summary>
/// The composite modes of W3C Compositing and Blending Level 1 on premultiplied colors (any linear space): the
/// Porter-Duff operators, and the blend modes, which blend where both layers have ink and composite source-over.
/// </summary>
internal static class Compositing
{
    /// <summary>The result of compositing premultiplied <paramref name="s"/> (source) onto <paramref name="b"/> (backdrop).</summary>
    public static Vector4 Apply(CompositeMode mode, Vector4 s, Vector4 b)
    {
        var sa = s.W;
        var ba = b.W;
        switch (mode)
        {
            case CompositeMode.Clear: return Vector4.Zero;
            case CompositeMode.Source: return s;
            case CompositeMode.Destination: return b;
            case CompositeMode.SourceOver: return s + (b * (1 - sa));
            case CompositeMode.DestinationOver: return (s * (1 - ba)) + b;
            case CompositeMode.SourceIn: return s * ba;
            case CompositeMode.DestinationIn: return b * sa;
            case CompositeMode.SourceOut: return s * (1 - ba);
            case CompositeMode.DestinationOut: return b * (1 - sa);
            case CompositeMode.SourceAtop: return (s * ba) + (b * (1 - sa));
            case CompositeMode.DestinationAtop: return (s * (1 - ba)) + (b * sa);
            case CompositeMode.Xor: return (s * (1 - ba)) + (b * (1 - sa));
            case CompositeMode.Plus: return Vector4.Min(s + b, Vector4.One);
            case > CompositeMode.Luminosity: return Vector4.Zero; // COLR composites an unknown mode as Clear.
            default:
                break;
        }

        // Blend modes: co = cs (1 - ab) + cb (1 - as) + as ab B(Cb, Cs), with B on unpremultiplied colors.
        if (sa <= 0) return b;
        if (ba <= 0) return s;
        var cs = new Vector3(s.X, s.Y, s.Z) / sa;
        var cb = new Vector3(b.X, b.Y, b.Z) / ba;
        var blended = Blend(mode, cb, cs);
        var color = (new Vector3(s.X, s.Y, s.Z) * (1 - ba)) + (new Vector3(b.X, b.Y, b.Z) * (1 - sa)) + (blended * sa * ba);
        return new Vector4(color, sa + ba - (sa * ba));
    }

    private static Vector3 Blend(CompositeMode mode, Vector3 cb, Vector3 cs) => mode switch
    {
        CompositeMode.Hue => SetLum(SetSat(cs, Sat(cb)), Lum(cb)),
        CompositeMode.Saturation => SetLum(SetSat(cb, Sat(cs)), Lum(cb)),
        CompositeMode.Color => SetLum(cs, Lum(cb)),
        CompositeMode.Luminosity => SetLum(cb, Lum(cs)),
        _ => new Vector3(Separable(mode, cb.X, cs.X), Separable(mode, cb.Y, cs.Y), Separable(mode, cb.Z, cs.Z)),
    };

    private static float Separable(CompositeMode mode, float cb, float cs) => mode switch
    {
        CompositeMode.Screen => Screen(cb, cs),
        CompositeMode.Overlay => HardLight(cs, cb),
        CompositeMode.Darken => MathF.Min(cb, cs),
        CompositeMode.Lighten => MathF.Max(cb, cs),
        CompositeMode.ColorDodge => cb <= 0 ? 0 : cs >= 1 ? 1 : MathF.Min(1, cb / (1 - cs)),
        CompositeMode.ColorBurn => cb >= 1 ? 1 : cs <= 0 ? 0 : 1 - MathF.Min(1, (1 - cb) / cs),
        CompositeMode.HardLight => HardLight(cb, cs),
        CompositeMode.SoftLight => SoftLight(cb, cs),
        CompositeMode.Difference => MathF.Abs(cb - cs),
        CompositeMode.Exclusion => cb + cs - (2 * cb * cs),
        _ => cb * cs, // Multiply
    };

    private static float Screen(float cb, float cs) => cb + cs - (cb * cs);

    private static float HardLight(float cb, float cs) => cs <= 0.5f ? cb * 2 * cs : Screen(cb, (2 * cs) - 1);

    private static float SoftLight(float cb, float cs)
    {
        if (cs <= 0.5f) return cb - ((1 - (2 * cs)) * cb * (1 - cb));
        var d = cb <= 0.25f ? ((((16 * cb) - 12) * cb) + 4) * cb : MathF.Sqrt(cb);
        return cb + (((2 * cs) - 1) * (d - cb));
    }

    private static float Lum(Vector3 c) => (0.3f * c.X) + (0.59f * c.Y) + (0.11f * c.Z);

    private static Vector3 SetLum(Vector3 c, float l) => ClipColor(c + new Vector3(l - Lum(c)));

    private static Vector3 ClipColor(Vector3 c)
    {
        var l = Lum(c);
        var n = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        var x = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        if (n < 0) c = new Vector3(l) + ((c - new Vector3(l)) * l / (l - n));
        if (x > 1) c = new Vector3(l) + ((c - new Vector3(l)) * (1 - l) / (x - l));
        return c;
    }

    private static float Sat(Vector3 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z)) - MathF.Min(c.X, MathF.Min(c.Y, c.Z));

    /// <summary>Scales the color's spread (max - min) to <paramref name="s"/>, keeping the order of its channels.</summary>
    private static Vector3 SetSat(Vector3 c, float s)
    {
        var max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        var min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        var range = max - min;
        if (range <= 0) return Vector3.Zero;
        return (c - new Vector3(min)) * (s / range);
    }
}
