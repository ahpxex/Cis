using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <inheritdoc cref="GpuSnapshotTests"/>
/// <remarks>
/// The shader is Metal's in HLSL, and the tolerances are Metal's: measured on CI's WARP (2026-12-16), every scene's
/// edge difference is the one Metal's has, and the flat ones are within a level of Metal's.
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
