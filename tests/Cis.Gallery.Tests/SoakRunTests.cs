using Cis.Platform.Headless;

namespace Cis.Gallery.Tests;

/// <summary>
/// The gallery's soak run on the headless platform. It measures the memory of the whole process, so no other test may
/// run beside it: what the others held while it sampled was taken for the gallery's (150 MB in one sample, and a run
/// failed for the resident memory that came of it).
/// </summary>
[Collection(nameof(Timed))]
public class SoakRunTests
{
    [Fact]
    public void The_soak_run_cycles_through_everything_and_finds_memory_bounded()
    {
        var platform = GalleryTests.Platform(checkFrames: false, scale: 1);
        var soak = new SoakTest(SoakTest.MinCycles, requireMetal: false);
        platform.Launch(new GalleryApp(soak));
        var view = platform.Views[0];
        var sizes = new HashSet<Size> { view.Metrics.Size };
        // Views are only counted as they close, not kept: the run checks the closed ones are let go of.
        var open = new List<HeadlessView>();
        var closed = 0;
        for (var i = 0; i < soak.FrameCount * 2 && !view.IsClosed; i++)
        {
            platform.AdvanceTime(platform.Options.RefreshInterval);
            platform.RenderFrames();
            sizes.Add(view.Metrics.Size);
            foreach (var v in open.Where(v => !platform.Views.Contains(v)))
            {
                Assert.True(v.IsClosed && v.FrameCount > 0);
                closed++;
            }
            open.Clear();
            open.AddRange(platform.Views);
        }

        Assert.True(view.IsClosed);
        Assert.Equal(0, soak.ExitCode);
        Assert.Equal(soak.FrameCount, view.FrameCount);
        Assert.Equal(SoakTest.MinCycles, soak.Samples.Count);
        Assert.Equal(4, sizes.Count);
        // The second window opened four times a cycle, rendered, and closed, and then the gallery's.
        Assert.Equal((4 * SoakTest.MinCycles) + 1, closed);
    }
}
