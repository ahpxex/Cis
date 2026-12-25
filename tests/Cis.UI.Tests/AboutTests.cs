using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>
/// The window telling of the app (<see cref="Application.About"/>): the system's where it has one, else one the app
/// draws, opened from the menus the windows draw.
/// </summary>
public sealed class AboutTests
{
    private static readonly AboutInfo s_about = new()
    {
        Credits = "A place for what you think of.\nSet in Inter.",
        Copyright = "© 2026 Example",
        Website = new Uri("https://example.com/notes"),
    };

    private static AppSession Launch(out Application app, WindowMenuStyle menus = WindowMenuStyle.Titles, bool systemPanels = false, ColorScheme scheme = ColorScheme.Light, AboutInfo? about = null)
    {
        app = new Application(() => Window("Notes", size: new Size(420, 280), content: () => StackPanel(content: () =>
            TextBox(new Signal<string>(""), placeholder: "Title", autoFocus: true))))
        {
            About = about,
            Icon = Icon(),
            MenuBar = () =>
            {
                MenuItem("File", submenu: () => MenuItem("New"));
                ApplicationMenu(() => MenuItem("Settings…"));
            },
        };
        return AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions
            {
                HasSystemPanels = systemPanels,
                HasMenuBar = systemPanels,
                MenusInWindows = systemPanels ? WindowMenuStyle.None : menus,
                HandlerDrawsWindowButtons = true,
                HandlerDrawsTitleBars = menus == WindowMenuStyle.Button,
                ColorScheme = scheme,
                Identity = new AppIdentity("Notes", "1.4.0+3f2a", null),
            }, TestSystemFonts.SansWeights),
        });
    }

    /// <summary>A square of one color in a clear margin, as large as an app's icon is.</summary>
    private static Bitmap Icon()
    {
        const int Side = 512;
        var pixels = new byte[Side * Side * 4];
        for (var y = 64; y < Side - 64; y++)
        {
            for (var x = 64; x < Side - 64; x++)
            {
                var at = ((y * Side) + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (0xC8, 0x6E, 0x2D, 0xFF);
            }
        }
        return new Bitmap(Side, Side, pixels);
    }

    private static Window? About(AppSession ui) => ui.Windows.SingleOrDefault(w => w.Title == "About Notes");

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void Where_the_system_has_no_about_window_the_app_draws_it_from_its_menu(ColorScheme scheme)
    {
        using var ui = Launch(out var app, scheme: scheme, about: s_about);
        ui.GetByRole(AccessibilityRole.MenuBar).GetByRole(AccessibilityRole.MenuItem, "File").Click();
        // The app's commands in its first menu, About last.
        Expect(ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem)).ToHaveLabels("New", "Settings…", "About Notes");
        ui.GetByRole(AccessibilityRole.MenuItem, "About Notes").Click();
        ui.Frames();
        var about = About(ui);
        Assert.NotNull(about);
        Assert.Same(ui.Window, about.Owner);
        ui.SwitchTo(about);
        // The version the user knows, not the commit it was built from.
        Expect(ui.GetByText("Version 1.4.0")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "OK")).ToBeFocused();
        Expect(ui).ToHaveNoLayoutProblems();
        Expect(ui).ToMatchScreenshot($"about-window-{scheme.ToString().ToLowerInvariant()}");
        ui.GetByRole(AccessibilityRole.Link, "example.com/notes").Click();
        Assert.Equal(s_about.Website, Assert.Single(ui.Platform.OpenedUrls));

        // Asked for again, the one open comes forward.
        Assert.True(app.ShowAbout());
        Assert.Same(about, About(ui));
        ui.Press(Key.Escape);
        Assert.Null(About(ui));
    }

    [Fact]
    public void The_main_menu_button_has_about_only_once_the_app_says_what_it_is()
    {
        using var ui = Launch(out var app, WindowMenuStyle.Button);
        var items = ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem);
        ui.GetByRole(AccessibilityRole.MenuButton, "Main Menu").Click();
        Expect(items).ToHaveLabels("New", "Settings…");
        app.About = new AboutInfo { Name = "Notes Pro" };
        Expect(items).ToHaveLabels("New", "Settings…", "About Notes Pro");
        ui.Press(Key.Escape);
        // One without anything said is the name and version alone.
        app.About = null;
        Assert.True(app.ShowAbout());
        ui.Frames();
        ui.SwitchTo(About(ui)!);
        ui.Press(Key.Enter);
        Assert.Null(About(ui));
    }

    [Fact]
    public void The_systems_about_window_says_what_the_app_said()
    {
        using var ui = Launch(out var app, systemPanels: true, about: s_about);
        var panel = ui.Platform.AboutPanel!;
        Assert.Same(s_about, panel.Info);
        Assert.True(app.ShowAbout());
        Assert.Same(s_about, panel.Shown);
        Assert.Single(ui.Windows);
        app.About = s_about with { Copyright = "" };
        Assert.Equal("", panel.Info.Copyright);
        app.About = null;
        Assert.Equal(new AboutInfo(), panel.Info);
        Assert.False(new Application().ShowAbout());
    }
}
