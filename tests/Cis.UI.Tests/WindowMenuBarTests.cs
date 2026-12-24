using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>
/// The app's menu bar drawn in each window where the platform puts it there (<see cref="IPlatform.MenusInWindows"/>,
/// as titles: Windows): its row or its place in the title bar, its menus, the pointer and the keyboard on it, the Edit menu, and
/// how it keeps out of the way of the content and of modals.
/// </summary>
public sealed class WindowMenuBarTests
{
    private static HeadlessOptions Options(bool drawsButtons = false) =>
        TestSystemFonts.With(new HeadlessOptions { HasMenuBar = false, MenusInWindows = WindowMenuStyle.Titles, HandlerDrawsWindowButtons = drawsButtons, OverlayTitleBarHeight = 32 });

    /// <summary>A notes app: a text box with focus, and a menu bar with File, Edit, View, Format and the platform's Window menu.</summary>
    private sealed class NotesApp
    {
        public readonly Signal<string> Text = new("");
        public readonly Signal<bool> ShowsSidebar = new(true);
        public readonly Signal<bool> ShowsDebug = new(false);
        public readonly Signal<bool> Asking = new(false);
        public readonly Signal<string> ViewTitle = new("View");
        public readonly List<string> Log = new();
        public int LostFocus;
        public int GotFocus;

        public readonly Signal<bool> PlacesBar = new(false);

        /// <param name="placesBar">Whether the content places the app's menu bar itself (<c>AppMenuBar()</c>), along its top, while <see cref="PlacesBar"/> says so.</param>
        public NotesApp(TitleBarStyle titleBar = TitleBarStyle.Standard, Size? size = null, SizeToContent sizeToContent = SizeToContent.None, Size? minSize = null,
            MenuBarVisibility menuBar = MenuBarVisibility.Automatic, bool placesBar = false)
        {
            PlacesBar.Value = placesBar;
            App = new Application(() => Window("Notes", size: size ?? new Size(500, 300), sizeToContent: sizeToContent, minSize: minSize, titleBar: titleBar, menuBar: menuBar,
                extendsIntoSafeArea: placesBar, content: () =>
                {
                    if (!placesBar)
                    {
                        Note();
                        return;
                    }
                    StackPanel(content: () =>
                    {
                        // Where the app draws its own title bar: the bar in its strip, the window's buttons clear of it.
                        Show(() => PlacesBar.Value, () => StackPanel(orientation: Orientation.Horizontal, height: 32, content: () => AppMenuBar()));
                        Note();
                    });
                }));
            App.MenuBar = () =>
            {
                ApplicationMenu(() => MenuItem("About Notes", onClick: () => Log.Add("about")));
                MenuItem("File", submenu: () =>
                {
                    MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N), onClick: () => Log.Add("new"));
                    MenuSeparator();
                    MenuItem("Recent", submenu: () => MenuItem("Shopping", onClick: () => Log.Add("shopping")));
                });
                EditMenu();
                MenuItem(ViewTitle, submenu: () => MenuItem("Show Sidebar", isChecked: ShowsSidebar, onClick: () => ShowsSidebar.Value = !ShowsSidebar.Value));
                Show(() => ShowsDebug.Value, () => MenuItem("Debug", submenu: () => MenuItem("Reload", onClick: () => Log.Add("reload"))));
                MenuItem("Format", submenu: () => MenuItem("Bold", onClick: () => Log.Add("bold")));
                WindowMenu();
            };
        }

        public Application App { get; }

        private void Note()
        {
            TextBox(Text, autoFocus: true, width: 200, onGotFocus: () => GotFocus++, onLostFocus: () => LostFocus++);
            Confirm(Asking, "Discard the note?");
        }
    }

    private static AppSession Launch(NotesApp app, bool drawsButtons = false) =>
        AppSession.Launch(app.App, new AppSessionOptions { Platform = Options(drawsButtons) });

    private static MenuBarStrip Strip(AppSession ui) => ui.Window.OwnMenuBar as MenuBarStrip ?? throw new InvalidOperationException("The window shows no menu bar.");

    private static Locator Title(AppSession ui, string text) => ui.GetByRole(AccessibilityRole.MenuBar).GetByRole(AccessibilityRole.MenuItem, text);

    private static Locator Item(AppSession ui, string text) => ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem, text);

    private static Point Middle(AppSession ui, string title) => ui.Driver.PointOn(ui.Driver.Find(title, AccessibilityRole.MenuItem));

    [Fact]
    public void A_standard_window_shows_the_apps_menus_in_a_row_above_its_content()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.MenuBar).GetByRole(AccessibilityRole.MenuItem)).ToHaveLabels("File", "Edit", "View", "Format");
        // The row is the theme's: a line of its text with room; the content is laid out below it, and the view grew by it.
        var band = MenuBarStrip.BandHeight(ui.Window.Theme, ui.Window.TextScale);
        Assert.Equal(band, ui.Window.MenuBarBand);
        Assert.Equal(band, ui.Window.ContentArea.Y);
        Assert.Equal(new Size(500, 300 + band), ui.View.Metrics.Size);
        Assert.True(ui.Window.Content!.Bounds.Y >= band);
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void A_drawn_menus_entries_show_their_icon_and_second_line()
    {
        var state = new Signal<string>("Not synced yet");
        var app = new Application(() => Window("Notes", size: new Size(500, 300), content: () => Label("Notes")))
        {
            MenuBar = () => MenuItem("File", submenu: () => MenuItem("Sync", icon: Icons.Check, subtitle: state)),
        };
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = Options() });
        Title(ui, "File").Click();
        Expect(Item(ui, "Sync, Not synced yet")).ToBeVisible();
        state.Value = "Synced at 9:41";
        Expect(Item(ui, "Sync, Synced at 9:41")).ToBeVisible();
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void The_row_grows_with_the_users_text_size_and_the_view_with_it()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var band = ui.Window.MenuBarBand;

        ui.Step("make text larger", () => ui.View.SetTextScale(1.5f));
        ui.Frames();
        var larger = MenuBarStrip.BandHeight(ui.Window.Theme, 1.5f);
        Assert.True(larger > band);
        Assert.Equal(MathF.Ceiling(larger * ui.Window.Scale) / ui.Window.Scale, ui.Window.MenuBarBand);
        Assert.Equal(ui.Window.MenuBarBand, ui.Window.ContentArea.Y);
        // The titles, at the larger size, still fit in it.
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void A_title_opens_its_menu_and_what_is_chosen_runs_with_focus_where_it_was_which_never_left()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var box = ui.GetByRole(AccessibilityRole.TextField);
        Expect(box).ToBeFocused();
        var (lost, got) = (app.LostFocus, app.GotFocus);

        Title(ui, "File").Click();
        Expect(Item(ui, "New")).ToBeVisible();
        Assert.Equal("File", Strip(ui).OpenTitle?.Text);
        Item(ui, "New").Click();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Assert.Equal(["new"], app.Log);
        Expect(box).ToBeFocused();
        // To the app, the text box had focus all along.
        Assert.Equal((lost, got), (app.LostFocus, app.GotFocus));

        // A submenu, and the app's commands at the end of the first menu, after a line.
        Title(ui, "File").Click();
        Expect(ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem)).ToHaveLabels("New", "Recent", "About Notes");
        Item(ui, "Recent").Click();
        ui.GetByRole(AccessibilityRole.MenuItem, "Shopping").Click();
        Assert.Equal(["new", "shopping"], app.Log);
        Expect(box).ToBeFocused();
        Assert.Equal((lost, got), (app.LostFocus, app.GotFocus));
    }

    [Fact]
    public void While_a_menu_is_open_the_pointer_on_another_title_opens_that_one_and_a_press_on_the_open_one_closes_it()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var (lost, got) = (app.LostFocus, app.GotFocus);
        Title(ui, "File").Click();
        Expect(Item(ui, "New")).ToBeVisible();

        ui.Driver.MoveTo(Middle(ui, "Edit"));
        ui.Frames();
        Expect(Item(ui, "Undo")).ToBeVisible();
        Expect(Item(ui, "New")).ToHaveCount(0);
        ui.Driver.MoveTo(Middle(ui, "View"));
        ui.Frames();
        Expect(Item(ui, "Show Sidebar")).ToBeVisible();
        Expect(Item(ui, "Show Sidebar")).ToBeChecked();

        // A press on another title opens it at once; on the open one, only closes it.
        ui.Driver.Click(Middle(ui, "Format"));
        ui.Frames();
        Expect(Item(ui, "Bold")).ToBeVisible();
        ui.Driver.Click(Middle(ui, "Format"));
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Assert.Null(Strip(ui).OpenTitle);
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToBeFocused();
        Assert.Equal((lost, got), (app.LostFocus, app.GotFocus));
    }

    [Fact]
    public void Alt_let_go_alone_moves_the_keyboard_to_the_bar_whose_keys_step_open_and_leave_it()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var box = ui.GetByRole(AccessibilityRole.TextField);
        var (lost, got) = (app.LostFocus, app.GotFocus);
        var strip = Strip(ui);

        Assert.False(strip.ShowsAccessKeys);
        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        ui.Frames();
        Assert.Equal("File", strip.SelectedTitle?.Text);
        Assert.True(strip.ShowsAccessKeys);
        Expect(box).ToBeFocused();
        ui.Press(Key.ArrowLeft);
        Assert.Equal("Format", strip.SelectedTitle?.Text);
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowRight);
        Assert.Equal("Edit", strip.SelectedTitle?.Text);
        ui.Press(Key.ArrowDown);
        ui.Frames();
        Expect(Item(ui, "Undo")).ToBeFocused();
        // Left and Right in the menu step to the menus beside it, as Right on an item with no submenu does.
        ui.Press(Key.ArrowRight);
        ui.Frames();
        Expect(Item(ui, "Show Sidebar")).ToBeFocused();
        ui.Press(Key.ArrowLeft);
        ui.Frames();
        Expect(Item(ui, "Undo")).ToBeFocused();
        // Escape goes back to the bar at the title; Escape again leaves it, focus where it was all along.
        ui.Press(Key.Escape);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Assert.Equal("Edit", strip.SelectedTitle?.Text);
        ui.Press(Key.Escape);
        Assert.Null(strip.SelectedTitle);
        Assert.False(strip.ShowsAccessKeys);
        ui.Type("hi");
        Expect(box).ToHaveValue("hi");
        Assert.Equal((lost, got), (app.LostFocus, app.GotFocus));

        // F10 does the same; a letter opens the title it is the access key of; any other key leaves and goes on.
        ui.Press(Key.F10);
        Assert.Equal("File", strip.SelectedTitle?.Text);
        ui.Press(Key.O);
        ui.Frames();
        Expect(Item(ui, "Bold")).ToBeFocused();
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        ui.Press(Key.F10);
        ui.Press(Key.Q);
        Assert.Equal("File", strip.SelectedTitle?.Text);
        ui.Press(Key.Tab);
        Assert.Null(strip.SelectedTitle);
        // Alt let go after another key isn't alone.
        ui.View.SendKey(new KeyEvent(KeyEventKind.Down, Key.AltLeft, Key.AltLeft, KeyModifiers.Alt, false, ui.Platform.Time));
        ui.Press(Key.ArrowLeft, KeyModifiers.Alt);
        ui.View.SendKey(new KeyEvent(KeyEventKind.Up, Key.AltLeft, Key.AltLeft, KeyModifiers.None, false, ui.Platform.Time));
        Assert.Null(strip.SelectedTitle);

        // Alt+Tab: Alt goes down here, the window loses the keyboard (its release goes to the other app), and coming
        // back, a release of Alt held since then isn't a tap; the cues Alt down showed went with the keyboard.
        ui.View.SendKey(new KeyEvent(KeyEventKind.Down, Key.AltLeft, Key.AltLeft, KeyModifiers.Alt, false, ui.Platform.Time));
        Assert.True(strip.ShowsAccessKeys);
        ui.Step("switch to another app", () => ui.View.SetFocus(false));
        Assert.False(strip.ShowsAccessKeys);
        ui.Step("come back", () => ui.View.SetFocus(true));
        ui.View.SendKey(new KeyEvent(KeyEventKind.Up, Key.AltLeft, Key.AltLeft, KeyModifiers.None, false, ui.Platform.Time));
        Assert.Null(strip.SelectedTitle);
        Assert.False(strip.ShowsAccessKeys);
        // The keyboard at the bar, or a menu of it open, as the window loses the keyboard: both end.
        ui.Press(Key.F10);
        Assert.Equal("File", strip.SelectedTitle?.Text);
        ui.Step("switch to another app", () => ui.View.SetFocus(false));
        Assert.Null(strip.SelectedTitle);
        Assert.False(strip.ShowsAccessKeys);
        ui.Step("come back", () => ui.View.SetFocus(true));
        ui.Press(Key.F, KeyModifiers.Alt);
        ui.Frames();
        Expect(Item(ui, "New")).ToBeFocused();
        ui.Step("switch to another app", () => ui.View.SetFocus(false));
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Assert.False(strip.IsActive);
        ui.Step("come back", () => ui.View.SetFocus(true));
        ui.Frames();
        // Focus is back where it was (the window's losing the keyboard told the box it lost focus, and coming back, got it).
        Expect(box).ToBeFocused();
    }

    [Fact]
    public void Access_keys_are_underlined_always_where_the_user_has_them_so_and_only_while_in_use_where_not()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var strip = Strip(ui);
        IEnumerable<int> Underlined() => strip.Titles.Where(t => t.IsVisible).Select(t => t.UnderlinedAccessKey);

        Assert.All(Underlined(), index => Assert.Equal(-1, index));
        ui.Step("underline access keys", () => ui.Platform.SetInputSettings(InputSettings.Default with { UnderlinesAccessKeys = true }));
        ui.Frames();
        Assert.True(strip.ShowsAccessKeys);
        Assert.All(Underlined(), index => Assert.True(index >= 0));
        // Using the bar and leaving it doesn't take them away; a title coming has its own underlined.
        ui.Press(Key.F10);
        ui.Press(Key.Escape);
        Assert.Null(strip.SelectedTitle);
        Assert.All(Underlined(), index => Assert.True(index >= 0));
        app.ShowsDebug.Value = true;
        ui.Frames();
        Assert.Equal(5, Underlined().Count(index => index >= 0));
        ui.Step("don't underline access keys", () => ui.Platform.SetInputSettings(InputSettings.Default));
        ui.Frames();
        Assert.False(strip.ShowsAccessKeys);
        Assert.All(Underlined(), index => Assert.Equal(-1, index));
    }

    [Fact]
    public void Alt_and_a_titles_access_key_opens_its_menu_each_title_having_its_first_letter_no_title_before_has()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var strip = Strip(ui);
        Assert.Equal(['F', 'E', 'V', 'O'], strip.Titles.Where(t => t.IsVisible).Select(t => t.AccessKey!.Value));
        Assert.True(ui.Press(Key.O, KeyModifiers.Alt));
        ui.Frames();
        Expect(Item(ui, "Bold")).ToBeFocused();
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        // A letter no title has is left alone; Control and Alt together (AltGr) is no access key.
        Assert.False(ui.Press(Key.Z, KeyModifiers.Alt));
        Assert.False(ui.Press(Key.F, KeyModifiers.Alt | KeyModifiers.Control));
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        // A title coming takes the first letter left to it.
        app.ShowsDebug.Value = true;
        ui.Frames();
        Assert.Equal(['F', 'E', 'V', 'D', 'O'], strip.Titles.Where(t => t.IsVisible).Select(t => t.AccessKey!.Value));
    }

    [Fact]
    public void The_bar_follows_the_apps_menus_their_titles_coming_going_and_changing()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        var titles = ui.GetByRole(AccessibilityRole.MenuBar).GetByRole(AccessibilityRole.MenuItem);
        app.ShowsDebug.Value = true;
        Expect(titles).ToHaveLabels("File", "Edit", "View", "Debug", "Format");
        app.ViewTitle.Value = "Look";
        Expect(titles).ToHaveLabels("File", "Edit", "Look", "Debug", "Format");
        Title(ui, "Debug").Click();
        Expect(Item(ui, "Reload")).ToBeVisible();
        // A menu going while open closes.
        app.ShowsDebug.Value = false;
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Expect(titles).ToHaveLabels("File", "Edit", "Look", "Format");
        // What an open menu's items show follows too.
        Title(ui, "Look").Click();
        Expect(Item(ui, "Show Sidebar")).ToBeChecked();
        app.ShowsSidebar.Value = false;
        Expect(Item(ui, "Show Sidebar")).Not.ToBeChecked();
        // Another menu coming leaves the open one open: the bar is the same, only a title more.
        var strip = Strip(ui);
        app.ShowsDebug.Value = true;
        Expect(titles).ToHaveLabels("File", "Edit", "Look", "Debug", "Format");
        Expect(Item(ui, "Show Sidebar")).ToBeVisible();
        Assert.Same(strip, Strip(ui));
        Assert.Equal("Look", strip.OpenTitle?.Text);
        // The app's menu bar built again (hot reload) closes the menu, and the bar shows the new one.
        app.App.MenuBar = () => MenuItem("Only", submenu: () => MenuItem("One"));
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        Expect(titles).ToHaveLabels("Only");
        // No menu bar: no row, and the content has the window.
        app.App.MenuBar = null;
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        ui.Frames();
        Assert.Equal(0, ui.Window.MenuBarBand);
        Assert.Equal(0, ui.Window.ContentArea.Y);
    }

    [Fact]
    public void The_Edit_menu_acts_on_the_text_being_edited_as_it_allows()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        ui.Type("hello");
        Title(ui, "Edit").Click();
        Expect(ui.GetByRole(AccessibilityRole.Menu).GetByRole(AccessibilityRole.MenuItem)).ToHaveLabels("Undo", "Redo", "Cut", "Copy", "Paste", "Select All");
        // Nothing selected: nothing to cut or copy.
        Expect(Item(ui, "Copy")).ToBeDisabled();
        Expect(Item(ui, "Select All")).Not.ToBeDisabled();
        Item(ui, "Select All").Click();
        Title(ui, "Edit").Click();
        Expect(Item(ui, "Copy")).Not.ToBeDisabled();
        Item(ui, "Cut").Click();
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToHaveValue("");
        Assert.Equal("hello", ui.Platform.Clipboard.Content.Text);
        Title(ui, "Edit").Click();
        Item(ui, "Paste").Click();
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToHaveValue("hello");
        Title(ui, "Edit").Click();
        Item(ui, "Undo").Click();
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToHaveValue("");
        Expect(ui.GetByRole(AccessibilityRole.TextField)).ToBeFocused();
    }

    [Fact]
    public void Under_a_dialog_the_bar_is_inert_disabled_and_not_read()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        app.Asking.Value = true;
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Discard the note?")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        var strip = Strip(ui);
        Assert.True(strip.IsInert);
        Assert.False(strip.IsEffectivelyEnabled);
        // Not hit, not reached by its keys.
        Assert.NotEqual(strip, ui.Window.HitTest(new Point(20, 10))?.Parent);
        Assert.False(ui.Press(Key.F, KeyModifiers.Alt));
        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        Assert.Null(strip.SelectedTitle);
        ui.Press(Key.Escape);
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Discard the note?")).ToHaveCount(0);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToBeVisible();
        Assert.False(strip.IsInert);
    }

    [Fact]
    public void Over_an_overlaid_title_bar_the_titles_are_in_its_strip_before_the_windows_buttons()
    {
        var app = new NotesApp(TitleBarStyle.Overlay, menuBar: MenuBarVisibility.Visible);
        using var ui = Launch(app, drawsButtons: true);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Assert.Equal(new Size(500, 300), ui.View.Metrics.Size);
        var file = ui.Driver.Find("File", AccessibilityRole.MenuItem);
        Assert.True(file.Bounds.Bottom <= 32 && file.Bounds.Y >= 0);
        IViewHandler handler = ui.Window;
        // The titles use presses; the strip around them moves the window still.
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(ui.Driver.PointOn(file)));
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(320, 10)));
        Assert.Equal(WindowRegion.CloseButton, handler.HitTestWindow(new Point(480, 10)));
        Title(ui, "File").Click();
        Expect(Item(ui, "New")).ToBeVisible();
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void The_sizes_the_window_asks_are_its_contents_the_row_added()
    {
        var app = new NotesApp(minSize: new Size(300, 200));
        using var ui = Launch(app);
        var band = ui.Window.MenuBarBand;
        Assert.Equal(new Size(300, 200 + band), ui.View.MinSize);
        ui.Window.MinSize = new Size(320, 220);
        Assert.Equal(new Size(320, 220 + band), ui.View.MinSize);

        var fitted = new NotesApp(sizeToContent: SizeToContent.Height);
        using var fit = Launch(fitted);
        Assert.Equal(fit.Window.Content!.DesiredSize.Height + fit.Window.MenuBarBand, fit.View.Metrics.Size.Height, 0.5f);
    }

    [Fact]
    public void Titles_that_dont_fit_are_put_away_and_the_more_title_opens_them()
    {
        var app = new NotesApp(size: new Size(130, 200));
        using var ui = AppSession.Launch(app.App, new AppSessionOptions { Platform = Options(), AuditLayout = false });
        var more = ui.GetByRole(AccessibilityRole.MenuItem, "More");
        Expect(more).ToBeVisible();
        var shown = Strip(ui).Titles.Where(t => t.IsVisible).Select(t => t.Text).ToList();
        Assert.NotEmpty(shown);
        Assert.Equal("File", shown[0]);
        Assert.DoesNotContain("Format", shown);
        more.Click();
        Expect(Item(ui, "Format")).ToBeVisible();
        Item(ui, "Format").Click();
        ui.GetByRole(AccessibilityRole.MenuItem, "Bold").Click();
        Assert.Equal(["bold"], app.Log);
        ui.Resize(new Size(500, 300));
        Expect(more).ToHaveCount(0);
        Expect(Title(ui, "Format")).ToBeVisible();
    }

    [Fact]
    public void Each_standard_window_of_its_own_shows_the_bar_and_secondary_windows_show_none()
    {
        var app = new NotesApp();
        using var ui = Launch(app);
        Window? second = null;
        Window? panel = null;
        Window? owned = null;
        Window? bare = null;
        ui.Step("open a second window, a panel, a window of the first's and one without a title bar", () =>
        {
            second = Window("Second", size: new Size(300, 200), content: () => Label("Two"));
            second.Open(app.App);
            panel = Window("Panel", size: new Size(200, 100), kind: WindowKind.Utility, content: () => Label("Tools"));
            panel.Open(app.App);
            owned = Window("Find", size: new Size(200, 100), content: () => Label("Find"));
            owned.Owner = ui.Window;
            owned.Open(app.App);
            bare = Window("Bare", size: new Size(200, 100), titleBar: TitleBarStyle.None, content: () => Label("Bare"));
            bare.Open(app.App);
        });
        ui.Frames();
        Assert.NotNull(second!.OwnMenuBar);
        // Secondary windows carry no menus, as on Windows; nor does a window whose app draws all of it.
        foreach (var window in new[] { panel!, owned!, bare! })
        {
            Assert.Null(window.OwnMenuBar);
            Assert.Equal(0, window.MenuBarBand);
        }
        // Both bars follow the app's menus.
        app.ViewTitle.Value = "Look";
        ui.Frames();
        Assert.Contains(((MenuBarStrip)second.OwnMenuBar!).Titles, t => t.Text == "Look");
        Assert.Contains(Strip(ui).Titles, t => t.Text == "Look");
        // A closed window's bar follows nothing more.
        var closed = second.OwnMenuBar!;
        ui.Step("close the second window", second.Close);
        ui.Frames();
        Assert.True(closed.IsDisposed);
        app.ViewTitle.Value = "View";
        ui.Frames();
        Assert.Contains(Strip(ui).Titles, t => t.Text == "View");
    }
    [Fact]
    public void An_overlaid_title_bars_window_draws_no_bar_of_its_own_and_the_commands_shortcuts_still_work()
    {
        var app = new NotesApp(TitleBarStyle.Overlay);
        using var ui = Launch(app, drawsButtons: true);
        // Its app draws the top of the window: nothing put there, and nothing read.
        Assert.Null(ui.Window.OwnMenuBar);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        IViewHandler handler = ui.Window;
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(20, 10)));
        // Alt and F10 find no bar, and the keys go on as they would.
        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        ui.Press(Key.F10);
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
        // The commands are the app's still: their shortcuts work.
        ui.Press(Key.N, KeyModifiers.Control);
        Assert.Equal(["new"], app.Log);
    }

    [Fact]
    public void A_hidden_bar_takes_no_row_and_the_window_follows_its_visibility_changing()
    {
        var app = new NotesApp(menuBar: MenuBarVisibility.Hidden);
        using var ui = Launch(app);
        Assert.Null(ui.Window.OwnMenuBar);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Assert.Equal(new Size(500, 300), ui.View.Metrics.Size);
        ui.Press(Key.N, KeyModifiers.Control);
        Assert.Equal(["new"], app.Log);

        ui.Step("show the bar", () => ui.Window.MenuBarVisibility = MenuBarVisibility.Automatic);
        ui.Frames();
        Expect(Title(ui, "File")).ToBeVisible();
        var band = MenuBarStrip.BandHeight(ui.Window.Theme, ui.Window.TextScale);
        Assert.Equal(band, ui.Window.MenuBarBand);
        Assert.Equal(band, ui.Window.ContentArea.Y);

        ui.Step("hide it again", () => ui.Window.MenuBarVisibility = MenuBarVisibility.Hidden);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void A_bar_the_app_places_in_its_title_bar_is_the_one_the_keyboard_and_pointer_reach_and_the_window_draws_none()
    {
        var app = new NotesApp(TitleBarStyle.Overlay, placesBar: true);
        using var ui = Launch(app, drawsButtons: true);
        Assert.Null(ui.Window.OwnMenuBar);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(1);
        var file = ui.Driver.Find("File", AccessibilityRole.MenuItem);
        Assert.True(file.Bounds.Bottom <= 32 && file.Bounds.Y >= 0);
        IViewHandler handler = ui.Window;
        // The titles use presses; beside them the strip moves the window still.
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(ui.Driver.PointOn(file)));
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(320, 10)));

        var box = ui.GetByRole(AccessibilityRole.TextField);
        Title(ui, "File").Click();
        Item(ui, "New").Click();
        Assert.Equal(["new"], app.Log);
        Expect(box).ToBeFocused();

        // Alt alone moves the keyboard to it; an access key opens a menu.
        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        var placed = (MenuBarStrip)ui.Window.KeyboardMenuBar!;
        Assert.Equal("File", placed.SelectedTitle?.Text);
        ui.Press(Key.Escape);
        Assert.Null(placed.SelectedTitle);
        ui.Press(Key.F, KeyModifiers.Alt);
        Expect(Item(ui, "New")).ToBeVisible();
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        Expect(box).ToBeFocused();

        // Under a dialog it is inert, as the window's own is.
        ui.Step("ask", () => app.Asking.Value = true);
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Discard the note?")).ToBeVisible();
        Assert.True(placed.IsInert);
        ui.Press(Key.Escape);
        Expect(ui.GetByRole(AccessibilityRole.Dialog, "Discard the note?")).ToHaveCount(0);
        Assert.False(placed.IsInert);
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void A_standard_window_draws_its_own_bar_only_while_the_content_places_none()
    {
        var app = new NotesApp(placesBar: true);
        using var ui = Launch(app);
        Assert.Null(ui.Window.OwnMenuBar);
        Assert.Equal(0, ui.Window.MenuBarBand);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(1);

        // The placed one goes: the window's own row comes back, under the title bar.
        ui.Step("take the placed bar away", () => app.PlacesBar.Value = false);
        ui.Frames();
        Assert.NotNull(ui.Window.OwnMenuBar);
        Assert.Equal(MenuBarStrip.BandHeight(ui.Window.Theme, ui.Window.TextScale), ui.Window.MenuBarBand);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(1);
        ui.Press(Key.AltLeft, KeyModifiers.Alt);
        Assert.Same(ui.Window.OwnMenuBar, ui.Window.KeyboardMenuBar);
        ui.Press(Key.Escape);

        ui.Step("place it again", () => app.PlacesBar.Value = true);
        ui.Frames();
        Assert.Null(ui.Window.OwnMenuBar);
        Assert.Equal(0, ui.Window.MenuBarBand);

        // Visible draws the window's own as well.
        ui.Step("ask for the window's own", () => ui.Window.MenuBarVisibility = MenuBarVisibility.Visible);
        ui.Frames();
        Assert.NotNull(ui.Window.OwnMenuBar);
        Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(2);
        Expect(ui).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void A_placed_bar_is_hidden_where_the_menu_bar_is_the_systems_and_where_the_app_has_no_menu_to_show()
    {
        // The menu bar along the top of the screen (macOS): the placed bar takes no room.
        var app = new NotesApp(placesBar: true);
        using (var ui = AppSession.Launch(app.App, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) }))
        {
            Expect(ui.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
            var row = ui.Window.Content!.Children[0];
            Assert.Equal(0, row.Children[0].DesiredSize.Height);
            Assert.False(row.Children[0].IsVisible);
        }

        // Commands only in the application menu: no title to show, so no bar, placed or the window's.
        var bare = new Application(() => Window("Bare", size: new Size(300, 200), content: () => StackPanel(content: () =>
        {
            AppMenuBar();
            Label("Nothing to show");
        })));
        bare.MenuBar = () => ApplicationMenu(() => MenuItem("About", onClick: () => { }));
        using var none = AppSession.Launch(bare, new AppSessionOptions { Platform = Options() });
        Expect(none.GetByRole(AccessibilityRole.MenuBar)).ToHaveCount(0);
        Assert.Null(none.Window.OwnMenuBar);
        Assert.Equal(0, none.Window.MenuBarBand);
        Assert.Equal(new Size(300, 200), none.View.Metrics.Size);
    }

    [Fact]
    public void The_bar_looks_like_a_row_of_titles_with_the_open_one_pressed_and_access_keys_under_the_keyboard()
    {
        var app = new NotesApp(size: new Size(360, 150));
        using (var ui = Launch(app))
        {
            Expect(ui).ToMatchScreenshot("menu-bar-row");
            Title(ui, "File").Click();
            Expect(Item(ui, "New")).ToBeVisible();
            Expect(ui).ToMatchScreenshot("menu-bar-open");
            ui.Press(Key.Escape);
            ui.Press(Key.Escape);
            Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
            // Alt alone: the keyboard on the row, the first title selected and every title's access key underlined.
            ui.Press(Key.AltLeft, KeyModifiers.Alt);
            Expect(ui).ToMatchScreenshot("menu-bar-keyboard");
        }

        // In the title bar, before the buttons the window draws.
        var overlay = new NotesApp(TitleBarStyle.Overlay, size: new Size(360, 150), menuBar: MenuBarVisibility.Visible);
        using var inTitleBar = Launch(overlay, drawsButtons: true);
        Expect(inTitleBar).ToMatchScreenshot("menu-bar-title-bar");
    }
}
