using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;
using Cis.Threading;
using Cis.UI;

namespace Cis.Gallery.Tests;

/// <summary>
/// The gallery on the headless platform, in the repository's test fonts: its smoke run end to end (which otherwise
/// needs a real window, and so an unlocked screen), and what its page allocates once warm.
/// </summary>
/// <remarks>
/// The smoke run posts to the UI dispatcher, of which the process has one: its tests stay in this class, whose tests
/// run one at a time, and take the dispatcher only for as long as they run.
/// </remarks>
public class GalleryTests
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    [Fact]
    public void The_smoke_run_scrolls_resizes_and_closes_the_window_with_every_frame_checked()
    {
        // The dispatcher becomes the thread's synchronization context, and resetting it leaves none: the test runner's
        // own is put back after.
        var context = SynchronizationContext.Current;
        Dispatcher.InitializeUIThread(new Dispatcher(() => { }));
        try
        {
            var platform = Platform(checkFrames: true, scale: 2);
            var smoke = new SmokeTest(requireMetal: false);
            platform.Launch(new GalleryApp(smoke));
            var view = platform.Views[^1];
            var sizes = new List<Size> { view.Metrics.Size };
            // The run asks for a frame every frame, posts its resizes and the close, and ends by closing the window.
            for (var i = 0; i < SmokeTest.Frames * 2 && !view.IsClosed; i++)
            {
                platform.AdvanceTime(platform.Options.RefreshInterval);
                platform.RenderFrames();
                Dispatcher.UIThread.RunPending();
                if (view.Metrics.Size != sizes[^1]) sizes.Add(view.Metrics.Size);
            }

            Assert.True(view.IsClosed);
            Assert.Equal(0, smoke.ExitCode);
            Assert.Equal([new Size(1000, 680), new Size(640, 480), new Size(1000, 680)], sizes);
            Assert.Equal(SmokeTest.Frames, view.FrameCount);
        }
        finally
        {
            Dispatcher.ResetUIThread();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    [Fact]
    public void The_soak_run_cycles_through_everything_and_finds_memory_bounded()
    {
        var context = SynchronizationContext.Current;
        Dispatcher.InitializeUIThread(new Dispatcher(() => { }));
        try
        {
            var platform = Platform(checkFrames: false, scale: 1);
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
                Dispatcher.UIThread.RunPending();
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
        finally
        {
            Dispatcher.ResetUIThread();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    [Fact]
    public void Scrolling_the_list_and_animating_the_drawing_allocate_nothing_once_warm()
    {
        // At scale 1: rendering, which isn't what is measured, takes most of the time.
        var platform = Platform(checkFrames: false, scale: 1);
        var window = new Window { InitialSize = new Size(1000, 680) };
        var page = new GalleryPage(window);
        window.Content = page.Root;
        var animate = false;
        window.Rendering += timing =>
        {
            if (animate && page.Advance(timing.TargetTime)) window.RequestFrame();
        };
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        var told = 0;
        view.AccessibilityChanged += (_, _) => told++;
        // Laid out once, the list knows how far it can scroll.
        Frame(platform);

        animate = true;
        window.RequestFrame();
        for (var i = 0; i < 200; i++) Frame(platform);
        var time = page.Canvas.Time.Value;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 120; i++) Frame(platform);
        }));
        Assert.True(page.Canvas.Time.Value > time);
        animate = false;

        // Rows take other items as the list scrolls, a few rows at a time and a screen at a time.
        void Scroll(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                if (!page.List.ScrollBy(0, i % 3 == 0 ? 600 : 37)) throw new InvalidOperationException("The list didn't scroll.");
                Frame(platform);
            }
        }
        Scroll(400);

        // Nothing read the accessibility tree, so none of it was made or told.
        Assert.Equal(0, window.AccessibilityNodesMade);
        Assert.Equal(0, told);

        // The rows' new items are set in text, which reads the text engine's tables.
        Allocations.SkipUnlessOptimized();
        var frameCount = view.FrameCount;
        Assert.Equal(0, Allocations.Measure(() => Scroll(120)));
        Assert.True(view.FrameCount >= frameCount + 120);
        Assert.InRange(page.List.RowCount, 1, 20);
    }

    [Fact]
    public void Every_part_of_the_page_reads_to_assistive_technology()
    {
        var platform = Platform(checkFrames: true, scale: 1);
        var window = new Window { InitialSize = new Size(1000, 680) };
        var page = new GalleryPage(window);
        window.Content = page.Root;
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        // The first frame lays out; the check reads the tree after it.
        Frame(platform);
        var nodes = new List<IAccessibilityNode>();
        void Walk(IAccessibilityNode node)
        {
            nodes.Add(node);
            var children = new List<IAccessibilityNode>();
            node.GetChildren(children);
            foreach (var child in children) Walk(child);
        }
        var tree = view.Accessibility!;
        var top = new List<IAccessibilityNode>();
        tree.GetChildren(top);
        foreach (var node in top) Walk(node);

        Assert.Equal("Cis Gallery", top[0].Label);
        Assert.Contains(nodes, n => n is { Role: AccessibilityRole.Image, Label: not null });
        // Every control says what it is for.
        Assert.All(nodes.Where(n => n.Role is AccessibilityRole.Button or AccessibilityRole.TextField or AccessibilityRole.TextArea or AccessibilityRole.List),
            n => Assert.False(string.IsNullOrEmpty(n.Label), $"a {n.Role} without a label"));
        var list = Assert.Single(nodes, n => n.Role == AccessibilityRole.List);
        Assert.Equal(GalleryPage.ItemCount, list.ItemCount);
        Assert.InRange(nodes.Count(n => n.Role == AccessibilityRole.ListItem), 1, 20);

        // Pressed through assistive technology, the theme button switches the theme and reads its new label.
        var theme = Assert.Single(nodes, n => n.Label == "Dark theme");
        Assert.True(theme.Perform(AccessibilityActions.Press));
        Frame(platform);
        Assert.Same(Theme.Dark, window.Theme);
        Assert.Equal("Light theme", theme.Label);
        Assert.Same(theme, tree.NodeAt(theme.Bounds.Center));
    }

    private static void Frame(HeadlessPlatform platform)
    {
        platform.AdvanceTime(platform.Options.RefreshInterval);
        // Checked without an assertion, which may allocate: this runs inside the allocation measurements.
        if (platform.RenderFrames() != 1) throw new InvalidOperationException("The page didn't produce one frame.");
    }

    private static HeadlessPlatform Platform(bool checkFrames, float scale) => new(new HeadlessOptions
    {
        Fonts = [s_sans, s_arabic, s_cjk],
        InterfaceFont = s_sans,
        FallbackFonts = [s_arabic, s_cjk],
        Scale = scale,
        CheckDamage = checkFrames,
        CheckSceneLifetime = checkFrames,
        CheckAccessibility = checkFrames,
    });

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
