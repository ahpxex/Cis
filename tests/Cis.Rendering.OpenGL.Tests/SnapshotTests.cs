using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <inheritdoc cref="GpuSnapshotTests"/>
/// <remarks>
/// The shader is Metal's in GLSL, and the tolerances are Metal's and Direct3D 11's: measured on llvmpipe (Mesa 25.2,
/// 2026-12-21), every scene's edge difference is 3 to 5 levels under its tolerance (the masks' scenes within theirs of
/// 2), and the flat differences are at most 2 levels, as on Direct3D 11.
/// </remarks>
public sealed class SnapshotTests : GpuSnapshotTests
{
    private static readonly Dictionary<string, int> s_edgeTolerance = new()
    {
        ["rectangles"] = 24,
        ["gradients"] = 26,
        ["borders"] = 30,
        ["lines"] = 25,
        ["arcs"] = 30,
        ["box_shadows"] = 20,
        ["box_shadows_outside"] = 18,
        ["transparent"] = 30,
        ["paths"] = 2,
        ["text"] = 2,
        ["latin_text"] = 2,
        ["cjk_text"] = 2,
        ["color_text"] = 2,
        ["bitmaps"] = 6,
        ["video_frames"] = 6,
        ["clips"] = 30,
        ["opacity_groups"] = 16,
        ["everything_1x"] = 20,
        ["everything_2x"] = 21,
        ["everything_1_5x"] = 26,
    };

    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);

    protected override int FlatTolerance => 2;

    protected override IReadOnlyDictionary<string, int> EdgeTolerances => s_edgeTolerance;

    protected override string OutputDirectory => SnapshotDirectory();

    private static string SnapshotDirectory([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "Snapshots");
}
