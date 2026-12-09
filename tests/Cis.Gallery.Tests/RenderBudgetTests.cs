using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Rendering.Software;
using Cis.Testing;
using Cis.Text;
using Cis.UI;

namespace Cis.Gallery.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too (CI times them in a step of
/// their own, one assembly at a time).
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>
/// The CPU renderer's budget for the gallery's whole window, on each page: what a Mac without a usable GPU draws when
/// the window is first shown, resized, scrolled a long way, or switched to another page.
/// </summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class RenderBudgetTests(ITestOutputHelper output)
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    /// <summary>
    /// Each page and its budget: about four times the fastest redraw measured on an M5 Pro (Text 1.5 ms, Buttons 1.1,
    /// Sliders 1.1, Input 1.6, Layout 1.4, Drawing 4.1, List 3.0), the room the budget of the single page before them
    /// had (4.9 ms against 20) for slower machines such as CI's. Each page has its own, so a page that gets slower is caught
    /// however light it is next to the others.
    /// </summary>
    public static TheoryData<GalleryPage, double> Pages => new()
    {
        { GalleryPage.Text, 6 },
        { GalleryPage.Buttons, 5 },
        { GalleryPage.Sliders, 5 },
        { GalleryPage.Input, 7 },
        { GalleryPage.Layout, 6 },
        { GalleryPage.Drawing, 17 },
        { GalleryPage.List, 12 },
    };

    /// <summary>
    /// A full redraw of each of the gallery's pages at 1000 x 680 at scale 2 (2000 x 1360 device pixels), with every
    /// mask the renderer caches already made, in a running app.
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
    [Theory]
    [MemberData(nameof(Pages))]
    public void A_full_redraw_of_a_gallery_page_at_scale_2_keeps_within_the_budget(GalleryPage page, double budgetMilliseconds)
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        var size = new Size(1000, 680);
        var scene = GalleryScene(page, size, scale: 2);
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
        output.WriteLine($"Full redraw of the {page} page at scale 2: median {median:F1} ms, fastest {times[0]:F1} ms, slowest {times[^1]:F1} ms");
        Assert.True(times[0] < budgetMilliseconds, $"The fastest full redraw took {times[0]:F1} ms, over the {budgetMilliseconds} ms budget.");
    }

    /// <summary>The scene of the first frame of the gallery showing <paramref name="page"/> at <paramref name="size"/> and <paramref name="scale"/>, recorded on the headless platform.</summary>
    private static Scene GalleryScene(GalleryPage page, Size size, float scale)
    {
        var platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [s_sans, s_arabic, s_cjk],
            InterfaceFont = s_sans,
            FallbackFonts = [s_arabic, s_cjk],
            Scale = scale,
        });
        // Still: the drawing is at the start of its animation, and the busy bar doesn't sweep.
        var state = new GalleryState(page);
        state.Animating.Value = false;
        state.Busy.Value = false;
        var window = GalleryWindow.Create(state, size: size);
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
