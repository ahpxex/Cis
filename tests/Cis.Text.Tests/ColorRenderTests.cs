using System.Globalization;
using System.Numerics;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Draws every color glyph of <c>colr.ttf</c> with <see cref="ColorGlyphRasterizer"/> and compares it with the same
/// glyph drawn by a browser (Cis.Generators <c>colr-reference</c>), an independent implementation of COLR.
/// </summary>
/// <remarks>
/// <para>
/// COLR interpolates gradients and composites layers in linear light; the browser does both in sRGB. Alpha does not
/// depend on the color space, so every glyph's coverage is compared; colors are compared only for glyphs whose
/// colors do not depend on it either: single fills, opaque shapes over each other, gradients with hard stops between
/// opaque colors, and Porter-Duff operators on opaque shapes. What the comparison checks is geometry: transforms,
/// clips, the direction of sweeps, the gradients' shapes and extend modes, which parts composites keep.
/// </para>
/// <para>
/// The two anti-alias edges differently, and the browser samples a hard stop at a pixel's center while the edge of a
/// shape is covered by area, so pixels along edges differ; a geometry mistake differs over whole regions.
/// </para>
/// </remarks>
public sealed class ColorRenderTests
{
    private const int Cell = 200;
    private const float OriginX = 40, OriginY = 120, Em = 75;

    /// <summary>The share of a glyph's pixels that may differ: about its edges' worth, far below a misplaced region.</summary>
    private const double Allowed = 0.01;

    /// <summary>The glyphs whose colors do not depend on the color space COLR blends in, besides the hard-stop gradients.</summary>
    private static readonly HashSet<string> s_colorIndependent =
    [
        "v0_single", "v0_last", "solid", "foreground", "colr_glyph", "nested_clip", "porter_duff",
        "transform", "translate", "scale", "scale_center", "scale_uniform", "scale_uniform_center", "rotate", "rotate_center", "skew", "skew_center",
    ];

    [Fact]
    public void Color_glyphs_draw_as_a_browser_draws_them()
    {
        var directory = ReferenceTests.Directory;
        var (width, height, chrome) = Png.Decode(File.ReadAllBytes(System.IO.Path.Combine(directory, "colr-chrome.png")));
        var glyphs = File.ReadAllLines(System.IO.Path.Combine(directory, "colr-chrome.txt"))
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(' '))
            .Select(parts => (Id: ushort.Parse(parts[0], CultureInfo.InvariantCulture), Name: parts[1]))
            .ToList();
        Assert.Equal(45, glyphs.Count);

        var typeface = new Typeface(SyntheticTests.Load("colr.ttf"));
        var scale = Em / typeface.UnitsPerEm;
        var toPixels = new Matrix3x2(scale, 0, 0, -scale, OriginX, OriginY);
        var rasterizer = new ColorGlyphRasterizer();
        var ours = new byte[Cell * Cell * 4];
        var atlas = new byte[chrome.Length];
        var columns = width / Cell;
        var failures = new List<string>();

        for (var i = 0; i < glyphs.Count; i++)
        {
            var (id, name) = glyphs[i];
            Assert.True(rasterizer.Render(typeface, id, toPixels, Colors.Black, ours, Cell, Cell, Cell * 4, out _));
            var compareColor = s_colorIndependent.Contains(name) || name.StartsWith("hard_", StringComparison.Ordinal);
            var (cellX, cellY) = (i % columns * Cell, i / columns * Cell);
            int covered = 0, alphaOff = 0, colorOff = 0;
            for (var y = 0; y < Cell; y++)
            {
                for (var x = 0; x < Cell; x++)
                {
                    var o = ((y * Cell) + x) * 4;
                    var c = (((cellY + y) * width) + cellX + x) * 4;
                    ours.AsSpan(o, 4).CopyTo(atlas.AsSpan(c, 4));
                    var alpha = chrome[c + 3];
                    if (Math.Max(ours[o + 3], alpha) > 0) covered++;
                    if (Math.Abs(ours[o + 3] - alpha) > 64) alphaOff++;
                    // Colors are compared where both are opaque: ours are premultiplied, the browser's straight.
                    if (!compareColor || ours[o + 3] < 250 || alpha < 250) continue;
                    if (Math.Abs(ours[o] - chrome[c]) > 40 || Math.Abs(ours[o + 1] - chrome[c + 1]) > 40 || Math.Abs(ours[o + 2] - chrome[c + 2]) > 40) colorOff++;
                }
            }
            if (covered == 0 || alphaOff > covered * Allowed || colorOff > covered * Allowed)
            {
                failures.Add($"{name}: {covered} pixels covered, {alphaOff} differ in coverage, {colorOff} in color");
            }
        }
        if (failures.Count == 0) return;
        // The colors differ from the browser's wherever COLR's linear-light blending differs from sRGB's.
        var actual = System.IO.Path.Combine(directory, "colr-chrome.actual.png");
        File.WriteAllBytes(actual, Png.Encode(width, height, atlas));
        Assert.Fail($"{failures.Count} glyphs differ from the browser's (ours: {actual}):\n" + string.Join("\n", failures));
    }
}
