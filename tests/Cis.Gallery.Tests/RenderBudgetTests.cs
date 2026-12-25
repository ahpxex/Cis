using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform.Headless;
using Cis.Rendering.Software;
using Cis.Testing;
using Cis.Text;
using Cis.UI;

namespace Cis.Gallery.Tests;

/// <summary>
/// Tests that time work or measure the process's memory, and so must not run alongside others: the collection keeps
/// this assembly's other tests off, and the <c>Category=Timed</c> trait, of those that time work, lets a run keep other
/// test assemblies off too (CI times them in a step of their own, one assembly at a time).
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
    /// <summary>
    /// Each page's budget in milliseconds: about four times the fastest redraw measured on an M5 Pro (most pages 1.1 to
    /// 2.5 ms; the split view's and drawer's large translucent panes 3.2 and 4.2, the drawing 4.6, and the images 6.1 and
    /// the video's pictures about 5, which the CPU renderer samples pixel by pixel, as it does the color pickers' gradients,
    /// 5.6; the video page measured 8.0 ms where the images measured 9.8 on the same busy machine), the room the budget
    /// of the single page before them had (4.9 ms against 20) for slower machines such as CI's. On the slowest
    /// of those so far the middle page took 0.68 of its budget, where 0.25 to 0.55 is usual; the sound and cursor pages
    /// went over theirs there and the list page came near (0.91), all three below four times as measured on the M5 Pro
    /// (1.6, 1.9 and 2.6 ms), so theirs were raised. Each page has its own,
    /// so a page that gets slower is caught however light it is next to the others; a page without one fails
    /// <see cref="Every_page_has_a_budget"/>.
    /// </summary>
    private static readonly Dictionary<GalleryPage, double> s_budgets = new()
    {
        [GalleryPage.Label] = 7,
        [GalleryPage.Link] = 6,
        [GalleryPage.Icon] = 7,
        [GalleryPage.Badge] = 6,
        [GalleryPage.Image] = 25,
        [GalleryPage.Button] = 6,
        [GalleryPage.ToggleButton] = 6,
        [GalleryPage.CheckBox] = 5,
        [GalleryPage.RadioButton] = 5,
        [GalleryPage.SegmentedControl] = 7,
        [GalleryPage.TextBox] = 9,
        [GalleryPage.SearchBox] = 9,
        [GalleryPage.NumberBox] = 6,
        [GalleryPage.ComboBox] = 6,
        [GalleryPage.Slider] = 6,
        [GalleryPage.SwatchPicker] = 6,
        [GalleryPage.ColorPicker] = 24,
        [GalleryPage.FontPicker] = 8,
        [GalleryPage.Calendar] = 6,
        [GalleryPage.DatePicker] = 6,
        [GalleryPage.TimePicker] = 6,
        [GalleryPage.ListBox] = 8,
        [GalleryPage.Table] = 10,
        [GalleryPage.TreeView] = 6,
        [GalleryPage.NavigationList] = 6,
        [GalleryPage.Changes] = 6,
        [GalleryPage.List] = 9,
        [GalleryPage.Layout] = 6,
        [GalleryPage.SplitView] = 13,
        [GalleryPage.Separator] = 5,
        [GalleryPage.Expander] = 5,
        [GalleryPage.Tabs] = 8,
        [GalleryPage.Drawer] = 17,
        [GalleryPage.Toolbar] = 6,
        [GalleryPage.Card] = 7,
        [GalleryPage.Group] = 7,
        [GalleryPage.KeyValueList] = 6,
        [GalleryPage.PageHeader] = 6,
        [GalleryPage.EmptyState] = 7,
        [GalleryPage.Media] = 20,
        [GalleryPage.Sound] = 8,
        [GalleryPage.WebView] = 6,
        [GalleryPage.Devices] = 6,
        [GalleryPage.ProgressBar] = 5,
        [GalleryPage.ProgressRing] = 6,
        [GalleryPage.InfoBar] = 16,
        [GalleryPage.Toast] = 6,
        [GalleryPage.ToolTip] = 6,
        [GalleryPage.Popover] = 6,
        [GalleryPage.Menu] = 6,
        [GalleryPage.Dialog] = 6,
        [GalleryPage.AskFirst] = 6,
        [GalleryPage.Windows] = 6,
        [GalleryPage.Drawing] = 19,
        [GalleryPage.Cursor] = 9,
        [GalleryPage.Animation] = 6,
        [GalleryPage.DocumentReader] = 11,
    };

    public static TheoryData<GalleryPage, double> Pages
    {
        get
        {
            var pages = new TheoryData<GalleryPage, double>();
            foreach (var (page, budget) in s_budgets) pages.Add(page, budget);
            return pages;
        }
    }

    [Fact]
    public void Every_page_has_a_budget() => Assert.Equal(Enum.GetValues<GalleryPage>().Order(), s_budgets.Keys.Order());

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
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { Scale = scale }));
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
}
