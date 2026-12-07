using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// The CPU renderer is the reference: it reproduces the baselines of <see cref="ReferenceScenes"/> (within a level of
/// rounding) and is the renderer that writes them. See <see cref="Snapshot"/> for how to update them.
/// </summary>
public class SnapshotTests
{
    public static TheoryData<string> Names => [.. ReferenceScenes.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public void Reference_scene_matches_its_baseline(string name)
    {
        var scene = ReferenceScenes.Get(name);
        using var renderer = new SoftwareRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene.Record(), scene.Size, scene.Scale, null));
        Snapshot.MatchIn(ReferenceScenes.BaselineDirectory, renderer.Pixels, renderer.PixelWidth, renderer.PixelHeight, name);
    }
}
