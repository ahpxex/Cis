using Cis.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// The Direct3D 11 renderer against the CPU reference's baselines (<see cref="ReferenceScenes"/>), within tolerances
/// measured per scene, as the Metal renderer is held to them.
/// </summary>
/// <remarks>
/// The shader is the Metal one in HLSL, so the differences from the reference should be those of the Metal renderer:
/// anti-aliasing along curves, which the reference flattens. Until they are measured on Windows the tolerances are the
/// Metal renderer's; <see cref="Every_scene_is_measured"/> tells the measured differences of every scene in one run.
/// </remarks>
public class SnapshotTests
{
    private const int Flat = 2;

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

    public static TheoryData<string> Names => [.. ReferenceScenes.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public void Reference_scene_matches_the_baseline_within_tolerance(string name)
    {
        var image = Gpu.Render(ReferenceScenes.Get(name));
        Snapshot.MatchReference(image.Pixels, image.Width, image.Height, BaselinePath(name), OutputDirectory(), name,
            new SnapshotTolerance(Flat, s_edgeTolerance[name]));
    }

    [Fact]
    public void Every_reference_scene_has_a_tolerance() =>
        Assert.Equal(ReferenceScenes.Names.Order(), s_edgeTolerance.Keys.Order());

    /// <summary>
    /// Every scene against its baseline with no limit, telling the largest differences found in flat regions and at
    /// edges: what the tolerances are set from.
    /// </summary>
    [Fact]
    public void Every_scene_is_measured()
    {
        var output = Directory.CreateTempSubdirectory("cis-d3d11-measure-").FullName;
        try
        {
            foreach (var name in ReferenceScenes.Names)
            {
                var image = Gpu.Render(ReferenceScenes.Get(name));
                var (flat, edge) = Snapshot.MatchReference(image.Pixels, image.Width, image.Height, BaselinePath(name), output, name,
                    new SnapshotTolerance(255, 255));
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"{name}: flat {flat}, edge {edge} (tolerances {Flat}, {s_edgeTolerance[name]}){(flat > Flat || edge > s_edgeTolerance[name] ? "  OVER" : "")}");
            }
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static string BaselinePath(string name) => System.IO.Path.Combine(ReferenceScenes.BaselineDirectory, name + ".png");

    private static string OutputDirectory([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "Snapshots");
}
