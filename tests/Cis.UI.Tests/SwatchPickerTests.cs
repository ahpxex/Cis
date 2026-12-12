using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Swatch pickers: colors as discs, one ringed, one stop for Tab, read as a radio group named by the colors.</summary>
public class SwatchPickerTests
{
    private static List<IAccessibilityNode> Nodes(IAccessibilityTree tree)
    {
        var found = new List<IAccessibilityNode>();
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var pending = new Stack<IAccessibilityNode>(children);
        while (pending.TryPop(out var node))
        {
            found.Add(node);
            children.Clear();
            node.GetChildren(children);
            foreach (var child in children) pending.Push(child);
        }
        return found;
    }

    private static List<IAccessibilityNode> ChildrenOf(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    private enum Tint
    {
        Red,
        Orange,
        Yellow,
        Green,
        Blue,
        Purple,
        Graphite,
    }

    /// <summary>The colors, lighter in the dark theme as an app's accents are.</summary>
    private static Color ColorOf(Tint tint, Theme theme)
    {
        var dark = theme.ColorScheme == ColorScheme.Dark;
        return tint switch
        {
            Tint.Red => dark ? Color.FromRgb(255, 69, 58) : Color.FromRgb(255, 59, 48),
            Tint.Orange => dark ? Color.FromRgb(255, 159, 10) : Color.FromRgb(255, 149, 0),
            Tint.Yellow => dark ? Color.FromRgb(255, 214, 10) : Color.FromRgb(255, 204, 0),
            Tint.Green => dark ? Color.FromRgb(48, 209, 88) : Color.FromRgb(52, 199, 89),
            Tint.Blue => dark ? Color.FromRgb(10, 132, 255) : Color.FromRgb(0, 122, 255),
            Tint.Purple => dark ? Color.FromRgb(191, 90, 242) : Color.FromRgb(175, 82, 222),
            _ => dark ? Color.FromRgb(152, 152, 157) : Color.FromRgb(142, 142, 147),
        };
    }

    /// <summary>One chosen and focused, larger discs, the background's own color chosen, none chosen, disabled; both themes at 2×.</summary>
    [Fact]
    public void Swatch_pickers_draw_in_both_themes()
    {
        Color[] plain = [Colors.White, Colors.Black, Color.FromRgb(128, 128, 128)];
        void Sheet(Theme theme) => StackPanel(spacing: 12, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            SwatchPicker(new Signal<Tint>(Tint.Blue), Enum.GetValues<Tint>(), ColorOf, accessibilityLabel: "Accent");
            StackPanel(orientation: Orientation.Horizontal, spacing: 16, content: () =>
            {
                SwatchPicker(new Signal<Tint>(Tint.Green), [Tint.Red, Tint.Green, Tint.Blue], ColorOf, swatchSize: 28, spacing: 8, accessibilityLabel: "Larger");
                SwatchPicker(new Signal<Color>(theme.ColorScheme == ColorScheme.Dark ? Colors.Black : Colors.White), plain, static (c, _) => c, accessibilityLabel: "Plain");
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 16, content: () =>
            {
                SwatchPicker(new Signal<Tint>((Tint)(-1)), [Tint.Red, Tint.Green, Tint.Blue], ColorOf, accessibilityLabel: "Nothing chosen");
                SwatchPicker(new Signal<Tint>(Tint.Yellow), [Tint.Red, Tint.Yellow, Tint.Blue], ColorOf, accessibilityLabel: "Disabled", enabled: false);
            });
        });
        using var ui = new UIHarness(Window("Swatches", size: new Size(260, 256), content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        // The first, focused from the keyboard: its ring is around the chosen disc.
        Assert.True(ui.Press(Key.Tab));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "swatch-pickers");
    }

    [Fact]
    public void The_discs_wrap_onto_more_lines_when_the_width_needs_and_up_and_down_move_between_them()
    {
        SwatchPicker? picker = null;
        using var ui = new UIHarness(Window("Swatches", size: new Size(300, 200), content: () => StackPanel(padding: 10, content: () =>
            picker = SwatchPicker(new Signal<Tint>(Tint.Red), Enum.GetValues<Tint>(), ColorOf, width: 100, horizontalAlignment: Alignment.Start))));
        ui.Frames();
        // 22 wide with 6 between: three to a line of 100, in three lines.
        Assert.Equal(new Rect(28, 0, 22, 22), picker!.GetChild(1).Bounds);
        Assert.Equal(new Rect(0, 28, 22, 22), picker.GetChild(3).Bounds);
        Assert.Equal(new Rect(0, 56, 22, 22), picker.GetChild(6).Bounds);
        Assert.Equal(78, picker.Bounds.Height);

        // Up and down go to the disc above or below, staying where there is none.
        Assert.True(picker.Focus());
        ui.Press(Key.ArrowDown);
        Assert.Equal(3, picker.SelectedIndex);
        ui.Press(Key.ArrowDown);
        Assert.Equal(6, picker.SelectedIndex);
        ui.Press(Key.ArrowDown);
        Assert.Equal(6, picker.SelectedIndex);
        ui.Press(Key.ArrowUp);
        Assert.Equal(3, picker.SelectedIndex);
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowRight);
        ui.Press(Key.ArrowDown);
        Assert.Equal(5, picker.SelectedIndex);
    }

    [Fact]
    public void It_is_one_stop_for_Tab_and_the_arrows_Home_and_End_choose_without_going_around()
    {
        var tint = new Signal<Tint>(Tint.Orange);
        var changes = new List<Tint>();
        using var ui = new UIHarness(Window("Swatches", size: new Size(400, 150), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Button("Before");
            SwatchPicker(tint, Enum.GetValues<Tint>(), ColorOf, accessibilityLabel: "Color", onChanged: changes.Add, horizontalAlignment: Alignment.Start);
            Button("After");
        })));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        var picker = Assert.IsType<SwatchPicker>(ui.Window.FocusedElement);
        Assert.True(picker.IsFocusVisible);

        ui.Press(Key.ArrowRight);
        Assert.Equal(Tint.Yellow, tint.Value);
        ui.Press(Key.ArrowDown);
        Assert.Equal(Tint.Green, tint.Value);
        ui.Press(Key.End);
        Assert.Equal(Tint.Graphite, tint.Value);
        ui.Press(Key.ArrowRight);
        Assert.Equal(Tint.Graphite, tint.Value);
        ui.Press(Key.Home);
        Assert.Equal(Tint.Red, tint.Value);
        ui.Press(Key.ArrowUp);
        Assert.Equal(Tint.Red, tint.Value);
        Assert.Equal([Tint.Yellow, Tint.Green, Tint.Graphite, Tint.Red], changes);
        ui.Frames();

        Assert.True(ui.Press(Key.Tab));
        Assert.IsType<Button>(ui.Window.FocusedElement);
    }

    [Fact]
    public void A_press_chooses_the_disc_released_over_and_focuses_the_picker_without_a_ring()
    {
        var tint = new Signal<Tint>(Tint.Red);
        SwatchPicker? picker = null;
        using var ui = new UIHarness(Window("Swatches", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            picker = SwatchPicker(tint, Enum.GetValues<Tint>(), ColorOf, horizontalAlignment: Alignment.Start))));
        ui.Frames();
        var blue = picker!.GetChild(4).BoundsInWindow.Center;
        ui.Click(blue.X, blue.Y);
        ui.Frames();
        Assert.Equal(Tint.Blue, tint.Value);
        Assert.Same(picker, ui.Window.FocusedElement);
        Assert.False(picker.IsFocusVisible);

        // Released elsewhere, it chooses nothing.
        var green = picker.GetChild(3).BoundsInWindow.Center;
        ui.Down(green.X, green.Y);
        ui.Move(blue.X, blue.Y, buttons: PointerButtons.Primary);
        ui.Up(blue.X, blue.Y);
        ui.Frames();
        Assert.Equal(Tint.Blue, tint.Value);
    }

    [Fact]
    public void It_reads_as_a_radio_group_of_radio_buttons_named_by_the_colors_which_assistive_technology_can_press()
    {
        var tint = new Signal<Tint>(Tint.Red);
        using var ui = new UIHarness(Window("Swatches", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            SwatchPicker(tint, [Tint.Red, Tint.Green, Tint.Blue], ColorOf, itemText: t => $"{t} tint", accessibilityLabel: "List color"))));
        ui.Frames();
        var group = Assert.Single(Nodes(ui.View.Accessibility!), n => n.Role == AccessibilityRole.RadioGroup);
        Assert.Equal("List color", group.Label);
        var swatches = ChildrenOf(group);
        Assert.Equal(["Red tint", "Green tint", "Blue tint"], swatches.Select(s => s.Label));
        Assert.All(swatches, s => Assert.Equal(AccessibilityRole.RadioButton, s.Role));
        Assert.Equal([true, false, false], swatches.Select(s => (s.States & AccessibilityStates.Checked) != 0));

        Assert.True(swatches[2].Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(Tint.Blue, tint.Value);
        Assert.Equal([false, false, true], swatches.Select(s => (s.States & AccessibilityStates.Checked) != 0));

        tint.Value = Tint.Green;
        ui.Frames();
        Assert.Equal([false, true, false], swatches.Select(s => (s.States & AccessibilityStates.Checked) != 0));
    }

    [Fact]
    public void The_colors_follow_the_theme_and_the_items_making_no_choice_once_the_chosen_one_is_gone()
    {
        var theme = new Signal<Theme>(Theme.Light);
        var items = new ReactiveList<Tint>([Tint.Red, Tint.Green, Tint.Blue]);
        var tint = new Signal<Tint>(Tint.Blue);
        SwatchPicker? picker = null;
        using var ui = new UIHarness(Window("Swatches", size: new Size(400, 120), theme: _ => theme.Value, content: () => StackPanel(padding: 10, content: () =>
            picker = SwatchPicker(tint, items, ColorOf, horizontalAlignment: Alignment.Start))));
        ui.Frames();
        Assert.Equal(ColorOf(Tint.Blue, Theme.Light), picker!.Colors[2]);
        theme.Value = Theme.Dark;
        ui.Frames();
        Assert.Equal(ColorOf(Tint.Blue, Theme.Dark), picker.Colors[2]);

        items.Insert(0, Tint.Purple);
        ui.Frames();
        Assert.Equal(4, picker.ChildCount);
        Assert.Equal(3, picker.SelectedIndex);
        items.RemoveAt(3);
        ui.Frames();
        Assert.Equal(3, picker.ChildCount);
        Assert.Equal(-1, picker.SelectedIndex);
        Assert.Equal(Tint.Blue, tint.Value);
    }

    [Fact]
    public void Moving_the_choice_back_and_forth_allocates_nothing()
    {
        var tint = new Signal<Tint>(Tint.Red);
        SwatchPicker? picker = null;
        using var ui = new UIHarness(Window("Swatches", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            picker = SwatchPicker(tint, Enum.GetValues<Tint>(), ColorOf, horizontalAlignment: Alignment.Start))), checkFrames: false);
        ui.Frames();
        Assert.True(picker!.Focus());
        void Move()
        {
            for (var i = 0; i < 6; i++)
            {
                ui.Press(i < 3 ? Key.ArrowRight : Key.ArrowLeft);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Move();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Move));
    }
}
