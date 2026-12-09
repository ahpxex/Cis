using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Rendering.Software;
using Cis.Testing;
using Cis.Text;
using Cis.UI;

namespace Cis.Gallery.Tests;

/// <summary>Tests that time work, and so must not run alongside others.</summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>
/// The CPU renderer's budget for the gallery's whole window: what a Mac without a usable GPU draws when the window
/// is first shown, resized or scrolled a long way.
/// </summary>
[Collection(nameof(Timed))]
public class RenderBudgetTests(ITestOutputHelper output)
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    /// <summary>
    /// A full redraw of the gallery at 1000 x 680 at scale 2 (2000 x 1360 device pixels), with every mask the renderer
    /// caches already made, in a running app.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The JIT first compiles a method without optimizing it and recompiles it optimized only after some 30 calls, and
    /// <see cref="SoftwareRenderer.Render"/> runs once a frame: redraws before that take about three times as long. The
    /// warm-up is long enough for every method a redraw runs to be optimized, as in an app that has been showing a
    /// window for a second (and in a NativeAOT app from the first frame).
    /// </para>
    /// <para>
    /// The fastest of the timed redraws is held to the budget: it is the renderer's own cost, with the least of the
    /// machine's other work in it. Unoptimized builds take several times as long, so only optimized ones are timed.
    /// </para>
    /// </remarks>
    [Fact]
    public void A_full_redraw_of_the_gallery_at_scale_2_keeps_within_the_budget()
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        const double BudgetMilliseconds = 20;
        var size = new Size(1000, 680);
        var scene = GalleryScene(size, scale: 2);
        using var renderer = new SoftwareRenderer();
        for (var i = 0; i < 60; i++) renderer.Render(scene, size, 2, null);
        var times = new List<double>();
        var clock = new Stopwatch();
        for (var i = 0; i < 15; i++)
        {
            clock.Restart();
            renderer.Render(scene, size, 2, null);
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        var median = times[times.Count / 2];
        output.WriteLine($"Full redraw at scale 2: median {median:F1} ms, fastest {times[0]:F1} ms, slowest {times[^1]:F1} ms");
        Assert.True(times[0] < BudgetMilliseconds, $"The fastest full redraw took {times[0]:F1} ms, over the {BudgetMilliseconds} ms budget.");
    }

    /// <summary>The scene of the gallery's first frame at <paramref name="size"/> and <paramref name="scale"/>, recorded on the headless platform.</summary>
    private static Scene GalleryScene(Size size, float scale)
    {
        var platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [s_sans, s_arabic, s_cjk],
            InterfaceFont = s_sans,
            FallbackFonts = [s_arabic, s_cjk],
            Scale = scale,
        });
        // Still: the drawing is at the start of its animation.
        var window = Pages.GalleryWindow(animating: new Signal<bool>(false), size: size);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        Scene? produced = null;
        platform.Views[^1].FrameProduced += (scene, _) => produced = scene;
        platform.AdvanceTime(platform.Options.RefreshInterval);
        Assert.Equal(1, platform.RenderFrames());
        // No further frame is produced, so the scene stays as recorded.
        return produced!;
    }

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
