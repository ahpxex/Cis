using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Tests;

/// <summary>
/// The composite modes against an independent implementation of W3C Compositing and Blending Level 1: a browser's
/// 2D canvas, which composited the colors in <c>Reference/composite-modes.txt</c> (see <c>composite-modes.js</c>).
/// </summary>
public sealed class CompositingTests
{
    [Fact]
    public void Every_mode_matches_a_browser_canvas()
    {
        var failures = new List<string>();
        var worst = 0f;
        var count = 0;
        foreach (var line in File.ReadLines(System.IO.Path.Combine(SourceDirectory(), "Reference", "composite-modes.txt")))
        {
            if (line.StartsWith('#')) continue;
            var v = line.Split(' ').Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            var mode = (CompositeMode)v[0];
            var result = Compositing.Apply(mode, Premultiplied(v, 1), Premultiplied(v, 5));
            var expected = new Vector4(v[9], v[10], v[11], v[12]) / 255;
            count++;

            // The canvas keeps 8-bit premultiplied colors and divides by alpha to read them back, so its rounding
            // grows as the result's alpha shrinks; where nothing is left, there is no color to compare.
            var alphaError = MathF.Abs(result.W - expected.W) * 255;
            var colorError = 0f;
            if (result.W > 0)
            {
                var straight = new Vector3(result.X, result.Y, result.Z) / result.W;
                var diff = Vector3.Abs(straight - new Vector3(expected.X, expected.Y, expected.Z)) * 255;
                if (expected.W >= 16 / 255f) colorError = MathF.Max(diff.X, MathF.Max(diff.Y, diff.Z)) * expected.W;
            }
            worst = MathF.Max(worst, MathF.Max(alphaError, colorError));
            if (alphaError > 1.5f || colorError > 2.5f) failures.Add($"{mode}: {line} gives {result * 255}");
        }
        Assert.Equal(26 * 48, count);
        Assert.True(failures.Count == 0, $"{failures.Count} differ (worst {worst}):\n" + string.Join("\n", failures.Take(20)));
    }

    [Fact]
    public void Clear_destination_and_modes_COLR_does_not_define()
    {
        var s = new Vector4(0.5f, 0.25f, 0, 0.5f);
        var b = new Vector4(0, 0.2f, 0.4f, 0.8f);
        Assert.Equal(Vector4.Zero, Compositing.Apply(CompositeMode.Clear, s, b));
        Assert.Equal(b, Compositing.Apply(CompositeMode.Destination, s, b));
        // COLR composites a mode it does not define as Clear.
        Assert.Equal(Vector4.Zero, Compositing.Apply((CompositeMode)28, s, b));
        Assert.Equal(Vector4.Zero, Compositing.Apply((CompositeMode)255, s, b));
    }

    [Fact]
    public void Blend_modes_over_nothing_leave_the_other_layer()
    {
        var s = new Vector4(0.5f, 0.25f, 0, 0.5f);
        foreach (var mode in Enumerable.Range((int)CompositeMode.Screen, CompositeMode.Luminosity - CompositeMode.Screen + 1).Select(m => (CompositeMode)m))
        {
            Assert.Equal(s, Compositing.Apply(mode, s, Vector4.Zero));
            Assert.Equal(s, Compositing.Apply(mode, Vector4.Zero, s));
        }
    }

    private static Vector4 Premultiplied(int[] v, int at)
    {
        var a = v[at + 3] / 255f;
        return new Vector4(v[at] / 255f * a, v[at + 1] / 255f * a, v[at + 2] / 255f * a, a);
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
