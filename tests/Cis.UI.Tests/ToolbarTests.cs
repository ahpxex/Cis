using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Toolbars: a row of commands that leaves focus alone when pressed and puts commands away in a "More" menu when narrow.</summary>
public class ToolbarTests
{
    private sealed class Editor
    {
        public readonly List<string> Log = [];
        public readonly Signal<bool> Bold = new(false);
        public readonly Signal<string> Size = new("Medium");
        public readonly Signal<string> Search = new("");
        public readonly Signal<bool> DeleteEnabled = new(true);
        public readonly Signal<bool> ShareShown = new(true);
    }

    /// <summary>
    /// A document under a toolbar: a title, then Back (icon), Bold (a toggle), a separator, Size (a combo box), Insert (a
    /// menu button), Share (an icon named by its tooltip) and Delete (icons), a spacer, Pin (an icon in a panel of its
    /// own) and a search box.
    /// </summary>
    private static UIHarness Make(Editor editor, float width = 640, Theme? theme = null, float scale = 1, bool checkFrames = true, float height = 200)
    {
        // Narrower than its search box, title and More button need, the row runs over (see the test of that).
        return Make(editor, width, theme, scale, checkFrames, height, auditLayout: width >= 270 ? null : false);
    }

    private static UIHarness Make(Editor editor, float width, Theme? theme, float scale, bool checkFrames, float height, bool? auditLayout)
    {
        var options = new HeadlessOptions { Scale = scale };
        var ui = new UIHarness(Window("Editor", size: new Size(width, height), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(content: () =>
            {
                Toolbar(accessibilityLabel: "Editing", content: () =>
                {
                    Label("Notes", verticalAlignment: Alignment.Center, maxLines: 1);
                    Button(style: ButtonStyle.Borderless, accessibilityLabel: "Back", onClick: () => editor.Log.Add("back"), content: () => Icon(Icons.ChevronLeft));
                    ToggleButton(editor.Bold, text: "Bold", style: ButtonStyle.Borderless);
                    Separator(orientation: Orientation.Vertical, margin: new Thickness(2, 4));
                    ComboBox(editor.Size, ["Small", "Medium", "Large"], accessibilityLabel: "Size");
                    MenuButton(menu: () =>
                    {
                        MenuItem("Table", onClick: () => editor.Log.Add("table"));
                        MenuItem("Image", onClick: () => editor.Log.Add("image"));
                    }, text: "Insert", style: ButtonStyle.Borderless);
                    Button(style: ButtonStyle.Borderless, toolTip: "Share", visible: Bind(() => editor.ShareShown.Value), onClick: () => editor.Log.Add("share"),
                        content: () => Icon(Icons.Share));
                    Button(style: ButtonStyle.Borderless, accessibilityLabel: "Delete", enabled: Bind(() => editor.DeleteEnabled.Value),
                        onClick: () => editor.Log.Add("delete"), content: () => Icon(Icons.Trash));
                    Spacer();
                    StackPanel(orientation: Orientation.Horizontal, content: () =>
                        Button(style: ButtonStyle.Borderless, accessibilityLabel: "Pin", onClick: () => editor.Log.Add("pin"), content: () => Icon(Icons.Star)));
                    SearchBox(editor.Search, width: 140);
                });
                TextBox("", accessibilityLabel: "Document", multiline: true, height: 80);
            })), options, checkFrames: checkFrames, auditLayout: auditLayout);
        ui.Frames();
        return ui;
    }

    [Fact]
    public void Measuring_the_bar_leaves_what_shrinks_in_it_asking_for_the_size_it_wants()
    {
        Label? title = null;
        using var ui = new UIHarness(Window("Bar", size: new Size(400, 100), content: () =>
            Toolbar(accessibilityLabel: "Editing", content: () =>
            {
                title = Label("Notes for the week", verticalAlignment: Alignment.Center, maxLines: 1);
                Button("Open");
            })));
        ui.Frames();
        var wants = title!.DesiredSize.Width;

        // Measured in another space, the bar asks the title for the least it can be to decide what fits; it leaves it
        // asking for what it wants, which the row arranges it by wherever the row isn't measured again.
        TheToolbar(ui).Measure(new Size(390, 60));
        Assert.Equal(wants, title.DesiredSize.Width);
    }

    private static Toolbar TheToolbar(UIHarness ui) => (Toolbar)ElementOf(ui.Driver.Find("Editing", AccessibilityRole.Toolbar));

    private static Element ElementOf(IAccessibilityNode node) => ((ElementAccessibilityNode)node).Element!;

    private static string[] PutAway(UIHarness ui) =>
        [.. TheToolbar(ui).Items.Where(e => e.IsPutAway).Select(e => e is Separator ? "|" : e.ResolveAccessibilityLabel() ?? "?")];

    private static Menu OpenMore(UIHarness ui)
    {
        ui.Driver.Click(ui.Driver.Find("More", AccessibilityRole.PopUpButton));
        ui.Frames();
        return Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
    }

    private static string[] Entries(Menu menu) =>
        [.. menu.Entries.Select(e => e is MenuItem item ? item.Text + (item.IsChecked ? " ✓" : "") + (item.HasSubmenu ? " ›" : "") + (item.IsEnabled ? "" : " (off)") : "—")];

    [Fact]
    public void A_press_on_a_button_leaves_focus_where_it_is_but_Tab_stops_at_each()
    {
        var editor = new Editor();
        using var ui = Make(editor);
        var document = ui.Driver.Find("Document", AccessibilityRole.TextArea);
        ui.Driver.Click(document);
        ui.Frames();
        var focused = ui.Window.FocusedElement;
        Assert.NotNull(focused);
        ui.Driver.Click(ui.Driver.Find("Back", AccessibilityRole.Button));
        ui.Driver.Click(ui.Driver.Find("Bold", AccessibilityRole.ToggleButton));
        ui.Frames();
        Assert.Same(focused, ui.Window.FocusedElement);
        Assert.Equal(["back"], editor.Log);
        Assert.True(editor.Bold.Value);
        // Nor does a press on a button further in, on the title, between the controls or on the bar's edge.
        ui.Driver.Click(ui.Driver.Find("Pin", AccessibilityRole.Button));
        var toolbar = TheToolbar(ui);
        var bar = toolbar.BoundsInWindow;
        var title = toolbar.Items.OfType<Label>().Single().BoundsInWindow;
        var spacer = toolbar.Items.OfType<Spacer>().Single().BoundsInWindow;
        foreach (var at in (Point[])[title.Center, spacer.Center, new Point(bar.X + 2, bar.Y + 2), new Point(bar.Center.X, bar.Bottom - 1)])
        {
            ui.Click(at.X, at.Y);
            ui.Frames();
            Assert.Same(focused, ui.Window.FocusedElement);
        }
        Assert.Equal(["back", "pin"], editor.Log);
        // A search box still takes focus when pressed.
        ui.Driver.Click(ui.Driver.Find("Search", AccessibilityRole.TextField));
        ui.Frames();
        Assert.IsType<SearchBox>(ui.Window.FocusedElement);

        // Tab goes through every control in order.
        ui.Window.FocusedElement!.Focus();
        var stops = new List<string>();
        ((Element)toolbar.Items.First(e => e is Button)).Focus();
        for (var i = 0; i < 7; i++)
        {
            stops.Add(ui.Window.FocusedElement!.ResolveAccessibilityLabel() ?? "?");
            ui.Press(Key.Tab);
        }
        Assert.Equal(["Back", "Bold", "Size", "Insert", "Share", "Delete", "Pin"], stops);
        // The app saying otherwise wins.
        Assert.False(toolbar.Items.OfType<Button>().First().FocusOnPress);
        toolbar.Items.OfType<Button>().First().FocusOnPress = true;
        Assert.True(toolbar.Items.OfType<Button>().First().FocusOnPress);
    }

    [Fact]
    public void Narrowed_it_puts_commands_away_from_the_end_after_what_shrinks_and_brings_them_back_widened()
    {
        var editor = new Editor();
        using var ui = Make(editor);
        Assert.Empty(PutAway(ui));
        Assert.False(TheToolbar(ui).IsOverflowing);
        // An icon-only button named only by its tooltip reads by it, and has no help repeating it.
        Assert.Null(ui.Driver.Find("Share", AccessibilityRole.Button).Help);
        Assert.Throws<InvalidOperationException>(() => ui.Driver.Find("More", AccessibilityRole.PopUpButton));

        var seen = new List<string>();
        var last = int.MaxValue;
        for (var width = 640f; width >= 270; width -= 7)
        {
            ui.View.Resize(new Size(width, 200));
            ui.Frames();
            var away = PutAway(ui);
            // Ever more, from the end, as it narrows; the title shrinks first.
            Assert.True(away.Length >= (last == int.MaxValue ? 0 : seen.Count), $"{width}: {string.Join(",", away)}");
            seen = [.. away];
            last = away.Length;
            var toolbar = TheToolbar(ui);
            Assert.Equal(away.Length > 0, toolbar.IsOverflowing);
            // What is shown fits in the toolbar, the More button at its end.
            foreach (var child in toolbar.Items.Where(e => e.IsVisible))
            {
                Assert.True(child.BoundsInWindow.Right <= toolbar.MoreButton.BoundsInWindow.Left + 0.01f || !toolbar.IsOverflowing, $"{width}: {child}");
            }
        }
        Assert.Equal(["Back", "Bold", "|", "Size", "Insert", "Share", "Delete"], seen);
        // The search box and the title stay, as small as they can be.
        var title = TheToolbar(ui).Items.OfType<Label>().Single();
        Assert.True(title.IsVisible && title.IsTruncated, $"{title.Bounds}");

        // Widened step by step, they come back in turn, the More button going with the last.
        for (var width = 270f; width <= 640; width += 7)
        {
            ui.View.Resize(new Size(width, 200));
            ui.Frames();
        }
        Assert.Empty(PutAway(ui));
        Assert.False(TheToolbar(ui).MoreButton.IsVisible);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Which_commands_are_put_away_depends_only_on_the_width_never_on_the_way_there(float scale)
    {
        var editor = new Editor();
        using var ui = Make(editor, scale: scale);
        var down = new Dictionary<float, string>();
        for (var width = 620f; width >= 260; width -= 1.25f)
        {
            ui.View.Resize(new Size(width, 200));
            ui.Frames();
            down[width] = string.Join(",", PutAway(ui));
        }
        for (var width = 260f; width <= 620; width += 1.25f)
        {
            ui.View.Resize(new Size(width, 200));
            ui.Frames();
            Assert.Equal(down[width], string.Join(",", PutAway(ui)));
            // Laid out once more at the same width, nothing moves.
            ui.Window.Content!.InvalidateMeasure();
            ui.Frames();
            Assert.Equal(down[width], string.Join(",", PutAway(ui)));
        }
    }

    [Fact]
    public void The_More_menu_offers_what_was_put_away_as_items_that_do_what_the_commands_do()
    {
        var editor = new Editor();
        using var ui = Make(editor, width: 330);
        Assert.Equal(["Bold", "|", "Size", "Insert", "Share", "Delete"], PutAway(ui));
        editor.Bold.Value = true;
        editor.DeleteEnabled.Value = false;
        ui.Frames();
        var menu = OpenMore(ui);
        Assert.Equal(["Bold ✓", "—", "Size ›", "Insert ›", "Share", "Delete (off)"], Entries(menu));
        // Their icons come along.
        Assert.Same(Icons.Share, menu.Entries.OfType<MenuItem>().Single(i => i.Text == "Share").Icon);

        // An item presses its command, once the menu is closed.
        ui.Driver.Click(ui.Driver.Find("Share", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["share"], editor.Log);
        menu = OpenMore(ui);
        ui.Driver.Click(ui.Driver.Find("Bold", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.False(editor.Bold.Value);

        // A combo box's choices are a submenu, the one chosen checked.
        menu = OpenMore(ui);
        Assert.True(ui.Driver.Find("Size", AccessibilityRole.MenuItem).Perform(AccessibilityActions.Press));
        ui.Frames();
        var choices = Assert.IsType<Menu>(menu.OpenSubmenu);
        Assert.Equal(["Small", "Medium ✓", "Large"], Entries(choices));
        ui.Driver.Click(ui.Driver.Find("Large", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal("Large", editor.Size.Value);

        // A menu button's menu is a submenu.
        menu = OpenMore(ui);
        Assert.True(ui.Driver.Find("Insert", AccessibilityRole.MenuItem).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(["Table", "Image"], Entries(Assert.IsType<Menu>(menu.OpenSubmenu)));
        ui.Driver.Click(ui.Driver.Find("Image", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(["share", "image"], editor.Log);

        // Hidden by the app, a command is in neither the row nor the menu, and stays hidden when there is room again.
        editor.ShareShown.Value = false;
        ui.Frames();
        menu = OpenMore(ui);
        Assert.DoesNotContain("Share", Entries(menu));
        ui.Press(Key.Escape);
        ui.View.Resize(new Size(640, 200));
        ui.Frames();
        Assert.Empty(PutAway(ui));
        Assert.False(ui.Driver.Has("Share", AccessibilityRole.Button));
        editor.ShareShown.Value = true;
        ui.Frames();
        Assert.True(ui.Driver.Has("Share", AccessibilityRole.Button));
    }

    [Fact]
    public void A_command_put_away_has_no_node_and_the_More_button_and_toolbar_read_as_what_they_are()
    {
        var editor = new Editor();
        using var ui = Make(editor, width: 330);
        var toolbar = ui.Driver.Find("Editing", AccessibilityRole.Toolbar);
        Assert.Throws<InvalidOperationException>(() => ui.Driver.Find("Delete", AccessibilityRole.Button));
        var more = ui.Driver.Find("More", AccessibilityRole.PopUpButton);
        Assert.Same(toolbar, more.Parent);
        Assert.Equal(AccessibilityStates.Expandable, more.States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded));
        ui.View.Resize(new Size(640, 200));
        ui.Frames();
        Assert.Same(ElementOf(toolbar), ElementOf(ui.Driver.Find("Delete", AccessibilityRole.Button).Parent!));
    }

    [Fact]
    public void A_command_with_focus_put_away_hands_focus_to_the_More_button()
    {
        var editor = new Editor();
        using var ui = Make(editor);
        var delete = TheToolbar(ui).Items.OfType<Button>().Single(b => b.AccessibilityLabel == "Delete");
        delete.Focus();
        ui.Frames();
        ui.View.Resize(new Size(330, 200));
        ui.Frames();
        Assert.True(delete.IsPutAway);
        Assert.Same(TheToolbar(ui).MoreButton, ui.Window.FocusedElement);
        // From the keyboard, its menu opens with the first item highlighted.
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.IsType<MenuItem>(ui.Window.FocusedElement);
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.Same(TheToolbar(ui).MoreButton, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_menu_buttons_open_menu_closes_when_it_is_put_away()
    {
        var editor = new Editor();
        using var ui = Make(editor);
        ui.Driver.Click(ui.Driver.Find("Insert", AccessibilityRole.PopUpButton));
        ui.Frames();
        Assert.Single(ui.Window.Popups);
        ui.View.Resize(new Size(330, 200));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Empty(editor.Log);
    }

    [Fact]
    public void Too_narrow_even_with_every_command_put_away_the_row_runs_over_as_a_flex_row_does_and_More_stays_at_the_end()
    {
        var editor = new Editor();
        using var ui = Make(editor, width: 180);
        ui.Window.Content!.InvalidateMeasure();
        ui.Frames();
        // What isn't a direct child (Pin, in a panel of its own) isn't put away: the panel shrinks as what isn't a command does.
        Assert.Equal(["Back", "Bold", "|", "Size", "Insert", "Share", "Delete"], PutAway(ui));
        var toolbar = TheToolbar(ui);
        var more = toolbar.MoreButton.BoundsInWindow;
        Assert.True(more.Right <= toolbar.BoundsInWindow.Right - toolbar.Padding.Right + 0.01f, $"{more}");
        // What can't shrink (the search box's own width) runs past the row, which the audit reports.
        Assert.Contains(ui.Window.AuditLayout(), p => p.Kind == LayoutProblemKind.ChildrenOutside);
    }

    [Fact]
    public void The_layout_audit_reports_a_command_with_nothing_naming_it()
    {
        using var ui = new UIHarness(Window("Unnamed", size: new Size(300, 100), content: () =>
            Toolbar(accessibilityLabel: "Tools", content: () =>
            {
                Button(style: ButtonStyle.Borderless, accessibilityLabel: "Named", content: () => Icon(Icons.Star));
                Button(style: ButtonStyle.Borderless, content: () => Icon(Icons.Trash));
                Button(style: ButtonStyle.Borderless, toolTip: "Tipped", content: () => Icon(Icons.Flag));
            })), auditLayout: false);
        ui.Frames();
        var problem = Assert.Single(ui.Window.AuditLayout());
        Assert.Equal(LayoutProblemKind.UnnamedCommand, problem.Kind);
        Assert.Contains("accessibilityLabel", problem.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Toolbars_draw_in_both_themes(string scheme)
    {
        var editor = new Editor { };
        editor.Bold.Value = true;
        using var ui = Make(editor, width: 420, theme: scheme == "dark" ? Theme.Dark : Theme.Light, height: 240);
        Assert.NotEmpty(PutAway(ui));
        OpenMore(ui);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"toolbar-{scheme}");
    }

    [Fact]
    public void Resizing_back_and_forth_across_where_commands_go_allocates_nothing_once_warm()
    {
        var editor = new Editor();
        using var ui = Make(editor, checkFrames: false);
        void Resize()
        {
            foreach (var width in (ReadOnlySpan<float>)[640, 520, 440, 380, 330, 380, 440, 520])
            {
                ui.View.Resize(new Size(width, 200));
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Resize();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Resize));
    }
}
