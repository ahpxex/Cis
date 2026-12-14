using Cis.Graphics;

namespace Cis.Pdf;

/// <summary>
/// Gradient brushes as PDF shadings: an axial shading for a linear gradient, a radial one (from a circle of radius 0
/// at the center) for a radial gradient, both extended past their ends, as <see cref="Brush.ColorAt"/> clamps.
/// </summary>
/// <remarks>
/// A brush interpolates premultiplied colors, and a PDF shading the color it is given, its alpha coming apart (a
/// constant alpha, or a soft mask of the alpha's own shading, which is linear either way). Where both ends have the
/// same alpha the two agree, and the color function is the straight line between the stop colors. Where they don't,
/// the straight color is a curve, (c0 a0 (1 - t) + c1 a1 t) / a(t), and the function samples it: 256 samples of 16 bits,
/// between which a reader interpolates linearly, far closer than a device's 8-bit levels.
/// </remarks>
internal static class Gradients
{
    private const int Samples = 256;

    /// <summary>Whether <paramref name="brush"/> is drawn as a gradient, rather than as one color (a gradient with no length shows its end color).</summary>
    public static bool IsGradient(in Brush brush) => brush.Kind switch
    {
        BrushKind.LinearGradient => (brush.Point1 - brush.Point0).LengthSquared > 1e-12f,
        BrushKind.RadialGradient => brush.Radius > 1e-6f,
        _ => false,
    };

    /// <summary>The one color a brush that isn't a gradient draws.</summary>
    public static Color SolidColor(in Brush brush) => brush.Kind == BrushKind.Solid ? brush.Color0 : brush.Color1;

    /// <summary>Writes the shading of a gradient's colors (DeviceRGB) or of its alpha (DeviceGray); returns its object number.</summary>
    public static int WriteShading(PdfFile file, in Brush brush, bool alpha)
    {
        var obj = file.Allocate();
        float a0 = Math.Clamp(brush.Color0.A, 0, 1), a1 = Math.Clamp(brush.Color1.A, 0, 1);
        var d = new PdfBytes();
        d.Open().Key("ShadingType").Int(brush.Kind == BrushKind.LinearGradient ? 2 : 3)
            .Key("ColorSpace").Name(alpha ? "DeviceGray" : "DeviceRGB")
            .Key("Coords").OpenArray();
        if (brush.Kind == BrushKind.LinearGradient) d.Reals(brush.Point0.X, brush.Point0.Y, brush.Point1.X, brush.Point1.Y);
        else d.Reals(brush.Point0.X, brush.Point0.Y, 0, brush.Point0.X, brush.Point0.Y, brush.Radius);
        d.CloseArray().Key("Extend").OpenArray().Raw("true true").CloseArray().Key("Function");
        if (alpha)
        {
            Linear(d, [a0], [a1]);
        }
        else if (a0 == a1)
        {
            Linear(d, Rgb(brush.Color0), Rgb(brush.Color1));
        }
        else
        {
            d.Ref(WriteSampled(file, brush.Color0, brush.Color1, a0, a1));
        }
        d.Close();
        file.WriteObject(obj, d);
        return obj;
    }

    private static float[] Rgb(Color c) => [Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1)];

    private static void Linear(PdfBytes d, float[] c0, float[] c1)
    {
        d.Open().Key("FunctionType").Int(2).Key("Domain").OpenArray().Reals(0, 1).CloseArray()
            .Key("C0").OpenArray();
        foreach (var v in c0) d.Real(v);
        d.CloseArray().Key("C1").OpenArray();
        foreach (var v in c1) d.Real(v);
        d.CloseArray().Key("N").Int(1).Close();
    }

    private static int WriteSampled(PdfFile file, Color color0, Color color1, float a0, float a1)
    {
        var obj = file.Allocate();
        float[] c0 = Rgb(color0), c1 = Rgb(color1);
        var data = new byte[Samples * 3 * 2];
        for (var i = 0; i < Samples; i++)
        {
            var t = i / (float)(Samples - 1);
            var a = (a0 * (1 - t)) + (a1 * t);
            for (var c = 0; c < 3; c++)
            {
                // Where the alpha is 0 the color doesn't show: take the other end's, which it tends to there.
                var v = a > 0 ? ((c0[c] * a0 * (1 - t)) + (c1[c] * a1 * t)) / a : (a0 > 0 ? c0[c] : c1[c]);
                var level = (int)MathF.Round(Math.Clamp(v, 0, 1) * 65535);
                data[(i * 6) + (c * 2)] = (byte)(level >> 8);
                data[(i * 6) + (c * 2) + 1] = (byte)level;
            }
        }
        var d = new PdfBytes();
        d.Key("FunctionType").Int(0).Key("Domain").OpenArray().Reals(0, 1).CloseArray()
            .Key("Range").OpenArray().Reals(0, 1, 0, 1, 0, 1).CloseArray()
            .Key("Size").OpenArray().Int(Samples).CloseArray().Key("BitsPerSample").Int(16);
        file.WriteStream(obj, d, data);
        return obj;
    }
}
