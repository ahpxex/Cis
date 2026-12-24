using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>What presses of a status item and drops on it do, and the panel it opens beside it (<see cref="StatusItem.Panel"/>).</summary>
public class StatusItemPanelTests
{
    private static readonly Screen s_screen = new("1", "Main", new Rect(0, 0, 1440, 900), new Rect(0, 25, 1440, 835), 2, 60, IsMain: true);

    private static AppSession Launch(StatusItem item, HeadlessOptions? options = null)
    {
        var app = new Application(() => Window("Main", size: new Size(300, 200), content: () => Label("Hello")));
        app.ShowStatusItem(item);
        return AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(options ?? new HeadlessOptions()) });
    }

    private static HeadlessStatusItem Shown(AppSession ui) => Assert.Single(ui.Platform.StatusItems);

    /// <summary>The card's bounds on the desktop: the panel's window less the room for its shadow.</summary>
    private static Rect Card(Window panel)
    {
        var bounds = panel.View!.Placement!.Value.Bounds;
        const float Room = StatusItemPanel.ShadowRoom;
        return new Rect(bounds.X + Room, bounds.Y + Room, bounds.Width - 2 * Room, bounds.Height - 2 * Room);
    }

    [Fact]
    public void Each_button_and_a_double_click_tell_the_app_apart()
    {
        var log = new List<string>();
        using var ui = Launch(new StatusItem
        {
            Text = "A",
            Pressed = () => log.Add("primary"),
            DoublePressed = () => log.Add("double"),
            SecondaryPressed = () => log.Add("secondary"),
            MiddlePressed = () => log.Add("middle"),
        });
        var shown = Shown(ui);
        Assert.True(shown.Press());
        Assert.True(shown.Press(clickCount: 2));
        Assert.True(shown.Press(PointerButtons.Secondary));
        Assert.True(shown.Press(PointerButtons.Middle));
        Assert.Equal(["primary", "double", "secondary", "middle"], log);
    }

    [Fact]
    public void Without_a_double_press_of_its_own_the_second_click_is_another_press()
    {
        var pressed = 0;
        using var ui = Launch(new StatusItem { Text = "A", Pressed = () => pressed++ });
        Shown(ui).Press();
        Shown(ui).Press(clickCount: 2);
        Assert.Equal(2, pressed);
    }

    [Fact]
    public void A_menu_can_be_the_secondary_buttons_alone()
    {
        var pressed = 0;
        using var ui = Launch(new StatusItem
        {
            Text = "A",
            Menu = () => MenuItem("Quit"),
            MenuOpensOn = StatusItemMenuPress.Secondary,
            Pressed = () => pressed++,
        });
        Assert.False(Shown(ui).Press(PointerButtons.Secondary));
        Assert.Equal(0, pressed);
        Assert.True(Shown(ui).Press());
        Assert.Equal(1, pressed);
    }

    [Fact]
    public void Files_and_text_are_dropped_on_it_where_the_app_takes_them()
    {
        var file = System.IO.Path.GetTempFileName();
        try
        {
            var log = new List<string>();
            var item = new StatusItem
            {
                Text = "A",
                DragOver = e => e.Effect = (e.Formats & (ClipboardFormats.Files | ClipboardFormats.Text)) != 0 ? DropEffects.Copy : DropEffects.None,
                DragLeave = () => log.Add("left"),
                Drop = e =>
                {
                    log.Add(e.Files.Count > 0 ? e.Files[0].Path! : e.Content!.Text!);
                    e.Effect = DropEffects.Copy;
                },
            };
            using var ui = Launch(item);
            Assert.True(item.TakesDrops);
            Assert.Equal(DropEffects.Copy, Shown(ui).Drop(new ClipboardContent { Text = "Buy milk" }));
            Assert.Equal(DropEffects.Copy, Shown(ui).Drop(new ClipboardContent { Files = [file] }));
            Assert.Equal(DropEffects.None, Shown(ui).Drop(new ClipboardContent { Url = new Uri("https://example.com/") }));
            Assert.Equal(["Buy milk", file, "left"], log);
            // A bar that takes none: nothing is asked.
            Shown(ui).TakesDrops = false;
            Assert.False(item.TakesDrops);
            Assert.Equal(DropEffects.None, Shown(ui).Drop(new ClipboardContent { Text = "Again" }));
            Assert.Equal(3, log.Count);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_press_opens_the_panel_under_the_item_with_the_keyboard_and_another_puts_it_away()
    {
        var text = new Signal<string>("");
        var item = new StatusItem
        {
            Icon = Icons.Check,
            ToolTip = "Reminders",
            Menu = () => MenuItem("Quit"),
            Panel = () => TextBox(text, autoFocus: true, accessibilityLabel: "New reminder"),
        };
        using var ui = Launch(item);
        var shown = Shown(ui);
        Assert.False(shown.Press(PointerButtons.Secondary));
        Assert.False(item.IsPanelOpen);

        Assert.True(shown.Press());
        Assert.True(item.IsPanelOpen);
        var panel = item.PanelWindow!;
        Assert.Equal("Reminders", panel.Title);
        Assert.Equal(WindowKind.NonActivating, panel.Kind);
        ui.SwitchTo(panel, focus: false);
        Assert.True(panel.HasFocus);
        ui.Type("Milk");
        Assert.Equal("Milk", text.Value);
        var card = Card(panel);
        var bounds = item.Bounds!.Value;
        Assert.Equal(320, card.Width);
        Assert.Equal(25 + 6, card.Y);
        Assert.Equal(bounds.X + bounds.Width / 2, card.X + card.Width / 2, 0.5f);

        // The second click of a double click leaves it open.
        shown.Press(clickCount: 2);
        Assert.True(item.IsPanelOpen);
        shown.Press();
        Assert.False(item.IsPanelOpen);
        Assert.False(panel.IsOpen);
        Assert.Null(item.PanelWindow);
    }

    [Fact]
    public void Escape_and_turning_to_another_window_close_the_panel()
    {
        var closed = 0;
        var item = new StatusItem
        {
            Text = "A",
            Panel = () =>
            {
                OnCleanup(() => closed++);
                Label("Nothing to do");
            },
        };
        using var ui = Launch(item);
        var main = ui.Window;
        Shown(ui).Press();
        ui.SwitchTo(item.PanelWindow!, focus: false);
        ui.Press(Key.Escape);
        Assert.False(item.IsPanelOpen);
        Assert.Equal(1, closed);

        Shown(ui).Press();
        main.Activate();
        Assert.False(item.IsPanelOpen);
        Assert.Equal(2, closed);
        // Not by a press on the item: the next press opens it.
        Shown(ui).Press();
        Assert.True(item.IsPanelOpen);
        // Taken out of the bar, its panel goes with it.
        item.Remove();
        Assert.Equal(3, closed);
        Assert.False(item.IsPanelOpen);
    }

    [Fact]
    public void A_press_that_took_the_keyboard_from_the_panel_first_doesnt_open_it_again()
    {
        var item = new StatusItem { Text = "A", Panel = () => Label("Panel") };
        using var ui = Launch(item);
        Shown(ui).Press();
        // As on Windows, where the taskbar takes the keyboard as the button goes down.
        ui.Platform.MovePointer(new Point(item.Bounds!.Value.X + 3, item.Bounds!.Value.Y + 3));
        ((HeadlessView)item.PanelWindow!.View!).SetFocus(false);
        Assert.False(item.IsPanelOpen);
        Shown(ui).Press();
        Assert.False(item.IsPanelOpen);
        Shown(ui).Press();
        Assert.True(item.IsPanelOpen);

        // A press that comes later is one of its own.
        ((HeadlessView)item.PanelWindow!.View!).SetFocus(false);
        ui.AdvanceTime(TimeSpan.FromSeconds(2));
        Shown(ui).Press();
        Assert.True(item.IsPanelOpen);
    }

    [Fact]
    public void The_panel_follows_what_it_holds_and_stays_beside_the_item()
    {
        var rows = new ReactiveList<string> { "One" };
        var item = new StatusItem
        {
            Text = "A",
            Panel = () => StackPanel(content: () => For(() => rows, row => Label(row))),
        };
        using var ui = Launch(item, new HeadlessOptions { Screens = [s_screen with { WorkArea = new Rect(0, 0, 1440, 852) }] });
        // In a taskbar along the bottom.
        Shown(ui).Bounds = new Rect(1200, 860, 24, 30);
        Shown(ui).Press();
        ui.SwitchTo(item.PanelWindow!, focus: false);
        var before = Card(item.PanelWindow!);
        Assert.Equal(852 - 6, before.Bottom, 0.5f);
        rows.Add("Two");
        rows.Add("Three");
        // The window is fitted again after the frame that laid the rows out, and drawn at its new size.
        ui.Frames();
        ui.Frames();
        var after = Card(item.PanelWindow!);
        Assert.True(after.Height > before.Height + 20, $"{before} {after}");
        Assert.Equal(before.Bottom, after.Bottom, 0.5f);
        rows.RemoveAt(2);
        rows.RemoveAt(1);
        ui.Frames();
        ui.Frames();
        Assert.Equal(before, Card(item.PanelWindow!));
    }

    [Fact]
    public void Where_the_system_doesnt_say_where_the_item_is_the_panel_opens_at_the_pointer()
    {
        var item = new StatusItem { Text = "A", Panel = () => Label("Panel") };
        using var ui = Launch(item);
        Shown(ui).Bounds = null;
        ui.Platform.MovePointer(new Point(700, 890));
        Shown(ui).Press();
        var card = Card(item.PanelWindow!);
        Assert.Equal(700, card.X + card.Width / 2, 0.5f);
        Assert.Equal(890 - 6, card.Bottom, 0.5f);
        item.ClosePanel();

        // Nor where the pointer is (Wayland): wherever the system puts a new window.
        ui.Platform.MovePointer(null);
        Shown(ui).Press();
        Assert.True(item.IsPanelOpen);
        item.ClosePanel();
        Assert.False(item.IsPanelOpen);
    }

    [Theory]
    // Under a bar along the top; at its right end, kept inside.
    [InlineData(700, 0, 30, 24, 0, 25, 1440, 875, 565, 31)]
    [InlineData(1400, 0, 30, 24, 0, 25, 1440, 875, 1134, 31)]
    // Over a taskbar along the bottom, and one along the left and the right.
    [InlineData(700, 860, 30, 30, 0, 0, 1440, 852, 565, 646)]
    [InlineData(10, 700, 30, 30, 48, 0, 1392, 900, 54, 615)]
    [InlineData(1400, 880, 30, 20, 0, 0, 1392, 900, 1086, 694)]
    // In the overflow window over the taskbar, inside the work area; under a bar that hides itself.
    [InlineData(700, 800, 30, 30, 0, 0, 1440, 852, 565, 594)]
    [InlineData(700, 0, 30, 24, 0, 0, 1440, 900, 565, 30)]
    public void It_goes_where_the_bars_own_flyouts_do(float x, float y, float width, float height, float areaX, float areaY, float areaWidth, float areaHeight, float cardX, float cardY)
    {
        var screen = s_screen with { WorkArea = new Rect(areaX, areaY, areaWidth, areaHeight) };
        Assert.Equal(new Point(cardX, cardY), StatusItemPanel.PlaceBeside(new Rect(x, y, width, height), new Size(300, 200), screen));
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_panel_is_a_card_of_the_themes_with_its_shadow_around_it(ColorScheme scheme)
    {
        var item = new StatusItem
        {
            Icon = Icons.Check,
            PanelWidth = 260,
            Panel = () => StackPanel(spacing: 8, content: () =>
            {
                Label("Today", fontWeight: 600);
                CheckBox(new Signal<bool>(true), text: "Water the plants");
                CheckBox(new Signal<bool>(false), text: "Call the bank");
            }),
        };
        using var ui = Launch(item, new HeadlessOptions { ColorScheme = scheme });
        Shown(ui).Press();
        ui.SwitchTo(item.PanelWindow!, focus: false);
        Expect(ui).ToMatchScreenshot($"status-item-panel-{(scheme == ColorScheme.Dark ? "dark" : "light")}");
    }
}
