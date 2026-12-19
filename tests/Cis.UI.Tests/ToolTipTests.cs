using System.Numerics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Tooltips: a few words on what an element does, shown once the mouse rests on it.</summary>
public class ToolTipTests
{
    /// <summary>
    /// A row of buttons: Sidebar with a tooltip, Share whose tooltip only repeats its label, a disabled Delete with one,
    /// and Plain with none; what they do and the pointer leaving Sidebar go into <paramref name="log"/>.
    /// </summary>
    private static UIHarness Toolbar(List<string> log, Signal<string?>? sidebarTip = null, Signal<bool>? sidebarShown = null, Theme? theme = null,
        Size? size = null, bool checkFrames = true)
    {
        sidebarTip ??= new Signal<string?>("Show or hide the sidebar");
        var ui = new UIHarness(Window("Tips", size: size ?? new Size(420, 240), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(orientation: Orientation.Horizontal, padding: 20, spacing: 8, verticalAlignment: Alignment.Start, content: () =>
            {
                Button("Sidebar", style: ButtonStyle.Accent, toolTip: Bind(() => sidebarTip.Value!), visible: sidebarShown is { } shown ? (Prop<bool>?)Bind(() => shown.Value) : null,
                    onClick: () => log.Add("sidebar"), onPointerLeave: () => log.Add("left sidebar"));
                Button("Share", toolTip: "Share", onClick: () => log.Add("share"));
                Button("Delete", enabled: false, toolTip: "Select something to delete it");
                Button("Plain", onClick: () => log.Add("plain"));
            })), checkFrames: checkFrames);
        ui.Frames();
        return ui;
    }

    private static Point Center(UIHarness ui, string label) => ui.Driver.PointOn(ui.Driver.Find(label, AccessibilityRole.Button));

    private static void MoveTo(UIHarness ui, Point at)
    {
        ui.Move(at.X, at.Y);
        ui.Frames();
    }

    private static void Rest(UIHarness ui, TimeSpan? time = null)
    {
        ui.Platform.AdvanceTime(time ?? InputSettings.Default.ToolTipDelay);
        ui.Frames();
    }

    private static string? Shown(UIHarness ui) => ui.Window.ToolTipPopup is { } popup ? ((ToolTipView)popup.Content).Text : null;

    [Fact]
    public void It_shows_below_the_resting_pointer_takes_no_input_and_goes_when_the_pointer_leaves()
    {
        var log = new List<string>();
        using var ui = Toolbar(log);
        var sidebar = Center(ui, "Sidebar");
        MoveTo(ui, sidebar);
        Rest(ui, InputSettings.Default.ToolTipDelay - TimeSpan.FromMilliseconds(1));
        Assert.Null(Shown(ui));
        Rest(ui, TimeSpan.FromMilliseconds(1));
        Assert.Equal("Show or hide the sidebar", Shown(ui));
        var bubble = ui.Window.ToolTipPopup!.Content.BoundsInWindow;
        Assert.Equal(sidebar.X, bubble.X, 0.5f);
        Assert.Equal(sidebar.Y + ToolTipView.PointerHeight, bubble.Y, 0.5f);
        Assert.True(bubble.Right <= 420 && bubble.Bottom <= 240, $"{bubble}");
        // It takes no input: what is under it is hit, and the button it is over isn't told the pointer left.
        Assert.IsNotType<ToolTipView>(ui.Window.HitTest(bubble.Center));
        Assert.Empty(log);

        // Moving within the button leaves it where it is.
        MoveTo(ui, new Point(sidebar.X + 3, sidebar.Y + 2));
        Assert.Equal(bubble, ui.Window.ToolTipPopup!.Content.BoundsInWindow);

        // Onto one without a tooltip: it goes. Back soon after: it shows at once, as along a toolbar.
        MoveTo(ui, Center(ui, "Plain"));
        Assert.Null(Shown(ui));
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["left sidebar"], log);
        MoveTo(ui, sidebar);
        Assert.Equal("Show or hide the sidebar", Shown(ui));
        // A disabled element shows its own (which may say why).
        MoveTo(ui, Center(ui, "Delete"));
        Assert.Equal("Select something to delete it", Shown(ui));

        // Away for a while, it waits again.
        MoveTo(ui, new Point(400, 220));
        Assert.Null(Shown(ui));
        Rest(ui, ToolTipView.ReshowPeriod);
        MoveTo(ui, sidebar);
        Assert.Null(Shown(ui));
        Rest(ui);
        Assert.Equal("Show or hide the sidebar", Shown(ui));
    }

    [Fact]
    public void A_press_a_key_a_scroll_or_turning_away_puts_it_away_until_the_pointer_leaves()
    {
        var log = new List<string>();
        using var ui = Toolbar(log);
        var sidebar = Center(ui, "Sidebar");
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));
        // The click reaches the button, and the tooltip stays away while the pointer stays on it.
        ui.Click(sidebar.X, sidebar.Y);
        ui.Frames();
        Assert.Equal(["sidebar"], log);
        Assert.Null(Shown(ui));
        Rest(ui, InputSettings.Default.ToolTipDelay * 3);
        MoveTo(ui, new Point(sidebar.X + 4, sidebar.Y));
        Rest(ui);
        Assert.Null(Shown(ui));
        // Left and back, it shows again.
        MoveTo(ui, Center(ui, "Plain"));
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));

        // A key.
        ui.Press(Key.ShiftLeft);
        ui.Frames();
        Assert.Null(Shown(ui));
        MoveTo(ui, Center(ui, "Plain"));
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));

        // A scroll.
        ui.View.SendScroll(new ScrollEvent(sidebar, new Vector2(0, -10), ScrollUnit.Logical, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));
        ui.Frames();
        Assert.Null(Shown(ui));
        MoveTo(ui, Center(ui, "Plain"));
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));

        // The window turning away; while it is away, none shows.
        ui.View.SetFocus(false);
        ui.Frames();
        Assert.Null(Shown(ui));
        MoveTo(ui, Center(ui, "Delete"));
        Rest(ui);
        Assert.Null(Shown(ui));
        ui.View.SetFocus(true);
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));
    }

    [Fact]
    public void A_click_with_no_move_before_it_keeps_the_clicked_elements_tooltip_away()
    {
        var log = new List<string>();
        using var ui = Toolbar(log);
        var sidebar = Center(ui, "Sidebar");
        ui.Click(sidebar.X, sidebar.Y);
        ui.Frames();
        Rest(ui);
        Assert.Equal(["sidebar"], log);
        Assert.Null(Shown(ui));
        Assert.Null(ui.Window.ToolTipOwner);
    }

    [Fact]
    public void Disabled_while_shown_it_stays_and_hidden_it_goes_and_comes_back_once_the_mouse_rests_again()
    {
        var log = new List<string>();
        var shown = new Signal<bool>(true);
        using var ui = Toolbar(log, sidebarShown: shown);
        var sidebar = Center(ui, "Sidebar");
        MoveTo(ui, sidebar);
        Rest(ui);
        Assert.NotNull(Shown(ui));
        var button = Assert.IsType<Button>(ui.Window.ToolTipOwner);
        button.IsEnabled = false;
        ui.Frames();
        Assert.Equal("Show or hide the sidebar", Shown(ui));
        button.IsEnabled = true;
        shown.Value = false;
        ui.Frames();
        Assert.Null(Shown(ui));
        // What moved under the mouse in its place (Share) waits to show its own.
        Assert.Equal("Share", ui.Window.ToolTipOwner?.ToolTip);
        Assert.True(ui.Window.IsToolTipPending);
        shown.Value = true;
        ui.Frames();
        MoveTo(ui, new Point(sidebar.X + 1, sidebar.Y));
        Rest(ui);
        Assert.Equal("Show or hide the sidebar", Shown(ui));
    }

    [Fact]
    public void None_shows_while_a_button_is_held_or_for_touch()
    {
        var log = new List<string>();
        using var ui = Toolbar(log);
        var plain = Center(ui, "Plain");
        var sidebar = Center(ui, "Sidebar");
        ui.Down(plain.X, plain.Y);
        ui.Move(sidebar.X, sidebar.Y, buttons: PointerButtons.Primary);
        Rest(ui);
        Assert.Null(Shown(ui));
        ui.Up(sidebar.X, sidebar.Y);
        MoveTo(ui, new Point(400, 220));

        ui.Move(sidebar.X, sidebar.Y, id: 7, type: PointerType.Touch);
        Rest(ui);
        Assert.Null(Shown(ui));
    }

    [Fact]
    public void Assistive_technology_reads_it_as_help_unless_it_repeats_the_label_and_it_follows_changes()
    {
        var log = new List<string>();
        var tip = new Signal<string?>("Show or hide the sidebar");
        var shown = new Signal<bool>(true);
        using var ui = Toolbar(log, tip, shown);
        Assert.Equal("Show or hide the sidebar", ui.Driver.Find("Sidebar", AccessibilityRole.Button).Help);
        Assert.Null(ui.Driver.Find("Share", AccessibilityRole.Button).Help);
        Assert.Equal("Select something to delete it", ui.Driver.Find("Delete", AccessibilityRole.Button).Help);
        Assert.Null(ui.Driver.Find("Plain", AccessibilityRole.Button).Help);

        // Changed while shown: the bubble says the new words, and assistive technology was told (the harness checks).
        MoveTo(ui, Center(ui, "Sidebar"));
        Rest(ui);
        tip.Value = "Hide the sidebar";
        ui.Frames();
        Assert.Equal("Hide the sidebar", Shown(ui));
        Assert.Equal("Hide the sidebar", ui.Driver.Find("Sidebar", AccessibilityRole.Button).Help);
        // Taken away, it goes.
        tip.Value = null;
        ui.Frames();
        Assert.Null(Shown(ui));
        Assert.Null(ui.Driver.Find("Sidebar", AccessibilityRole.Button).Help);
        tip.Value = "Show the sidebar";
        ui.Frames();
        Rest(ui);
        Assert.Equal("Show the sidebar", Shown(ui));
        // Its element hidden: it goes with it.
        shown.Value = false;
        ui.Frames();
        Assert.Null(Shown(ui));
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void An_element_with_nothing_else_naming_it_is_named_by_its_tooltip_with_no_help_repeating_it()
    {
        var tip = new Signal<string?>("Share");
        using var ui = new UIHarness(Window("Icons", size: new Size(300, 100), content: () =>
            Button(style: ButtonStyle.Borderless, toolTip: Bind(() => tip.Value!), horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start,
                content: () => Icon(Icons.Share))));
        ui.Frames();
        var node = ui.Driver.Find("Share", AccessibilityRole.Button);
        Assert.Null(node.Help);
        // Changed, the name follows (assistive technology was told: the harness checks).
        tip.Value = "Send a copy";
        ui.Frames();
        Assert.True(ui.Driver.Has("Send a copy", AccessibilityRole.Button));
        tip.Value = null;
        ui.Frames();
        Assert.Null(Assert.Single(ui.Driver.FindAll(role: AccessibilityRole.Button)).Label);
    }

    [Fact]
    public void Inside_a_menu_its_items_show_theirs_the_content_outside_shows_none_and_a_press_on_the_bubble_still_closes_the_menu()
    {
        var log = new List<string>();
        using var ui = new UIHarness(Window("Menu", size: new Size(420, 300), content: () => StackPanel(orientation: Orientation.Horizontal, padding: 20, spacing: 8, verticalAlignment: Alignment.Start, content: () =>
        {
            MenuButton(menu: () => MenuItem("Open", toolTip: "Open a file from the disk", onClick: () => log.Add("open")), text: "File");
            Button("Help", toolTip: "Get help", onClick: () => log.Add("help"));
        })));
        ui.Frames();
        var help = Center(ui, "Help");
        ui.Driver.Click(ui.Driver.Find("File", AccessibilityRole.PopUpButton));
        ui.Frames();
        var menu = Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        var open = ui.Driver.PointOn(ui.Driver.Find("Open", AccessibilityRole.MenuItem));
        // Outside the menu, while it is open: none.
        MoveTo(ui, help);
        Rest(ui);
        Assert.Null(Shown(ui));
        MoveTo(ui, open);
        Rest(ui);
        Assert.Equal("Open a file from the disk", Shown(ui));
        var bubble = ui.Window.ToolTipPopup!.Content.BoundsInWindow;
        var onBubble = new Point(bubble.Right - 4, bubble.Bottom - 3);
        Assert.False(menu.BoundsInWindow.Contains(onBubble), $"{bubble} {menu.BoundsInWindow}");
        // A press on the bubble is a press outside the menu: it closes it, and does nothing else.
        ui.Click(onBubble.X, onBubble.Y);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Tooltips_draw_in_both_themes(string scheme)
    {
        var log = new List<string>();
        using var ui = Toolbar(log, theme: scheme == "dark" ? Theme.Dark : Theme.Light, size: new Size(400, 120));
        MoveTo(ui, Center(ui, "Sidebar"));
        Rest(ui);
        Assert.NotNull(Shown(ui));
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"tooltip-{scheme}");
    }

    [Fact]
    public void Moving_the_mouse_over_elements_with_and_without_tooltips_allocates_nothing()
    {
        var log = new List<string>();
        using var ui = Toolbar(log, checkFrames: false);
        var sidebar = Center(ui, "Sidebar");
        var share = Center(ui, "Share");
        var plain = Center(ui, "Plain");
        void Move()
        {
            for (var i = 0; i < 12; i++)
            {
                var at = (i % 3) switch { 0 => sidebar, 1 => share, _ => plain };
                ui.Move(at.X + (i % 2), at.Y);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Move();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Move));
    }

    [Fact]
    public void It_waits_as_long_as_the_user_set()
    {
        var log = new List<string>();
        using var ui = Toolbar(log);
        ui.Platform.SetInputSettings(InputSettings.Default with { ToolTipDelay = TimeSpan.FromMilliseconds(1500) });
        MoveTo(ui, Center(ui, "Sidebar"));
        Rest(ui, TimeSpan.FromMilliseconds(1499));
        Assert.Null(Shown(ui));
        Rest(ui, TimeSpan.FromMilliseconds(1));
        Assert.Equal("Show or hide the sidebar", Shown(ui));
    }
}
