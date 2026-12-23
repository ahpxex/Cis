using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>
/// The app's menu bar as one button beside the window's own, where the platform's apps have a main menu
/// (<see cref="WindowMenuStyle.Button"/>, Linux): where the button is, what its menu holds, its keys, and how it gives
/// way to a placed one, to modals and to full screen.
/// </summary>
public sealed class WindowMenuButtonTests
{
    private const float Strip = 36;

    /// <summary>How the desktop frames a window: Cis draws its title bar (GNOME), or the system does (KDE).</summary>
    private static HeadlessOptions Options(bool drawsTitleBars = true) => TestSystemFonts.With(new HeadlessOptions
    {
        HasMenuBar = false,
        MenusInWindows = WindowMenuStyle.Button,
        HandlerDrawsTitleBars = drawsTitleBars,
        HandlerDrawsWindowButtons = true,
        OverlayTitleBarHeight = Strip,
    });

    /// <summary>A notes app: a text box with focus, and a menu bar with File, Edit, View and Window, and a command in the application menu.</summary>
    private sealed class NotesApp
    {
        public readonly Signal<string> Text = new("");
        public readonly Signal<bool> ShowsSidebar = new(true);
        public readonly Signal<bool> ShowsView = new(true);
        public readonly Signal<bool> Asking = new(false);
        public readonly List<string> Log = new();
        public int LostFocus;

        public NotesApp(TitleBarStyle titleBar = TitleBarStyle.Standard, bool placesBar = false, MenuBarVisibility menuBar = MenuBarVisibility.Automatic, string title = "Notes")
        {
            App = new Application(() => Window(title, size: new Size(500, 300), titleBar: titleBar, menuBar: menuBar, content: () =>
                StackPanel(content: () =>
                {
                    if (placesBar) AppMenuBar(height: 30);
                    TextBox(Text, autoFocus: true, width: 200, onLostFocus: () => LostFocus++);
                    Confirm(Asking, "Discard the note?");
                })));
            App.MenuBar = () =>
            {
                ApplicationMenu(() => MenuItem("About Notes", onClick: () => Log.Add("about")));
                MenuItem("File", submenu: () =>
                {
                    MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N), onClick: () => Log.Add("new"));
                    MenuItem("Recent", submenu: () => MenuItem("Shopping", onClick: () => Log.Add("shopping")));
                });
                EditMenu();
                MenuItem("View", visible: ShowsView, submenu: () => MenuItem("Show Sidebar", isChecked: ShowsSidebar, onClick: () => ShowsSidebar.Value = !ShowsSidebar.Value));
                WindowMenu();
            };
        }

        public Application App { get; }
    }

    private static AppSession Launch(NotesApp app, bool drawsTitleBars = true) =>
        AppSession.Launch(app.App, new AppSessionOptions { Platform = Options(drawsTitleBars) });

    private static Locator MainMenu(AppSession ui) => ui.GetByRole(AccessibilityRole.MenuButton, "Main Menu");

    private static Locator Items(AppSession ui) => ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem);

    private static Locator Item(AppSession ui, string text) => ui.GetByRole(AccessibilityRole.MenuItem, text);

    [Theory]
    [InlineData(TitleBarStyle.Standard)]
    [InlineData(TitleBarStyle.Overlay)]
    public void One_button_is_in_the_title_bar_just_before_the_windows_buttons_and_takes_no_row(TitleBarStyle titleBar)
    {
        var app = new NotesApp(titleBar);
        using var ui = Launch(app);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        var button = ui.Driver.Find("Main Menu", AccessibilityRole.MenuButton).Bounds;
        var minimize = ui.Driver.Find("Minimize", AccessibilityRole.Button).Bounds;
        Assert.InRange(minimize.X - button.Right, 0, 8);
        Assert.True(button.Y >= 0 && button.Bottom <= Strip);
        Assert.Equal(0, ui.Window.MenuBarBand);
        // Standard, the title bar Cis draws is added to the content's size; overlaid, it is over the content.
        Assert.Equal(new Size(500, titleBar == TitleBarStyle.Standard ? 300 + Strip : 300), ui.View.Metrics.Size);
        IViewHandler handler = ui.Window;
        // The button uses presses; the strip beside it moves the window.
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(button.Center));
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(button.X - 20, 10)));
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void It_opens_a_menu_of_the_apps_menus_and_what_is_chosen_runs_with_focus_which_never_left()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var box = ui.GetByRole(AccessibilityRole.TextField);
        Expect(box).ToBeFocused();

        MainMenu(ui).Click();
        // The app's menus in order, without the platform's Edit and Window; then the application menu's commands.
        Expect(Items(ui)).ToHaveLabels("File", "View", "About Notes");
        Item(ui, "File").Click();
        Item(ui, "New").Click();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        MainMenu(ui).Click();
        Item(ui, "File").Click();
        Item(ui, "Recent").Click();
        Item(ui, "Shopping").Click();
        MainMenu(ui).Click();
        Item(ui, "About Notes").Click();
        Assert.Equal(["new", "shopping", "about"], app.Log);
        Expect(box).ToBeFocused();
        Assert.Equal(0, app.LostFocus);

        // A press on it while its menu is open only closes it.
        MainMenu(ui).Click();
        Expect(Item(ui, "View")).ToBeVisible();
        ui.Driver.Click(ui.Driver.Find("Main Menu", AccessibilityRole.MenuButton).Bounds.Center);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Assert.False(ui.Window.OwnMenuBar!.IsActive);
        Expect(box).ToBeFocused();
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void An_app_with_one_menu_has_its_commands_in_the_main_menu_itself()
    {
        var app = new NotesApp();
        app.ShowsView.Value = false;
        using var ui = Launch(app);
        MainMenu(ui).Click();
        Expect(Items(ui)).ToHaveLabels("New", "Recent", "About Notes");
    }

    [Fact]
    public void F10_opens_and_closes_it_Alt_does_nothing_and_the_commands_keys_work()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        ui.Press(Key.F10);
        ui.Frames();
        Expect(Item(ui, "File")).ToBeFocused();
        ui.Press(Key.F10);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        ui.Press(Key.F10);
        ui.Press(Key.ArrowRight);
        ui.Frames();
        Expect(Item(ui, "New")).ToBeFocused();
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToBeFocused();

        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        Assert.False(ui.Press(Key.F, KeyModifiers.Alt));
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        ui.Press(Key.N, KeyModifiers.Control);
        Assert.Equal(["new"], app.Log);
        Assert.Equal(0, app.LostFocus);
    }

    [Fact]
    public void An_app_with_no_commands_of_its_own_has_no_button()
    {
        var app = new NotesApp();
        app.App.MenuBar = () =>
        {
            EditMenu();
            WindowMenu();
        };
        using var ui = Launch(app);
        Expect(MainMenu(ui)).ToHaveCount(0);
        // One command in the application menu is enough: there is nowhere else to choose it.
        app.App.MenuBar = () =>
        {
            ApplicationMenu(() => MenuItem("Check for Updates…"));
            EditMenu();
        };
        MainMenu(ui).Click();
        Expect(Items(ui)).ToHaveLabels("Check for Updates…");
    }

    [Fact]
    public void A_placed_bar_hides_where_the_window_has_the_button_and_is_the_button_where_the_window_hides_its_own()
    {
        var app = new NotesApp(TitleBarStyle.Overlay, placesBar: true);
        using var ui = Launch(app);
        Expect(MainMenu(ui)).ToHaveCount(1);
        Assert.NotNull(ui.Window.OwnMenuBar);

        ui.Step("hide the window's own", () => ui.Window.MenuBarVisibility = MenuBarVisibility.Hidden);
        ui.Frames();
        Assert.Null(ui.Window.OwnMenuBar);
        Expect(MainMenu(ui)).ToHaveCount(1);
        Assert.True(ui.Driver.Find("Main Menu", AccessibilityRole.MenuButton).Bounds.Y >= Strip);
        ui.Press(Key.F10);
        Expect(Item(ui, "File")).ToBeVisible();
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void Under_a_title_bar_the_system_draws_it_is_at_the_end_of_a_row_unless_the_app_places_it()
    {
        using (var ui = Launch(new NotesApp(), drawsTitleBars: false))
        {
            var band = WindowMenuBar.BandHeight(ui.Window.Theme, ui.Window.TextScale);
            Assert.Equal(band, ui.Window.MenuBarBand);
            Assert.Equal(band, ui.Window.ContentArea.Y);
            Assert.Equal(new Size(500, 300 + band), ui.View.Metrics.Size);
            var button = ui.Driver.Find("Main Menu", AccessibilityRole.MenuButton).Bounds;
            Assert.InRange(500 - button.Right, 0, 8);
            Assert.True(button.Bottom <= band);
            MainMenu(ui).Click();
            Expect(Items(ui)).ToHaveLabels("File", "View", "About Notes");
            Expect(ui).ToHaveNoLayoutProblems();
        }
        using (var ui = Launch(new NotesApp(placesBar: true), drawsTitleBars: false))
        {
            Assert.Null(ui.Window.OwnMenuBar);
            Assert.Equal(0, ui.Window.MenuBarBand);
            Expect(MainMenu(ui)).ToHaveCount(1);
        }
    }

    [Theory]
    [InlineData(TitleBarStyle.Standard)]
    [InlineData(TitleBarStyle.Overlay)]
    public void In_full_screen_with_no_title_bar_it_is_in_a_row_until_the_window_leaves(TitleBarStyle titleBar)
    {
        var app = new NotesApp(titleBar);
        using var ui = Launch(app);
        var size = ui.View.Metrics.Size;
        ui.Step("full screen", () => ui.Window.SetFullScreen(true));
        ui.Frames();
        Assert.True(ui.Window.MenuBarBand > 0);
        Assert.Equal(ui.Window.MenuBarBand, ui.Window.ContentArea.Y);
        MainMenu(ui).Click();
        Expect(Item(ui, "File")).ToBeVisible();
        ui.Press(Key.Escape);
        ui.Step("leave it", () => ui.Window.SetFullScreen(false));
        ui.Frames();
        Assert.Equal(0, ui.Window.MenuBarBand);
        Assert.Equal(size, ui.View.Metrics.Size);
        Expect(MainMenu(ui)).ToHaveCount(1);
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void Under_a_dialog_it_is_inert_and_not_read()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        app.Asking.Value = true;
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Discard the note?")).ToBeVisible();
        Expect(MainMenu(ui)).ToHaveCount(0);
        ui.Press(Key.F10);
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        ui.Press(Key.Escape);
        Expect(MainMenu(ui)).ToHaveCount(1);
    }

    [Fact]
    public void Over_a_page_the_other_of_light_and_dark_it_is_drawn_in_that()
    {
        var app = new NotesApp(TitleBarStyle.Overlay);
        using var ui = Launch(app);
        ui.Step("a dark page under the strip", () => ui.Window.Appearance = ColorScheme.Dark);
        ui.Frames();
        Assert.Equal(ColorScheme.Dark, ui.Window.OwnMenuBar!.Theme.ColorScheme);
        // In a row of its own it is on the window's background, so in the window's theme.
        ui.Step("full screen", () => ui.Window.SetFullScreen(true));
        ui.Frames();
        Assert.Equal(ColorScheme.Light, ui.Window.OwnMenuBar!.Theme.ColorScheme);
        ui.Step("leave it", () => ui.Window.SetFullScreen(false));
        ui.Frames();
        Assert.Equal(ColorScheme.Dark, ui.Window.OwnMenuBar!.Theme.ColorScheme);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void It_draws_in_the_title_bar_with_its_menu_open(string scheme)
    {
        var app = new NotesApp(title: "A title long enough to give way to the button and the window's own");
        using var ui = Launch(app);
        ui.Window.Theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        MainMenu(ui).Click();
        ui.Settle();
        Expect(ui).ToMatchScreenshot($"window-menu-button-{scheme}");
    }

    [Fact]
    public void It_draws_in_a_row_of_its_own()
    {
        using var ui = Launch(new NotesApp(), drawsTitleBars: false);
        ui.Settle();
        Expect(ui).ToMatchScreenshot("window-menu-button-row");
    }
}
