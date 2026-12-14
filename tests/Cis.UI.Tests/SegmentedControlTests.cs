using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Segmented controls: choices side by side in a track, one chosen, one stop for Tab, read as a radio group.</summary>
public class SegmentedControlTests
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

    private enum View
    {
        Grid,
        List,
        Columns,
    }

    [Fact]
    public void The_pill_slides_to_the_choice_unless_the_user_asks_for_less_motion()
    {
        foreach (var reduces in new[] { false, true })
        {
            var chosen = new Signal<string>("Day");
            using var ui = new UIHarness(Window("Segments", size: new Size(300, 80), content: () =>
                SegmentedControl(chosen, ["Day", "Week", "Month"], accessibilityLabel: "Range")), new HeadlessOptions { ReducesMotion = reduces });
            ui.Frames();
            var before = ui.View.Pixels.ToArray();
            chosen.Value = "Month";
            Assert.Equal(1, ui.Platform.RenderFrames());
            var first = ui.View.Pixels.ToArray();
            ui.Settle();
            var rest = ui.View.Pixels.ToArray();
            Assert.NotEqual(before, rest);
            // Sliding, the first frame shows the pill on its way; with less motion, already where it rests.
            if (reduces) Assert.Equal(rest, first);
            else Assert.NotEqual(rest, first);
        }
    }

    /// <summary>Texts, icons with texts, icons alone, none chosen, and a disabled one: in both themes at 2×.</summary>
    [Fact]
    public void Segmented_controls_draw_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(spacing: 10, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            SegmentedControl(new Signal<string>("Week"), ["Day", "Week", "Month", "Year"], accessibilityLabel: "Range");
            SegmentedControl(new Signal<View>(View.List), [View.Grid, View.List, View.Columns], accessibilityLabel: "View",
                itemIcon: v => v switch { View.Grid => Icons.Grid, View.List => Icons.List, _ => Icons.Columns });
            StackPanel(orientation: Orientation.Horizontal, spacing: 10, content: () =>
            {
                SegmentedControl(new Signal<View>(View.Columns), [View.Grid, View.List, View.Columns], accessibilityLabel: "View", iconsOnly: true,
                    itemIcon: v => v switch { View.Grid => Icons.Grid, View.List => Icons.List, _ => Icons.Columns });
                SegmentedControl(new Signal<string>(""), ["Off", "On"], accessibilityLabel: "Nothing chosen");
                SegmentedControl(new Signal<string>("On"), ["Off", "On"], accessibilityLabel: "Disabled", enabled: false);
            });
        });
        using var ui = new UIHarness(Window("Segments", size: new Size(360, 294), content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "segmented-controls");
    }

    [Fact]
    public void The_segments_are_equally_wide_as_the_widest_asks_and_share_less_room_with_an_ellipsis()
    {
        SegmentedControl? wide = null;
        SegmentedControl? narrow = null;
        using var ui = new UIHarness(Window("Segments", size: new Size(600, 200), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            wide = SegmentedControl(new Signal<string>("A"), ["A", "A much longer choice", "C"], horizontalAlignment: Alignment.Start);
            narrow = SegmentedControl(new Signal<string>("A"), ["A", "A much longer choice", "C"], width: 150, horizontalAlignment: Alignment.Start);
        })));
        ui.Frames();
        var widths = Enumerable.Range(0, 3).Select(i => wide!.GetChild(i).Bounds.Width).ToArray();
        Assert.All(widths, w => Assert.Equal(widths[0], w, 1f));
        Assert.Equal((widths[0] * 3) + (2 * UI.SegmentedControl.Inset), wide!.Bounds.Width, 1f);
        // The segments tile the track.
        Assert.Equal(wide.GetChild(0).Bounds.Right, wide.GetChild(1).Bounds.X, 0.01f);

        Assert.Equal(150, narrow!.Bounds.Width, 0.5f);
        for (var i = 0; i < 3; i++) Assert.Equal((150 - (2 * UI.SegmentedControl.Inset)) / 3, narrow.GetChild(i).Bounds.Width, 1f);
        Assert.Contains("A much longer choice", ui.Window.DescribeLayout(), StringComparison.Ordinal);
    }

    /// <summary>
    /// At the width it asks for, no segment's text is cut short: the segments' edges land on whole points, so each
    /// asks for a whole number of them, whatever the widest text measures. (Asking for the widest's width exactly gave
    /// some segments a fraction of a point less, and “Month” among “Day”, “Week” and “Year” read “Mon…”.)
    /// </summary>
    [Fact]
    public void At_the_width_it_asks_for_no_segment_s_text_is_cut_short()
    {
        string[][] sets =
        [
            ["Day", "Week", "Month", "Year"],
            ["Light", "Dark"],
            ["Grid", "List", "Columns"],
            ["Small", "Medium", "Large", "Extra large"],
            ["One", "Two", "Three", "Four", "Five", "Six", "Seven"],
        ];
        var controls = new List<SegmentedControl>();
        using var ui = new UIHarness(Window("Segments", size: new Size(900, 1400), content: () => StackPanel(padding: new Thickness(10.25f, 10), spacing: 8, content: () =>
        {
            // At sizes that measure the text to fractions of a point.
            foreach (var size in s_fractionalSizes)
            {
                var theme = Theme.Light with { FontSize = size };
                foreach (var items in sets)
                {
                    controls.Add(SegmentedControl(new Signal<string>(items[^1]), items, theme: theme, horizontalAlignment: Alignment.Start));
                    controls.Add(SegmentedControl(new Signal<string>(items[0]), items, itemIcon: _ => Icons.Star, theme: theme,
                        horizontalAlignment: Alignment.Start, margin: new Thickness(0.5f, 0, 0, 0)));
                }
            }
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }));
        ui.Frames();
        foreach (var control in controls)
        {
            for (var i = 0; i < control.ChildCount; i++)
            {
                var label = Descendants(control.GetChild(i)).OfType<Label>().Single();
                Assert.False(label.IsTruncated, $"“{label.Text}” is cut short at {control.GetChild(i).Bounds.Width} points");
            }
        }
    }

    private static readonly float[] s_fractionalSizes = [12.3f, 13.7f, 14.1f];

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }

    [Fact]
    public void It_is_one_stop_for_Tab_and_the_arrows_Home_and_End_choose_without_going_around()
    {
        var range = new Signal<string>("Week");
        var changes = new List<string>();
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 150), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Button("Before");
            SegmentedControl(range, ["Day", "Week", "Month", "Year"], accessibilityLabel: "Range", onChanged: changes.Add);
            Button("After");
        })));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        var control = Assert.IsType<SegmentedControl>(ui.Window.FocusedElement);
        Assert.True(control.IsFocusVisible);

        ui.Press(Key.ArrowRight);
        Assert.Equal("Month", range.Value);
        ui.Press(Key.ArrowDown);
        Assert.Equal("Year", range.Value);
        // At the end it stays.
        ui.Press(Key.ArrowRight);
        Assert.Equal("Year", range.Value);
        ui.Press(Key.Home);
        Assert.Equal("Day", range.Value);
        ui.Press(Key.ArrowLeft);
        Assert.Equal("Day", range.Value);
        ui.Press(Key.End);
        Assert.Equal("Year", range.Value);
        ui.Press(Key.ArrowUp);
        Assert.Equal("Month", range.Value);
        Assert.Equal(["Month", "Year", "Day", "Year", "Month"], changes);
        ui.Settle();

        // The next Tab leaves it.
        Assert.True(ui.Press(Key.Tab));
        Assert.IsType<Button>(ui.Window.FocusedElement);
    }

    [Fact]
    public void A_press_chooses_the_segment_released_over_and_focuses_the_control_without_a_ring()
    {
        var range = new Signal<string>("Day");
        SegmentedControl? control = null;
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            control = SegmentedControl(range, ["Day", "Week", "Month"], horizontalAlignment: Alignment.Start))));
        ui.Frames();
        var month = control!.GetChild(2).BoundsInWindow.Center;
        ui.Click(month.X, month.Y);
        ui.Settle();
        Assert.Equal("Month", range.Value);
        Assert.Same(control, ui.Window.FocusedElement);
        Assert.False(control.IsFocusVisible);

        // Released elsewhere, it chooses nothing.
        var week = control.GetChild(1).BoundsInWindow.Center;
        ui.Down(week.X, week.Y);
        ui.Move(month.X, month.Y, buttons: PointerButtons.Primary);
        ui.Up(month.X, month.Y);
        ui.Settle();
        Assert.Equal("Month", range.Value);
    }

    [Fact]
    public void It_reads_as_a_radio_group_of_radio_buttons_which_assistive_technology_can_press()
    {
        var view = new Signal<View>(View.Grid);
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            SegmentedControl(view, [View.Grid, View.List, View.Columns], accessibilityLabel: "View", iconsOnly: true,
                itemText: v => $"As {v}".ToLowerInvariant(), itemIcon: v => v switch { View.Grid => Icons.Grid, View.List => Icons.List, _ => Icons.Columns }))));
        ui.Frames();
        var group = Assert.Single(Nodes(ui.View.Accessibility!), n => n.Role == AccessibilityRole.RadioGroup);
        Assert.Equal("View", group.Label);
        var segments = ChildrenOf(group);
        Assert.Equal(["as grid", "as list", "as columns"], segments.Select(s => s.Label));
        Assert.All(segments, s => Assert.Equal(AccessibilityRole.RadioButton, s.Role));
        Assert.Equal([true, false, false], segments.Select(s => (s.States & AccessibilityStates.Checked) != 0));

        Assert.True(segments[2].Perform(AccessibilityActions.Press));
        ui.Settle();
        Assert.Equal(View.Columns, view.Value);
        Assert.Equal([false, false, true], segments.Select(s => (s.States & AccessibilityStates.Checked) != 0));

        // The app's choice shows.
        view.Value = View.List;
        ui.Settle();
        Assert.Equal([false, true, false], segments.Select(s => (s.States & AccessibilityStates.Checked) != 0));
    }

    [Fact]
    public void It_follows_its_items_making_no_choice_once_the_chosen_one_is_gone()
    {
        var items = new ReactiveList<string>(["Day", "Week", "Month"]);
        var range = new Signal<string>("Month");
        SegmentedControl? control = null;
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            control = SegmentedControl(range, items, horizontalAlignment: Alignment.Start))));
        ui.Frames();
        Assert.Equal(2, control!.SelectedIndex);
        items.Insert(0, "Hour");
        ui.Settle();
        Assert.Equal(4, control.ChildCount);
        Assert.Equal(3, control.SelectedIndex);
        items.RemoveAt(3);
        ui.Settle();
        Assert.Equal(3, control.ChildCount);
        Assert.Equal(-1, control.SelectedIndex);
        // The selection keeps what it held; choosing again sets it.
        Assert.Equal("Month", range.Value);
        var day = control.GetChild(1).BoundsInWindow.Center;
        ui.Click(day.X, day.Y);
        ui.Settle();
        Assert.Equal("Day", range.Value);
    }

    [Fact]
    public void Given_a_read_and_a_write_choosing_goes_through_the_app_which_may_keep_its_own_and_a_plain_value_is_held_by_the_control()
    {
        // The app takes any view but Columns, and is told only of what the user chose, not of what it set itself.
        var view = new Signal<View>(View.Grid);
        var written = new List<View>();
        var chosen = new Binding<View>(() => view.Value, wanted =>
        {
            written.Add(wanted);
            if (wanted != View.Columns) view.Value = wanted;
        });
        var changed = new List<View>();
        SegmentedControl? control = null, held = null;
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 160), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            control = SegmentedControl(chosen, [View.Grid, View.List, View.Columns], onChanged: changed.Add, accessibilityLabel: "View");
            held = SegmentedControl<View>(View.List, [View.Grid, View.List, View.Columns], accessibilityLabel: "Kept");
        })));
        ui.Frames();
        Assert.Equal(0, control!.SelectedIndex);

        var list = control.GetChild(1).BoundsInWindow.Center;
        ui.Click(list.X, list.Y);
        ui.Settle();
        Assert.Equal([View.List], written);
        Assert.Equal(View.List, view.Value);
        Assert.Equal(1, control.SelectedIndex);

        // Refused, the pill goes back to what the app holds, and nothing is said to have changed.
        var columns = control.GetChild(2).BoundsInWindow.Center;
        ui.Click(columns.X, columns.Y);
        ui.Settle();
        Assert.Equal([View.List, View.Columns], written);
        Assert.Equal(1, control.SelectedIndex);
        Assert.Equal([View.List], changed);

        // The app's own change shows, and isn't written back.
        view.Value = View.Grid;
        ui.Settle();
        Assert.Equal(0, control.SelectedIndex);
        Assert.Equal([View.List, View.Columns], written);

        // A plain value is where the choice starts; the control keeps what the user chooses.
        Assert.Equal(1, held!.SelectedIndex);
        var grid = held.GetChild(0).BoundsInWindow.Center;
        ui.Click(grid.X, grid.Y);
        ui.Settle();
        Assert.Equal(0, held.SelectedIndex);
    }

    [Fact]
    public void Choosing_with_the_arrow_keys_allocates_nothing()
    {
        var range = new Signal<string>("Day");
        SegmentedControl? control = null;
        using var ui = new UIHarness(Window("Segments", size: new Size(400, 120), content: () => StackPanel(padding: 10, content: () =>
            control = SegmentedControl(range, ["Day", "Week", "Month", "Year"], horizontalAlignment: Alignment.Start))), checkFrames: false);
        ui.Frames();
        Assert.True(control!.Focus());
        void Move()
        {
            for (var i = 0; i < 6; i++)
            {
                ui.Press(i < 3 ? Key.ArrowRight : Key.ArrowLeft);
                ui.Platform.AdvanceTime(UI.SegmentedControl.SlideTime);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Move();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Move));
    }
}
