using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Tabs: a bar of them, and a view that shows the chosen one's page.</summary>
public class TabTests
{
    private enum Pane
    {
        General,
        Appearance,
        Advanced,
    }

    private sealed class Settings
    {
        public readonly Signal<Pane> Pane = new(TabTests.Pane.General);
        public readonly Signal<string> Name = new("");
        public readonly Dictionary<Pane, int> Built = [];
    }

    private static UIHarness MakeSettings(Settings app, Theme? theme = null, bool checkFrames = true, float width = 420)
    {
        void Page(Pane pane, Content content)
        {
            TabItem(app.Pane, pane, pane.ToString(), content: () =>
            {
                app.Built[pane] = app.Built.GetValueOrDefault(pane) + 1;
                StackPanel(padding: 16, spacing: 8, content: content);
            });
        }
        var ui = new UIHarness(Window("Tabs", size: new Size(width, 220), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            TabView(accessibilityLabel: "Settings", content: () =>
            {
                Page(Pane.General, () => TextBox(app.Name, accessibilityLabel: "Name"));
                Page(Pane.Appearance, () => Label("Colors and fonts"));
                Page(Pane.Advanced, () => Label("Logs and caches"));
            })), checkFrames: checkFrames);
        ui.Frames();
        return ui;
    }

    private static string FocusedName(UIHarness ui) => ui.Window.FocusedElement?.ResolveAccessibilityLabel() ?? "nothing";

    private static bool Chosen(IAccessibilityNode tab) => tab.States.HasFlag(AccessibilityStates.Selected);

    [Fact]
    public void A_view_shows_the_chosen_tab_s_page_built_the_first_time_and_kept_while_another_shows()
    {
        var app = new Settings();
        using var ui = MakeSettings(app);
        var group = ui.Driver.Find("Settings", AccessibilityRole.TabGroup);
        var children = new List<IAccessibilityNode>();
        group.GetChildren(children);
        Assert.Equal(["General", "Appearance", "Advanced"], children.Select(n => n.Label));
        Assert.All(children, tab => Assert.Equal(AccessibilityRole.Tab, tab.Role));
        Assert.True(Chosen(children[0]));
        Assert.Equal([Pane.General], app.Built.Keys);
        ui.Driver.Click(ui.Driver.Find("Name", AccessibilityRole.TextField));
        ui.Driver.Type("Ada");

        ui.Driver.Click(ui.Driver.Find("Appearance", AccessibilityRole.Tab));
        ui.Frames();
        Assert.Equal(Pane.Appearance, app.Pane.Value);
        Assert.True(ui.Driver.Has("Colors and fonts", AccessibilityRole.Text));
        Assert.False(ui.Driver.Has("Name", AccessibilityRole.TextField));
        Assert.True(Chosen(ui.Driver.Find("Appearance", AccessibilityRole.Tab)));
        Assert.False(Chosen(ui.Driver.Find("General", AccessibilityRole.Tab)));

        // Back: the page as it was left, not built again.
        app.Pane.Value = Pane.General;
        ui.Frames();
        Assert.Equal(1, app.Built[Pane.General]);
        Assert.Equal(1, app.Built[Pane.Appearance]);
        Assert.Equal("Ada", app.Name.Value);
        Assert.True(ui.Driver.Has("Name", AccessibilityRole.TextField));
        Assert.False(app.Built.ContainsKey(Pane.Advanced));
    }

    [Fact]
    public void The_bar_is_one_stop_for_Tab_whose_arrows_Home_and_End_choose_tabs()
    {
        var app = new Settings();
        using var ui = MakeSettings(app);
        ui.Press(Key.Tab);
        Assert.Equal("Settings", FocusedName(ui));
        ui.Press(Key.ArrowRight);
        Assert.Equal(Pane.Appearance, app.Pane.Value);
        ui.Press(Key.End);
        Assert.Equal(Pane.Advanced, app.Pane.Value);
        ui.Press(Key.ArrowRight);
        Assert.Equal(Pane.Advanced, app.Pane.Value);
        ui.Press(Key.Home);
        Assert.Equal(Pane.General, app.Pane.Value);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(Pane.General, app.Pane.Value);
        // Focus stayed on the bar; the next stop is in the page.
        Assert.Equal("Settings", FocusedName(ui));
        ui.Press(Key.Tab);
        Assert.Equal("Name", FocusedName(ui));
        // Assistive technology presses a tab to choose it.
        Assert.True(ui.Driver.Find("Advanced", AccessibilityRole.Tab).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(Pane.Advanced, app.Pane.Value);
    }

    private sealed class Editor
    {
        public readonly ReactiveList<string> Documents = new(["Notes", "Plan", "Draft", "Todo"]);
        public readonly Signal<string> Shown = new("Plan");
        public readonly List<string> Closed = [];
    }

    private static UIHarness MakeEditor(Editor app, float width = 460)
    {
        var ui = new UIHarness(Window("Documents", size: new Size(width, 200), content: () =>
            TabView(accessibilityLabel: "Documents", content: () =>
                For(app.Documents, name => TabItem(app.Shown, name, name, icon: Icons.Bookmark,
                    onClose: () =>
                    {
                        app.Closed.Add(name);
                        app.Documents.Remove(name);
                    },
                    content: () => Label($"The text of {name}", margin: 16))))));
        ui.Frames();
        return ui;
    }

    [Fact]
    public void Closing_the_chosen_tab_hands_the_choice_to_its_neighbor_first_and_its_page_goes_with_it()
    {
        var app = new Editor();
        using var ui = MakeEditor(app);
        var view = (TabView)ui.Window.Content!;
        var planPage = view.ShownPage!;
        // Only the chosen tab (and the one under the pointer) shows its close button.
        Assert.True(ui.Driver.Has("Close Plan", AccessibilityRole.Button));
        Assert.False(ui.Driver.Has("Close Notes", AccessibilityRole.Button));

        ui.Driver.Click(ui.Driver.Find("Close Plan", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(["Plan"], app.Closed);
        Assert.Equal("Draft", app.Shown.Value);
        Assert.True(planPage.IsDisposed);
        Assert.True(ui.Driver.Has("The text of Draft", AccessibilityRole.Text));

        // Delete, from the bar: at the end, the choice goes back to the one before.
        ui.Press(Key.Tab);
        ui.Press(Key.End);
        Assert.Equal("Todo", app.Shown.Value);
        ui.Press(Key.Delete);
        ui.Frames();
        Assert.Equal(["Plan", "Todo"], app.Closed);
        Assert.Equal("Draft", app.Shown.Value);
        Assert.Equal("Documents", FocusedName(ui));

        // A middle click closes a tab not chosen, leaving the choice.
        // (The driver's mouse has two buttons; the middle one is sent as it is given.)
        var notes = ui.Driver.PointOn(ui.Driver.Find("Notes", AccessibilityRole.Tab));
        ui.Pointer(PointerEventKind.Down, notes.X, notes.Y, PointerButtons.Middle, PointerButtons.Middle);
        ui.Pointer(PointerEventKind.Up, notes.X, notes.Y, PointerButtons.None, PointerButtons.Middle);
        ui.Frames();
        Assert.Equal(["Plan", "Todo", "Notes"], app.Closed);
        Assert.Equal("Draft", app.Shown.Value);
        // The pointer over a tab not chosen shows its close button.
        app.Documents.Add("Later");
        ui.Frames();
        ui.Driver.MoveTo(ui.Driver.PointOn(ui.Driver.Find("Later", AccessibilityRole.Tab)));
        ui.Frames();
        Assert.True(ui.Driver.Has("Close Later", AccessibilityRole.Button));
    }

    /// <summary>Given a read and a write, choosing a tab goes through the write, and the page shown follows the read.</summary>
    [Fact]
    public void Given_a_read_and_a_write_choosing_a_tab_goes_through_the_app()
    {
        var chosen = new Signal<int>(0);
        var written = new List<int>();
        var shown = new Binding<int>(() => chosen.Value, tab =>
        {
            written.Add(tab);
            chosen.Value = tab;
        });
        using var ui = new UIHarness(Window("Tabs", size: new Size(300, 160), content: () => TabView(accessibilityLabel: "Pages", content: () =>
        {
            TabItem(shown, 0, "First", content: () => Label("The first page"));
            TabItem(shown, 1, "Second", content: () => Label("The second page"));
        })));
        ui.Frames();
        ui.Driver.Click("Second", AccessibilityRole.Tab);
        ui.Frames();
        Assert.Equal([1], written);
        Assert.True(ui.Driver.Has("The second page", AccessibilityRole.Text));
        chosen.Value = 0;
        ui.Frames();
        Assert.True(ui.Driver.Has("The first page", AccessibilityRole.Text));
    }

    [Fact]
    public void A_tab_built_chosen_shows_its_page_alone_last_or_added_later()
    {
        // Alone in its view.
        var only = new Signal<int>(0);
        using (var ui = new UIHarness(Window("One", size: new Size(300, 160), content: () =>
            TabView(content: () => TabItem(only, 0, "Only", content: () => Label("The only page"))))))
        {
            ui.Frames();
            Assert.True(ui.Driver.Has("The only page", AccessibilityRole.Text));
        }

        // The last of several.
        var app = new Editor();
        app.Shown.Value = "Todo";
        using var editor = MakeEditor(app);
        Assert.True(editor.Driver.Has("The text of Todo", AccessibilityRole.Text));

        // Chosen before it is added.
        app.Shown.Value = "Later";
        app.Documents.Add("Later");
        editor.Frames();
        Assert.True(editor.Driver.Has("The text of Later", AccessibilityRole.Text));
    }

    [Fact]
    public void The_bar_reads_out_the_view_s_name_as_it_changes()
    {
        var name = new Signal<string>("Settings");
        var pane = new Signal<int>(0);
        using var ui = new UIHarness(Window("Tabs", size: new Size(300, 160), content: () =>
            TabView(accessibilityLabel: Bind(() => name.Value), content: () => TabItem(pane, 0, "One", content: () => Label("Page")))));
        ui.Frames();
        Assert.True(ui.Driver.Has("Settings", AccessibilityRole.TabGroup));
        name.Value = "Preferences";
        ui.Frames();
        Assert.True(ui.Driver.Has("Preferences", AccessibilityRole.TabGroup));
    }

    [Fact]
    public void Too_narrow_the_tabs_shrink_to_their_least_and_then_the_bar_scrolls_keeping_the_chosen_one_in_view()
    {
        var app = new Editor();
        foreach (var name in new[] { "Chapter one", "Chapter two", "Chapter three", "Appendix" }) app.Documents.Add(name);
        using var ui = MakeEditor(app, width: 360);
        var bar = ((TabView)ui.Window.Content!).Bar;
        var tabs = bar.Items.OfType<TabItem>().ToList();
        Assert.All(tabs, tab => Assert.Equal(TabItem.LeastWidth, tab.Bounds.Width, 0.5f));
        ui.Press(Key.Tab);
        ui.Press(Key.End);
        ui.Frames();
        Assert.Equal("Appendix", app.Shown.Value);
        var last = ui.Driver.Find("Appendix", AccessibilityRole.Tab).Bounds;
        Assert.True(last.Right <= bar.BoundsInWindow.Right + 0.5f, $"the chosen tab, at {last}, is in view in the bar at {bar.BoundsInWindow}");
        Assert.True(last.X >= bar.BoundsInWindow.X - 0.5f);
        // Wide again, they take their own widths.
        ui.View.Resize(new Size(1100, 200));
        ui.Frames();
        Assert.True(tabs[0].Bounds.Width > TabItem.LeastWidth);
    }

    [Fact]
    public void A_bar_alone_can_show_no_tab_chosen_while_what_they_choose_between_is_hidden()
    {
        var open = new Signal<bool>(false);
        var pane = new Signal<string>("Console");
        using var ui = new UIHarness(Window("Drawer", size: new Size(360, 120), content: () =>
            TabBar(accessibilityLabel: "Drawer", showsSelection: open, content: () =>
            {
                TabItem(pane, "Console", "Console", count: 3, onChosen: () => open.Value = true);
                TabItem(pane, "Events", "Events", onChosen: () => open.Value = true);
            })));
        ui.Frames();
        Assert.False(Chosen(ui.Driver.Find("Console, 3", AccessibilityRole.Tab)));
        ui.Driver.Click(ui.Driver.Find("Events", AccessibilityRole.Tab));
        ui.Frames();
        Assert.True(open.Value);
        Assert.Equal("Events", pane.Value);
        Assert.True(Chosen(ui.Driver.Find("Events", AccessibilityRole.Tab)));
        open.Value = false;
        ui.Frames();
        Assert.False(Chosen(ui.Driver.Find("Events", AccessibilityRole.Tab)));
    }

    /// <summary>A line runs under a bar's tabs, across all of it, unless it sits along an edge with a line of its own.</summary>
    [Fact]
    public void A_bar_draws_a_line_under_its_tabs_unless_told_not_to()
    {
        var pane = new Signal<string>("Console");
        TabBar? ruled = null;
        TabBar? bare = null;
        using var ui = new UIHarness(Window("Bars", size: new Size(360, 120), content: () => StackPanel(spacing: 10, content: () =>
        {
            ruled = TabBar(accessibilityLabel: "Ruled", content: () => TabItem(pane, "Console", "Console"));
            bare = TabBar(showsRule: false, accessibilityLabel: "Bare", content: () => TabItem(pane, "Console", "Console"));
        })));
        ui.Frames();
        Assert.True(ruled!.ShowsRule);
        Assert.False(bare!.ShowsRule);
        // Against the window's background, a few points under the bar in the gap before the next.
        Assert.NotEqual(Pixel(ruled, 0), Pixel(ruled, 4));
        Assert.Equal(Pixel(bare, 0), Pixel(bare, 4));
        // The chosen tab's underline draws either way.
        Assert.Equal(ruled.SelectedItem!.Bounds.Size, bare.SelectedItem!.Bounds.Size);

        // The pixel at the bar's last row (or that many points under it), past its tabs.
        uint Pixel(TabBar bar, float under)
        {
            var scale = ui.Window.Scale;
            var bounds = bar.BoundsInWindow;
            var x = (int)((bounds.Right - 20) * scale);
            var y = (int)((bounds.Bottom + under) * scale) - 1;
            var at = ((y * ui.View.PixelWidth) + x) * 4;
            var pixels = ui.View.Pixels;
            return (uint)(pixels[at] | (pixels[at + 1] << 8) | (pixels[at + 2] << 16) | (pixels[at + 3] << 24));
        }
    }

    [Fact]
    public void A_tab_with_a_page_belongs_in_a_view()
    {
        var pane = new Signal<int>(0);
        Assert.Throws<InvalidOperationException>(() => new UIHarness(Window("Tabs", content: () =>
            TabBar(content: () => TabItem(pane, 0, "One", content: () => Label("Page"))))));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Tabs_draw_in_both_themes(string scheme)
    {
        var app = new Settings();
        using var ui = MakeSettings(app, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"tabs-{scheme}");
    }

    [Fact]
    public void Going_from_tab_to_tab_once_their_pages_are_built_allocates_nothing()
    {
        var app = new Settings();
        using var ui = MakeSettings(app, checkFrames: false);
        ui.Press(Key.Tab);
        void Go()
        {
            for (var i = 0; i < 4; i++)
            {
                ui.Press(i < 2 ? Key.ArrowRight : Key.ArrowLeft);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Go();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Go));
    }
}
