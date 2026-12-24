using System.Runtime.CompilerServices;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// The pictures of <c>SvgSuite</c> as Chromium draws them (<c>SvgSuite/make_references.sh</c>), and as <see cref="SvgImage"/> does:
/// drawn through a renderer, and made into a bitmap. Colors are Chromium's within a level or two; along edges the two
/// tell differently how much of a pixel is covered.
/// </summary>
public sealed class SvgSuiteTests
{
    private static readonly string s_suite = System.IO.Path.Combine(SourceDirectory(), "SvgSuite");

    public static TheoryData<string> Pictures { get; } = [.. Directory.GetFiles(s_suite, "*.svg").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)!).Order()];

    private static SnapshotTolerance Tolerance(string name) => name switch
    {
        // Bilinear between the same pixels, in Chromium to fewer places.
        "pictures" => new(6, 30),
        // Strokes are drawn as pieces that overlap where they join, and pixels both cover in part count both parts.
        "icon" => new(2, 200),
        "strokes" => new(2, 130),
        _ => new(2, 95),
    };

    private static SvgImage Load(string name) => SvgImage.Decode(File.ReadAllBytes(System.IO.Path.Combine(s_suite, name + ".svg")));

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Pictures_are_drawn_as_a_browser_draws_them(string name)
    {
        var image = Load(name);
        var scene = TestScenes.Record(context => image.Draw(context, new Rect(default, image.NaturalSize), 1), Colors.Transparent);
        using var renderer = new SoftwareRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, image.NaturalSize, 1, null));
        Match(name, renderer.Pixels, image.NaturalSize, "drawn");
    }

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Pictures_become_bitmaps_as_a_browser_draws_them(string name)
    {
        var image = Load(name);
        var bitmap = image.Rasterize((int)image.NaturalSize.Width, (int)image.NaturalSize.Height);
        var pixels = bitmap.Pixels.ToArray();
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        Match(name, pixels, image.NaturalSize, "rasterized");
    }

    /// <summary>
    /// Larger and on denser screens too: drawn through a renderer's operations it is what the bitmap is, which uses none
    /// of them. Renderers draw rectangles that are turned by how far pixels are from their edges, and differ there.
    /// </summary>
    [Theory]
    [MemberData(nameof(Pictures))]
    public void Pictures_are_as_sharp_at_any_size(string name)
    {
        var image = Load(name);
        Size size = new(image.NaturalSize.Width * 1.5f, image.NaturalSize.Height * 1.5f);
        var scene = TestScenes.Record(context => image.Draw(context, new Rect(default, size), 2), Colors.Transparent);
        using var renderer = new SoftwareRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, size, 2, null));
        var bitmap = image.Rasterize(renderer.PixelWidth, renderer.PixelHeight).Pixels.ToArray();
        for (var i = 0; i < bitmap.Length; i += 4) (bitmap[i], bitmap[i + 2]) = (bitmap[i + 2], bitmap[i]);
        Snapshot.MatchImage(renderer.Pixels, bitmap, renderer.PixelWidth, renderer.PixelHeight, s_suite, $"{name}.large", name == "transforms" ? new(1, 80) : new(1, 1));
    }

    private static void Match(string name, ReadOnlySpan<byte> bgra, Size size, string how)
    {
        Snapshot.MatchReference(bgra, (int)size.Width, (int)size.Height, System.IO.Path.Combine(s_suite, name + ".png"), s_suite, $"{name}.{how}", Tolerance(name));
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
