using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;
using Cis.UI;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using static Cis.UI.Testing.Expectations;

[assembly: CisSessions]

namespace Cis.Gallery.Tests;

/// <summary>
/// The gallery on the headless platform, in the repository's test fonts: its smoke run end to end (which otherwise
/// needs a real window, and so an unlocked screen), what its pages allocate once warm, how they read to assistive
/// technology, and that switching pages lets go of the page before.
/// </summary>
/// <remarks>
/// The smoke run posts to the UI dispatcher, of which the process has one: its tests stay in this class, whose tests
/// run one at a time, and take the dispatcher only for as long as they run.
/// </remarks>
public class GalleryTests
{
    [Fact]
    public void The_smoke_run_scrolls_resizes_and_closes_the_window_with_every_frame_checked()
    {
        // Started just now, as the gallery's own process would have: within the start-up budget.
        var smoke = new SmokeTest(requireMetal: false) { ProcessStart = DateTime.Now };
        var (view, sizes) = RunSmoke(smoke);

        Assert.True(view.IsClosed);
        Assert.Equal(0, smoke.ExitCode);
        Assert.Equal([new Size(1000, 680), new Size(640, 480), new Size(1000, 680)], sizes);
        Assert.Equal(SmokeTest.Frames, view.FrameCount);
    }

    [Fact]
    public void A_run_whose_first_frame_was_shown_too_long_after_its_process_started_fails()
    {
        var smoke = new SmokeTest(requireMetal: false) { ProcessStart = DateTime.Now - GalleryRun.StartupBudget - TimeSpan.FromSeconds(1) };
        var (view, _) = RunSmoke(smoke);

        Assert.True(view.IsClosed);
        Assert.Equal(9, smoke.ExitCode);
    }

    /// <summary>Runs <paramref name="smoke"/> to its end; returns its window and the sizes the window had.</summary>
    private static (HeadlessView View, List<Size> Sizes) RunSmoke(SmokeTest smoke)
    {
        var platform = Platform(checkFrames: true, scale: 2);
        var app = new GalleryApp(smoke);
        platform.Launch(app);
        var view = platform.Views[^1];
        var sizes = new List<Size> { view.Metrics.Size };
        // The run asks for a frame every frame, posts its resizes and the close, and ends by closing the window.
        for (var i = 0; i < SmokeTest.Frames * 2 && !view.IsClosed; i++)
        {
            platform.AdvanceTime(platform.Options.RefreshInterval);
            platform.RenderFrames();
            LayoutChecks.CheckAll(app);
            if (view.Metrics.Size != sizes[^1]) sizes.Add(view.Metrics.Size);
        }
        return (view, sizes);
    }

    /// <remarks>
    /// The script reads values as en-US writes them (a progress bar's "100%", where the invariant culture a process
    /// started with LANG=C has writes "100 %"), so it runs in en-US whatever the machine's culture is.
    /// </remarks>
    [Fact]
    public void The_walk_script_goes_through_every_page_through_the_automation_server() => TestCultures.In("en-US", () =>
    {
        using var ui = AppSession.Launch(new GalleryApp(null), new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2 }) });
        var output = Directory.CreateTempSubdirectory("cis-gallery-walk-").FullName;
        try
        {
            var replies = ui.RunScript(Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"), new Dictionary<string, string> { ["OUT"] = output });

            // Every command ran, the last closing the window; the screenshots are the window's pixels.
            Assert.Equal("close", replies[^1].Step.Words[0]);
            ui.WaitUntil(() => ui.View.IsClosed);
            var shots = Directory.GetFiles(output, "*.png");
            Assert.Equal(replies.Count(static r => r.Step.Words[0] == "screenshot"), shots.Length);
            var (width, height, _) = Png.Decode(File.ReadAllBytes(Path.Combine(output, "gallery-small.png")));
            Assert.Equal((1280, 960), (width, height));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    });

    [Fact]
    public void The_soak_run_cycles_through_everything_and_finds_memory_bounded()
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

    [Fact]
    public void Scrolling_the_list_allocates_nothing_once_warm()
    {
        // At scale 1: rendering, which isn't what is measured, takes most of the time.
        var platform = Platform(checkFrames: false, scale: 1);
        var window = GalleryWindow.Create(new GalleryState(GalleryPage.List));
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        var told = 0;
        view.AccessibilityChanged += (_, _) => told++;
        // Laid out once, the list knows how far it can scroll.
        Frame(platform);
        var list = ElementSearch.Find<VirtualList>(window);
        // Rows take other items as the list scrolls, a few rows at a time and a screen at a time.
        void Scroll(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                if (!list.ScrollBy(0, i % 3 == 0 ? 600 : 37)) throw new InvalidOperationException("The list didn't scroll.");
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
        Assert.InRange(list.RowCount, 1, 20);
    }

    /// <summary>
    /// The progress bar page with its busy bar sweeping: once warm, a frame allocates nothing, and the bar asks for
    /// every frame by itself.
    /// </summary>
    [Fact]
    public void Sweeping_the_busy_bar_allocates_nothing_once_warm()
    {
        var platform = Platform(checkFrames: false, scale: 1);
        var state = new GalleryState(GalleryPage.ProgressBar);
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        for (var i = 0; i < 200; i++) Frame(platform);
        Assert.True(Assert.IsType<ProgressBar>(ElementSearch.TryFindLabeled(window, ProgressBarPage.BusyName)).IsIndeterminate);

        Allocations.SkipUnlessOptimized();
        var frameCount = view.FrameCount;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 120; i++) Frame(platform);
        }));
        Assert.True(view.FrameCount >= frameCount + 120);
    }

    /// <summary>
    /// The drawing page animating: once warm, a frame allocates nothing, the star turning every frame included (its
    /// mask, new every frame, is drawn without being kept, flattened and stroked in reused buffers).
    /// </summary>
    [Fact]
    public void Animating_the_drawing_allocates_nothing_once_warm()
    {
        var platform = Platform(checkFrames: false, scale: 1);
        var window = GalleryWindow.Create(new GalleryState(GalleryPage.Drawing));
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var clock = ElementSearch.Find<Clock>(window);
        for (var i = 0; i < 200; i++) Frame(platform);
        var time = clock.Time.Value;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 120; i++) Frame(platform);
        }));
        Assert.True(clock.Time.Value > time);
    }

    [Fact]
    public void Every_page_reads_to_assistive_technology_and_every_control_says_what_it_is_for()
    {
        var platform = Platform(checkFrames: true, scale: 1);
        var state = new GalleryState();
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        var tree = view.Accessibility!;
        foreach (var page in Enum.GetValues<GalleryPage>())
        {
            state.Page.Value = page;
            // The frame lays the page out; the check reads the tree after it.
            Frame(platform);
            var top = new List<IAccessibilityNode>();
            tree.GetChildren(top);
            var nodes = new List<IAccessibilityNode>();
            foreach (var node in top) Walk(node, nodes);

            Assert.Equal("Cis Gallery", top[0].Label);
            // The sidebar lists every page, the one shown chosen, and the page shown has its title.
            foreach (var each in Catalog.Pages)
            {
                Assert.Contains(nodes, n => n.Role == AccessibilityRole.ListItem && n.Label == each.Title &&
                    n.States.HasFlag(AccessibilityStates.Selected) == (each.Page == page));
            }
            Assert.Contains(nodes, n => n.Role == AccessibilityRole.Text && n.Label == Catalog.Of(page).Title);
            Assert.All(nodes.Where(n => s_namedRoles.Contains(n.Role)),
                n => Assert.False(string.IsNullOrEmpty(n.Label), $"a {n.Role} without a label on the {page} page"));
            switch (page)
            {
                case GalleryPage.CheckBox:
                    // The list's four and the round two; the switches read as switches.
                    Assert.Equal(6, nodes.Count(n => n.Role == AccessibilityRole.CheckBox));
                    Assert.Equal(3, nodes.Count(n => n.Role == AccessibilityRole.Switch));
                    break;
                case GalleryPage.RadioButton:
                    // One of the four chosen, besides the theme's two.
                    Assert.Equal(2, nodes.Count(n => n.Role == AccessibilityRole.RadioButton && n.States.HasFlag(AccessibilityStates.Checked)));
                    Assert.Equal(6, nodes.Count(n => n.Role == AccessibilityRole.RadioButton));
                    Assert.Contains(nodes, n => n is { Role: AccessibilityRole.RadioButton, Label: "By drone (not in your area)" } &&
                        n.States.HasFlag(AccessibilityStates.Disabled));
                    break;
                case GalleryPage.Slider:
                    // The level's slider and bar read the state's level.
                    var sliders = nodes.Where(n => n.Role == AccessibilityRole.Slider).ToList();
                    Assert.Equal(3, sliders.Count);
                    Assert.Equal(new AccessibilityRange(state.Level.Value, 0, 100) { SmallChange = 1, LargeChange = 10 }, sliders[0].Range);
                    var level = Assert.Single(nodes, n => n.Role == AccessibilityRole.ProgressIndicator);
                    Assert.Equal(new AccessibilityRange(state.Level.Value / 100, 0, 1), level.Range);
                    break;
                case GalleryPage.ProgressBar:
                    // The files copied read as the app writes them; the busy bar reads as busy, without a value.
                    var copying = Assert.Single(nodes, n => n.Role == AccessibilityRole.ProgressIndicator);
                    Assert.Equal("7 of 20 files", copying.Value);
                    Assert.Null(Assert.Single(nodes, n => n.Role == AccessibilityRole.BusyIndicator).Range);
                    break;
                case GalleryPage.Drawing:
                    Assert.Contains(nodes, n => n is { Role: AccessibilityRole.Image, Label: not null });
                    break;
                case GalleryPage.List:
                    var list = Assert.Single(nodes, n => n.Role == AccessibilityRole.List && n.Label == $"{ListPage.ItemCount:N0} items");
                    Assert.Equal(ListPage.ItemCount, list.ItemCount);
                    // Only the rows in view, besides the sidebar's pages.
                    Assert.InRange(nodes.Count(n => n.Role == AccessibilityRole.ListItem) - Catalog.Pages.Count, 1, 20);
                    break;
            }
        }

        // Pressed through assistive technology, a page's item in the sidebar shows its page, and the theme's Dark
        // switches the theme and reads as chosen.
        var all = new List<IAccessibilityNode>();
        var roots = new List<IAccessibilityNode>();
        tree.GetChildren(roots);
        foreach (var node in roots) Walk(node, all);
        Assert.True(all.Single(n => n.Role == AccessibilityRole.ListItem && n.Label == Catalog.Of(GalleryPage.TextBox).Title).Perform(AccessibilityActions.Press));
        Assert.Equal(GalleryPage.TextBox, state.Page.Value);
        var dark = Assert.Single(all, n => n.Role == AccessibilityRole.RadioButton && n.Label == "Dark");
        Assert.True(dark.Perform(AccessibilityActions.Press));
        Frame(platform);
        Assert.Same(Theme.Dark, window.Theme);
        Assert.True(dark.States.HasFlag(AccessibilityStates.Checked));
        Assert.Same(dark, tree.NodeAt(dark.Bounds.Center));
    }

    /// <summary>
    /// The gallery's light or dark theme follows what the user asks the system of contrast: more contrast in the theme
    /// chosen, a high contrast theme's colors whichever is chosen, and the chosen one again once the user asks for none.
    /// </summary>
    [Fact]
    public void The_gallery_takes_the_contrast_the_user_asks_for_in_the_theme_chosen()
    {
        var platform = Platform(checkFrames: false, scale: 1);
        var state = new GalleryState();
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        Frame(platform);
        var view = platform.Views[0];
        Assert.Same(Theme.Light, window.Theme);

        view.SetContrast(ContrastPreference.Increased);
        Frame(platform);
        Assert.Equal(Theme.Light.WithIncreasedContrast(), window.Theme);
        state.Dark.Value = true;
        Frame(platform);
        Assert.Equal(Theme.Dark.WithIncreasedContrast(), window.Theme);

        var black = ContrastThemes.Black;
        view.SetContrast(ContrastPreference.HighContrast(black));
        Frame(platform);
        Assert.Equal(Theme.HighContrast(black), window.Theme);
        state.Dark.Value = false;
        Frame(platform);
        Assert.Equal(Theme.HighContrast(black), window.Theme);

        view.SetContrast(ContrastPreference.Standard);
        Frame(platform);
        Assert.Same(Theme.Light, window.Theme);
        window.Close();
    }

    /// <summary>
    /// Switching pages disposes the page before with everything it made: its elements are collected once nothing
    /// shows them, so no binding of the state the pages share (the name, the animation) holds on to them. Every frame
    /// is checked meanwhile (damage, scenes, accessibility).
    /// </summary>
    [Fact]
    public void A_page_switched_away_from_leaves_nothing_behind()
    {
        var platform = Platform(checkFrames: true, scale: 1);
        var state = new GalleryState();
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var shown = VisitEveryPage(platform, window, state);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        // The text page shows again, made anew: what every visit before made is gone.
        var alive = shown.Where(p => p.Root.TryGetTarget(out _)).Select(p => p.Page).ToList();
        Assert.True(alive.Count == 0, $"pages still alive: {string.Join(", ", alive)}");
        GC.KeepAlive(window);
    }

    /// <summary>
    /// Every page tells of the system it runs on: on Windows Narrator and Ctrl, on Linux Orca and Ctrl, on a Mac
    /// VoiceOver and ⌘, never another's.
    /// </summary>
    [Theory]
    [InlineData(DescribedSystem.Mac)]
    [InlineData(DescribedSystem.Windows)]
    [InlineData(DescribedSystem.Linux)]
    public void Every_page_names_the_screen_reader_and_keys_of_the_system_it_runs_on(DescribedSystem system)
    {
        var mac = system == DescribedSystem.Mac;
        using var ui = AppSession.Launch(new GalleryApp(null), new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions
            {
                SystemNames = system switch
                {
                    DescribedSystem.Windows => SystemNames.Windows,
                    DescribedSystem.Linux => SystemNames.Gnome,
                    _ => SystemNames.MacOS,
                },
                KeyBindings = mac ? KeyBindingStyle.Apple : KeyBindingStyle.Pc,
                // The menu bar is the app's, in its windows, on Windows and Linux.
                HasMenuBar = mac,
                MenusInWindows = system switch
                {
                    DescribedSystem.Windows => WindowMenuStyle.Titles,
                    DescribedSystem.Linux => WindowMenuStyle.Button,
                    _ => WindowMenuStyle.None,
                },
            }),
        });
        string[] macs = ["VoiceOver", "VO-", "⌘", "Command-", "Control-click", "Option "];
        string[] others = system switch
        {
            DescribedSystem.Windows => [.. macs, "Orca", "AT-SPI"],
            DescribedSystem.Linux => [.. macs, "Narrator", "UI Automation", "Caps Lock+"],
            _ => ["Narrator", "Orca", "Ctrl with", "Ctrl+A", "Alt+Tab", "Alt with"],
        };
        var reader = system switch
        {
            DescribedSystem.Windows => "Narrator",
            DescribedSystem.Linux => "Orca",
            _ => "VoiceOver",
        };
        var named = false;
        foreach (var page in Catalog.Pages)
        {
            ui.GetByRole(AccessibilityRole.ListItem, page.Title).Click();
            var layout = ui.Window.DescribeLayout();
            foreach (var other in others) Assert.False(layout.Contains(other, StringComparison.Ordinal), $"{page.Title} tells of {other}:\n{layout}");
            named |= layout.Contains(reader, StringComparison.Ordinal);
        }
        Assert.True(named, "some page names the screen reader");
    }

    /// <summary>
    /// Every page, in both themes, at the sizes the runs give the gallery's main window: nothing spills out of what
    /// holds it, and no text runs past its label.
    /// </summary>
    [Fact]
    public void Every_page_lays_out_within_its_window_at_every_size_the_runs_use()
    {
        var platform = Platform(checkFrames: true, scale: 2);
        var state = new GalleryState(GalleryPage.Label);
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        var view = platform.Views[^1];
        foreach (var size in new Size[] { new(400, 300), new(640, 480), new(820, 560), new(1000, 680), new(1280, 820) })
        {
            view.Resize(size);
            foreach (var dark in new[] { false, true })
            {
                state.Dark.Value = dark;
                foreach (var page in Enum.GetValues<GalleryPage>())
                {
                    state.Page.Value = page;
                    platform.AdvanceTime(platform.Options.RefreshInterval);
                    platform.RenderFrames();
                    LayoutChecks.Check(window);
                }
            }
        }
    }

    /// <summary>
    /// Every page, in both themes, at the largest text size the user can ask for (Windows' 225%), in the window's
    /// default size and the smallest the runs give it: text grows, and what holds it makes room, nothing spilling out of
    /// it; and back at the standard size, every page lays out as it did before.
    /// </summary>
    [Fact]
    public void Every_page_lays_out_within_its_window_at_the_largest_text_size()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { Scale = 2, CheckDamage = true, CheckSceneLifetime = true }));
        var state = new GalleryState(GalleryPage.Label);
        var window = GalleryWindow.Create(state);
        var fonts = new FontLibrary(new SystemFontSource(platform.Fonts));
        // Listed up front: else the font picker lists them once its load off the UI thread comes back, which may be
        // after the first of the layouts compared and before the second.
        _ = fonts.GetFamilyNames();
        window.Open(platform, fonts);
        var view = platform.Views[^1];
        var standard = new Size(1280, 820);
        view.Resize(standard);
        var before = Enum.GetValues<GalleryPage>().ToDictionary(page => page, page => Show(page).DescribeLayout());

        view.SetTextScale(2.25f);
        var problems = new List<string>();
        foreach (var size in new Size[] { standard, new(820, 560) })
        {
            view.Resize(size);
            foreach (var dark in new[] { false, true })
            {
                state.Dark.Value = dark;
                foreach (var page in Enum.GetValues<GalleryPage>())
                {
                    if (Show(page).AuditLayout() is { Count: > 0 } found)
                    {
                        problems.Add($"{page} at {size}{(dark ? ", dark" : "")}:\n  " + string.Join("\n  ", found.Select(p => p.ToString())));
                    }
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));

        view.SetTextScale(1);
        view.Resize(standard);
        state.Dark.Value = false;
        foreach (var page in Enum.GetValues<GalleryPage>()) Assert.Equal(before[page], Show(page).DescribeLayout());
        window.Close();

        Window Show(GalleryPage page)
        {
            state.Page.Value = page;
            platform.AdvanceTime(platform.Options.RefreshInterval);
            platform.RenderFrames();
            return window;
        }
    }

    // Not inlined, so that no local of the test keeps a page alive.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<(GalleryPage Page, WeakReference<Element> Root)> VisitEveryPage(HeadlessPlatform platform, Window window, GalleryState state)
    {
        var shown = new List<(GalleryPage, WeakReference<Element>)>();
        for (var round = 0; round < 2; round++)
        {
            foreach (var page in Enum.GetValues<GalleryPage>())
            {
                state.Page.Value = page;
                // Each page's state changes while it shows, through what the pages share.
                state.Name.Value = $"Name {round}";
                state.Animating.Value = round == 0;
                state.Busy.Value = round == 0;
                state.Level.Value = 30 + round;
                Frame(platform);
                platform.AdvanceTime(platform.Options.RefreshInterval);
                platform.RenderFrames();
                // What a page opens over the window (a toast whose action reaches into the page, a dialog, a pop-over, a
                // menu) is still showing when the next page is chosen, the first time round.
                if (round == 0) OpenWhatThePageOpens(platform, window, page);
                // The page is what the switch built in the box beside the sidebar.
                var host = GalleryWindow.PageOf(window)!;
                shown.Add((page, new WeakReference<Element>(host.GetChild(0))));
            }
        }
        state.Page.Value = GalleryPage.Label;
        Frame(platform);
        return shown;
    }

    private static void OpenWhatThePageOpens(HeadlessPlatform platform, Window window, GalleryPage page)
    {
        var label = page switch
        {
            GalleryPage.Toast => "Delete Notes.txt",
            GalleryPage.Dialog => "Rename…",
            GalleryPage.Popover => "Filters…",
            GalleryPage.Menu => MenuPage.EditName,
            _ => null,
        };
        if (label is null) return;
        new WindowDriver(window).Click(label, page == GalleryPage.Menu ? AccessibilityRole.MenuButton : AccessibilityRole.Button);
        Frame(platform);
        var opened = page switch
        {
            GalleryPage.Toast => window.Toasts.Count == 1,
            GalleryPage.Dialog => new WindowDriver(window).Has(DialogPage.RenameTitle, AccessibilityRole.Dialog),
            GalleryPage.Popover => new WindowDriver(window).Has(PopoverPage.FiltersName, AccessibilityRole.Group),
            _ => new WindowDriver(window).Has("Copy", AccessibilityRole.MenuItem),
        };
        if (!opened) throw new InvalidOperationException($"Pressing “{label}” on the {page} page opened nothing.");
    }

    /// <summary>
    /// Resting the mouse on a button with a tip shows the tip, under the pointer, after a moment; and the tip is the
    /// button's help to assistive technology all along.
    /// </summary>
    [Fact]
    public void Resting_the_pointer_on_a_button_shows_its_tip()
    {
        var platform = Platform(checkFrames: true, scale: 2);
        var state = new GalleryState(GalleryPage.ToolTip);
        var window = GalleryWindow.Create(state);
        window.Open(platform, new FontLibrary(new SystemFontSource(platform.Fonts)));
        // Tips show only in the window with the keyboard, the one the user is in.
        platform.Views[^1].SetFocus(true);
        Frame(platform);
        var driver = new WindowDriver(window);
        var button = driver.Find(ToolTipPage.FirstName, AccessibilityRole.Button);
        Assert.Equal(ToolTipPage.FirstTip, button.Help);
        driver.MoveTo(driver.PointOn(button));
        Frame(platform);
        Assert.DoesNotContain(ToolTipPage.FirstTip, window.DescribeLayout(), StringComparison.Ordinal);
        platform.AdvanceTime(TimeSpan.FromSeconds(1));
        platform.RenderFrames();
        Assert.Contains(ToolTipPage.FirstTip, window.DescribeLayout(), StringComparison.Ordinal);
        LayoutChecks.Check(window);
    }

    /// <summary>The roles of what a user acts on or reads as a whole, each of which must say what it is for.</summary>
    private static readonly HashSet<AccessibilityRole> s_namedRoles =
    [
        AccessibilityRole.Button, AccessibilityRole.CheckBox, AccessibilityRole.RadioButton, AccessibilityRole.RadioGroup,
        AccessibilityRole.Switch, AccessibilityRole.ToggleButton, AccessibilityRole.PopUpButton, AccessibilityRole.MenuButton, AccessibilityRole.Link,
        AccessibilityRole.TextField, AccessibilityRole.TextArea, AccessibilityRole.List, AccessibilityRole.Image,
        AccessibilityRole.Slider, AccessibilityRole.ProgressIndicator, AccessibilityRole.BusyIndicator, AccessibilityRole.Splitter,
        AccessibilityRole.Tree, AccessibilityRole.Table, AccessibilityRole.TabGroup, AccessibilityRole.Tab,
        AccessibilityRole.Disclosure, AccessibilityRole.Toolbar, AccessibilityRole.SpinButton,
        AccessibilityRole.MenuItem,
    ];

    private static void Walk(IAccessibilityNode node, List<IAccessibilityNode> nodes)
    {
        nodes.Add(node);
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children) Walk(child, nodes);
    }

    private static void Frame(HeadlessPlatform platform)
    {
        platform.AdvanceTime(platform.Options.RefreshInterval);
        // Checked without an assertion, which may allocate: this runs inside the allocation measurements.
        if (platform.RenderFrames() != 1) throw new InvalidOperationException("The page didn't produce one frame.");
    }

    /// <summary>
    /// The catalogue lists every page once, under one of its groups, and every group has pages; so the sidebar, the
    /// runs and these tests, which all go by it, miss none.
    /// </summary>
    [Fact]
    public void The_catalogue_lists_every_page_once_under_a_group_of_its_own()
    {
        Assert.Equal(Enum.GetValues<GalleryPage>().Order(), Catalog.Pages.Select(p => p.Page).Order());
        Assert.All(Catalog.Pages, p => Assert.Contains(p.Group, Catalog.Groups));
        Assert.All(Catalog.Groups, g => Assert.Contains(Catalog.Pages, p => p.Group == g));
        // Listed by group, in the groups' order, as the sidebar shows them.
        var groups = Catalog.Groups.ToList();
        Assert.Equal(Catalog.Pages.OrderBy(p => groups.IndexOf(p.Group)).Select(p => p.Page), Catalog.Pages.Select(p => p.Page));
        Assert.Equal(Catalog.Pages.Count, Catalog.Pages.Select(p => p.Title).Distinct().Count());
        Assert.All(Catalog.Pages, p => Assert.NotEmpty(p.Controls));
    }

    /// <summary>
    /// The markup functions that aren't controls, and so are on no page of their own: what blocks are built with and
    /// read (the gallery uses them throughout), the grid's track lengths, and the window itself.
    /// </summary>
    private static readonly HashSet<string> s_notControls =
    [
        // Flow and state: what to build, and values that follow signals or the theme, the window or the block's life.
        "Show", "Switch", "Bind", "Themed", "UseTheme", "UseWindow", "Provide", "Use", "Load", "LoadPages", "OnCleanup",
        // A grid's track lengths, shown on the panels page as Grid.
        "Fill", "Auto",
        // The window the gallery itself is.
        "Window",
        // Where the platform's own menus and the app's commands go in the menu bar, outside any window: the gallery's
        // own menu bar places Edit and Window (GalleryApp), and ShellTests covers them all.
        "EditMenu", "WindowMenu", "ApplicationMenu",
    ];

    /// <summary>
    /// Every control function Cis.UI.Markup offers is shown on some page of the catalogue, by name; so a control
    /// added to the library without a page fails here. Read by reflection, which only this test does.
    /// </summary>
    [Fact]
    public void Every_control_function_has_a_page()
    {
        var functions = typeof(Markup).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(method => !method.IsSpecialName)
            .Select(method => method.Name)
            .Concat(typeof(Markup).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Select(property => property.Name))
            .ToHashSet();
        Assert.Subset(functions, s_notControls);
        var shown = Catalog.Pages.SelectMany(page => page.Controls).ToHashSet();
        var missing = functions.Except(shown).Except(s_notControls).Order().ToList();
        Assert.True(missing.Count == 0, $"control functions on no page: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Its_menu_bar_switches_the_theme_and_steps_through_the_pages_in_the_catalogues_order()
    {
        var platform = Platform(checkFrames: false, scale: 1);
        var app = new GalleryApp(null);
        platform.Launch(app);
        var bar = platform.MenuBar!;
        Assert.Equal(
            """
            [Edit menu]
            "View"
              "Dark Theme" Shift, Control+D
              ---
              "Previous Page" Control+BracketLeft (disabled)
              "Next Page" Control+BracketRight
            [Window menu]

            """, bar.Menus.Describe());

        bar.Find("View", "Next Page")!.Choose();
        Assert.Equal(Catalog.Pages[1].Page, app.State.Page.Value);
        Assert.True(bar.Find("View", "Previous Page")!.IsEnabled);
        bar.Find("View", "Previous Page")!.Choose();
        Assert.Equal(Catalog.Pages[0].Page, app.State.Page.Value);
        app.State.Page.Value = Catalog.Pages[^1].Page;
        Assert.False(bar.Find("View", "Next Page")!.IsEnabled);

        bar.Find("View", "Dark Theme")!.Choose();
        Assert.True(app.State.Dark.Value);
        Assert.True(bar.Find("View", "Dark Theme")!.IsChecked);
        // The window's own theme control moves the check too.
        app.State.Dark.Value = false;
        Assert.False(bar.Find("View", "Dark Theme")!.IsChecked);
        app.Windows[0].Close();
    }

    [Fact]
    public void The_devices_page_follows_what_is_connected_and_reads_the_one_opened()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Devices;
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        var hid = ui.Platform.Hid!;
        Expect(ui.GetByText("No device is connected.")).ToBeVisible();
        var pad = new HidDevice("pad", 0x1234, 0x5678, "Macro pad") { Usages = [new HidUsage(0xFF00, 1)], MaxInputReport = 4 };
        ui.Step("the user connects two devices", () =>
        {
            hid.Connect(pad);
            hid.Connect(new HidDevice("keys", 1, 2, "Keyboard") { Usages = [new HidUsage(HidUsage.GenericDesktopPage, 6)] });
        });
        Expect(ui.GetByRole(AccessibilityRole.Button, "Open Keyboard")).Not.ToBeEnabled();
        ui.GetByRole(AccessibilityRole.Button, "Open Macro pad").Click();
        Expect(ui.GetByText("Listening to Macro pad. No report yet.")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Close Macro pad")).ToBeVisible();
        ui.Step("the device sends a report", () => hid.Connections[0].SendFromDevice(2, [0xCA, 0xFE]));
        Expect(ui.GetByText("Listening to Macro pad. Report 2: CAFE")).ToBeVisible();
        ui.Step("the user unplugs it", () => hid.Disconnect(pad));
        Expect(ui.GetByText("The device “Macro pad” is no longer connected.")).ToBeVisible();
        Expect(ui.GetByText("Macro pad", LabelMatch.Exact)).Not.ToBeVisible();

        // Left open, it is closed with its page.
        ui.Step("the user connects it again", () => hid.Connect(pad));
        ui.GetByRole(AccessibilityRole.Button, "Open Macro pad").Click();
        Expect(ui.GetByText("Listening to Macro pad. No report yet.")).ToBeVisible();
        app.State.Page.Value = GalleryPage.Label;
        ui.Frames();
        Assert.Empty(hid.Connections);
    }

    [Fact]
    public void The_devices_page_shows_what_a_gamepad_holds_and_runs_its_motors()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Devices;
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        Expect(ui.GetByText("No gamepad is connected.")).ToBeVisible();
        HeadlessGamepad? pad = null;
        ui.Step("the user connects a gamepad", () => pad = ui.Platform.Gamepads!.Connect("Pad"));
        ui.Step("and holds a button", () => pad!.Press(GamepadButtons.South));
        Expect(ui.GetByText("South; sticks", LabelMatch.Prefix)).ToBeVisible();
        ui.GetByRole(AccessibilityRole.Button, "Rumble Pad").Click();
        Assert.Equal((0.6f, 0.4f, TimeSpan.FromMilliseconds(300)), pad!.LastRumble);
        ui.Step("and unplugs it", pad!.Disconnect);
        Expect(ui.GetByText("No gamepad is connected.")).ToBeVisible();
    }

    [Fact]
    public void The_sound_page_reads_a_text_word_by_word_and_plays_its_tone_on_the_device_chosen()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Sound;
        var speakers = new AudioOutputDevice("speakers", "Speakers", true);
        using var ui = AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions { AudioOutputs = [speakers, new AudioOutputDevice("headphones", "Headphones", false)] }),
        });
        void Shown(Locator locator)
        {
            locator.ScrollIntoView();
            Expect(locator).ToBeVisible();
        }
        // Nothing sounds by itself.
        var media = ui.Platform.Media!;
        Assert.Empty(media.OpenAudioOutputs);
        Assert.All(ui.Platform.Speech!.Speakers, s => Assert.Equal(SpeechState.Idle, s.State));

        ui.GetByLabel("Text to read").Fill("One two");
        ui.GetByRole(AccessibilityRole.Button, "Read").Click();
        ui.AdvanceTime(TimeSpan.Zero);
        var speaker = Assert.Single(ui.Platform.Speech.Speakers);
        Assert.Equal(("One two", new SpokenWord(0, 3)), (speaker.Text, speaker.Word));
        ui.GetByRole(AccessibilityRole.Button, "Pause Reading").Click();
        Assert.Equal(SpeechState.Paused, speaker.State);
        ui.GetByRole(AccessibilityRole.Button, "Go On Reading").Click();
        ui.AdvanceTime(HeadlessSpeech.WordTime * 3);
        Expect(ui.GetByText("Nothing is read.")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.PopUpButton, "Plays on").SelectOption("Headphones");
        ui.GetByRole(AccessibilityRole.Button, "Play the Tone").Click();
        var output = Assert.Single(media.OpenAudioOutputs);
        Assert.Equal("Headphones", output.Device?.Name);
        Assert.Contains(output.Pull(4800), sample => sample is > 0.05f and <= 0.1f);
        // The headphones go: the tone stops, saying so, and plays again where the system chooses.
        ui.Step("the user unplugs the headphones", () => media.SetAudioOutputs(speakers));
        Shown(ui.GetByText("“Headphones” was disconnected."));
        Expect(ui.GetByRole(AccessibilityRole.PopUpButton, "Plays on")).ToHaveValue("The system's choice");
        ui.GetByRole(AccessibilityRole.Button, "Play the Tone").Click();
        Shown(ui.GetByText("Playing."));
        app.State.Page.Value = GalleryPage.Label;
        ui.Frames();
        Assert.Empty(media.OpenAudioOutputs);
        Assert.Empty(ui.Platform.Speech.Speakers);
    }

    [Fact]
    public void The_video_page_shows_its_clip_in_the_systems_controls_only_when_asked_and_records_it()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Media;
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        void Shown(Locator locator)
        {
            locator.ScrollIntoView();
            Expect(locator).ToBeVisible();
        }
        var system = ui.Platform.NowPlaying!;
        Assert.Null(system.Shown);
        var toggle = ui.GetByRole(AccessibilityRole.Switch, MediaPage.SystemControlsName);
        toggle.ScrollIntoView();
        toggle.Click();
        Assert.Equal(MediaPage.VideoName, system.Shown?.Title);
        ui.Step("the user presses the play key", () => system.PressPlayPause());
        ui.AdvanceTime(TimeSpan.FromMilliseconds(100));
        Assert.Equal(NowPlayingState.Playing, system.Shown?.State);
        toggle.Click();
        Assert.Null(system.Shown);

        Assert.Empty(ui.Platform.Media!.VideoWriters);
        ui.GetByRole(AccessibilityRole.Button, "Record the Clip").Click();
        Shown(ui.GetByText("Recording the clip…"));
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        Assert.True(Assert.Single(ui.Platform.Media.VideoWriters).FramesWritten > 0);
        ui.GetByRole(AccessibilityRole.Button, "Finish").Click();
        Shown(ui.GetByText("Recorded 0:01 of the clip."));
        var file = new Uri(ui.Platform.Media.VideoWriters[0].Path);
        Assert.True(File.Exists(file.LocalPath));
        Assert.Contains(ui.Platform.Media.Players, p => p.Source == file);
        app.State.Page.Value = GalleryPage.Label;
        ui.Frames();
        ui.WaitUntil(() => !File.Exists(file.LocalPath));
    }

    [Fact]
    public void The_web_page_and_the_app_talk_and_a_picture_stands_in_under_a_dialog()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.WebView;
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        var web = Assert.Single(ui.Platform.WebViews!.Views);
        Assert.False(web.Options.KeepsData);
        ui.Step("the page loads", () => web.FinishLoading("Hello from a page"));
        Expect(ui.GetByText("Hello from a page")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Group, WebViewPage.PageName)).ToBeVisible();
        Assert.True(web.IsShown);

        ui.Step("its button is pressed", () => Assert.True(web.SendMessage("""{"name":"Ada","presses":2}""")));
        Expect(ui.GetByText("The page says: Ada, 2 times.")).ToBeVisible();
        ui.Step("it says what it never does", () => web.SendMessage("""{"name":3}"""));
        Expect(ui.GetByText("The page said something else.")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.Button, "Say Hello").Click();
        Assert.Equal(["\"Hello from Cis!\""], web.Messages);
        web.RunsScript = static _ => "\"Ada\"";
        ui.GetByRole(AccessibilityRole.Button, "Read the Name").Click();
        Expect(ui.GetByText("The script read: \"Ada\"")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.Button, "Ask over the Page…").Click();
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Is the page still there?")).ToBeVisible();
        ui.WaitUntil(() => !web.IsShown);
        ui.GetByRole(AccessibilityRole.Button, "It Is").Click();
        ui.WaitUntil(() => web.IsShown);

        // It goes with its page of the gallery.
        app.State.Page.Value = GalleryPage.Label;
        ui.Frames();
        Assert.True(web.IsDisposed);
    }

    [Fact]
    public void The_video_page_shows_the_camera_only_when_asked_and_asks_the_user_for_it_first()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Media;
        using var ui = AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions { UsageDescriptions = [PermissionKind.Camera] }),
        });
        var media = ui.Platform.Media!;
        // The page shows the clip, and no camera until the user asks for its preview.
        Expect(ui.GetByRole(AccessibilityRole.Image, MediaPage.VideoName)).ToBeVisible();
        Assert.Empty(media.CameraSessions);

        ui.GetByRole(AccessibilityRole.ToggleButton, "Show the Camera").Click();
        var why = ui.GetByText("hasn't allowed the app the camera", LabelMatch.Contains);
        why.ScrollIntoView();
        Expect(why).ToBeVisible();
        Assert.Empty(media.CameraSessions);
        ui.GetByRole(AccessibilityRole.Button, "Allow the Camera…").Click();
        Assert.Equal([PermissionKind.Camera], ui.Platform.Permissions!.Asking);
        ui.Step("the user allows the camera", () => ui.Platform.Permissions.Answer(PermissionKind.Camera, allow: true));
        var from = ui.GetByText("From the Headless Camera.");
        from.ScrollIntoView();
        Expect(from).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Allow the Camera…")).Not.ToBeVisible();
        Assert.Single(media.CameraSessions);

        ui.GetByRole(AccessibilityRole.ToggleButton, "Hide the Camera").Click();
        Assert.Empty(media.CameraSessions);
    }

    [Fact]
    public void The_window_has_the_clips_play_and_pause_under_its_preview_while_the_video_page_shows()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Media;
        using var ui = AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions { MediaSources = new Dictionary<Uri, HeadlessMediaSource> { [MediaPage.Clip] = new(TimeSpan.FromSeconds(3)) } }),
        });
        Expect(ui.GetByRole(AccessibilityRole.Button, MediaPage.PlayName)).ToBeEnabled();
        Assert.True(ui.View.PressThumbnailButton("Play"));
        ui.WaitUntil(() => ui.View.ThumbnailButtons is [{ ToolTip: "Pause" }]);
        Assert.True(ui.View.PressThumbnailButton("Pause"));
        ui.WaitUntil(() => ui.View.ThumbnailButtons is [{ ToolTip: "Play" }]);

        app.State.Page.Value = GalleryPage.Label;
        ui.Frames();
        Assert.Empty(ui.View.ThumbnailButtons);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_text_box_page_types_emoji_from_the_systems_panel_where_there_is_one(bool has)
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.TextBox;
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { SupportsEmojiPanel = has }) });
        var button = ui.GetByRole(AccessibilityRole.Button, "Emoji…");
        if (!has)
        {
            Expect(button).ToHaveCount(0);
            return;
        }
        button.Click();
        Assert.True(ui.View.IsEmojiPanelOpen);
        ui.Step("the user picks one", () => ui.View.PickEmoji("🎉"));
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Message")).ToHaveValue("🎉", LabelMatch.Contains);
    }

    [Fact]
    public void The_video_page_records_the_microphone_only_when_asked_after_the_user_allows_it_and_plays_it_back()
    {
        var app = new GalleryApp(null);
        app.State.Page.Value = GalleryPage.Media;
        var sources = new Dictionary<Uri, HeadlessMediaSource>();
        using var ui = AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions
            {
                UsageDescriptions = [PermissionKind.Microphone],
                MediaSources = sources,
            }),
        });
        var media = ui.Platform.Media!;
        // What the section shows, brought into view first: the page is taller than the window.
        void Shown(Locator locator)
        {
            locator.ScrollIntoView();
            Expect(locator).ToBeVisible();
        }
        // Nothing records until the user asks.
        var record = ui.GetByRole(AccessibilityRole.Button, "Record");
        Shown(ui.GetByText("Nothing recorded yet."));
        Assert.All(media.Recorders, r => Assert.Equal(RecorderState.Stopped, r.State));

        // Not allowed, it says why and asks nothing until the user presses the button that asks.
        record.Click();
        Shown(ui.GetByText("hasn't allowed the app the microphone", LabelMatch.Contains));
        Assert.Empty(ui.Platform.Permissions!.Asking);
        ui.GetByRole(AccessibilityRole.Button, "Allow the Microphone…").Click();
        Assert.Equal([PermissionKind.Microphone], ui.Platform.Permissions.Asking);
        ui.Step("the user allows the microphone", () => ui.Platform.Permissions.Answer(PermissionKind.Microphone, allow: true));
        Shown(ui.GetByText("Recording…"));
        Expect(ui.GetByRole(AccessibilityRole.Button, "Allow the Microphone…")).Not.ToBeVisible();
        Shown(ui.GetByRole(AccessibilityRole.ProgressIndicator, MediaPage.LevelName));

        ui.Step("two seconds pass", () => ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2)));
        ui.GetByRole(AccessibilityRole.Button, "Stop").Click();
        Shown(ui.GetByText("Recorded 0:02."));
        // In a folder of its own that nobody else on the computer can write in.
        var file = Assert.Single(media.Recorders, r => r.Path is not null).Path!;
        Assert.True(File.Exists(file));
        var folder = Path.GetDirectoryName(file)!;
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));

        // Played back: a recording is sound alone, to its end.
        sources[new Uri(file)] = new HeadlessMediaSource(TimeSpan.FromSeconds(2), HasVideo: false);
        ui.GetByRole(AccessibilityRole.Button, "Play the Recording").Click();
        Shown(ui.GetByRole(AccessibilityRole.Button, "Stop Playing"));
        var player = Assert.Single(media.Players, p => p.Source == new Uri(file));
        Assert.Null(player.VideoSize);
        ui.Step("the recording plays to its end", () => ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3)));
        Shown(ui.GetByRole(AccessibilityRole.Button, "Play the Recording"));

        // The page's recording goes with the page.
        app.State.Page.Value = GalleryPage.Button;
        ui.Frames();
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void It_shows_its_icon_while_it_runs_and_its_icon_files_read_as_macOS_reads_them()
    {
        var platform = Platform(checkFrames: false, scale: 1);
        var app = new GalleryApp(null);
        platform.Launch(app);
        var icon = Assert.IsType<Graphics.Bitmap>(platform.ApplicationIcon);
        var png = Path.Combine(AppContext.BaseDirectory, "AppIcon.png");
        Assert.Equal(Graphics.PngDecoder.Decode(File.ReadAllBytes(png)).Pixels.ToArray(), icon.Pixels.ToArray());
        app.Windows[0].Close();
        AppIconFiles.Check(Path.Combine(AppContext.BaseDirectory, "AppIcon.icns"), png);
    }

    [Fact]
    public void Its_icon_file_for_Windows_reads_as_Windows_reads_it() => AppIconFiles.CheckIco(Path.Combine(AppContext.BaseDirectory, "AppIcon.ico"));

    private static HeadlessPlatform Platform(bool checkFrames, float scale) => new(TestSystemFonts.With(new HeadlessOptions
    {
        Scale = scale,
        CheckDamage = checkFrames,
        CheckSceneLifetime = checkFrames,
        CheckAccessibility = checkFrames,
    }));
}
