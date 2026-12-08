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
        // Laid out once, the list knows how far it can scroll.
        Frame(platform);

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
        var frameCount = view.FrameCount;
        Assert.Equal(0, Allocations.Measure(() => Scroll(120)));
        Assert.True(view.FrameCount >= frameCount + 120);
        Assert.InRange(page.List.RowCount, 1, 20);

        animate = true;
        window.RequestFrame();
        for (var i = 0; i < 200; i++) Frame(platform);
        var time = page.Canvas.Time.Value;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 120; i++) Frame(platform);
        }));
        Assert.True(page.Canvas.Time.Value > time);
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
    });

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
