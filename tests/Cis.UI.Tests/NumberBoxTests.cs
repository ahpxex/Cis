using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A text box for a number: typed and committed, stepped by keys and its stepper, in the culture's format.</summary>
public class NumberBoxTests
{
    private static (UIHarness Ui, NumberBox Box) Make(Signal<double> value, double minimum = 0, double maximum = 100, double step = 1, int decimals = 0,
        Theme? theme = null, bool checkFrames = true)
    {
        var ui = new UIHarness(Window("Numbers", size: new Size(300, 120), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 8, content: () =>
            {
                NumberBox(value, minimum: minimum, maximum: maximum, step: step, decimals: decimals, accessibilityLabel: "Copies", width: 120,
                    horizontalAlignment: Alignment.Start);
                Button("Print");
            })), checkFrames: checkFrames);
        ui.Frames();
        return (ui, (NumberBox)((Panel)ui.Window.Content!).GetChild(0));
    }

    private static void TypeOver(UIHarness ui, string text)
    {
        ui.Driver.Click(ui.Driver.Find("Copies", AccessibilityRole.TextField));
        ((TextBox)ui.Window.FocusedElement!).SelectAll();
        ui.Driver.Type(text);
    }

    [Fact]
    public void What_is_typed_becomes_the_value_on_Enter_or_as_focus_leaves_within_the_bounds()
    {
        var value = new Signal<double>(3);
        var (ui, box) = Make(value);
        using var _ = ui;
        Assert.Equal("3", box.Text);
        TypeOver(ui, "42");
        // Not yet: typing isn't committing.
        Assert.Equal(3, value.Value);
        ui.Press(Key.Enter);
        Assert.Equal(42, value.Value);

        TypeOver(ui, "250");
        ui.Press(Key.Tab);
        Assert.Equal(100, value.Value);
        Assert.Equal("100", box.Text);

        // Not a number: put back.
        TypeOver(ui, "many");
        ui.Press(Key.Tab);
        Assert.Equal(100, value.Value);
        Assert.Equal("100", box.Text);
    }

    [Fact]
    public void Escape_puts_back_what_was_typed_and_with_nothing_typed_goes_on()
    {
        var value = new Signal<double>(7);
        var (ui, box) = Make(value);
        using var _ = ui;
        TypeOver(ui, "70");
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal("7", box.Text);
        Assert.Equal(7, value.Value);
        Assert.False(ui.Press(Key.Escape));
    }

    [Fact]
    public void Up_and_Down_step_it_Page_keys_by_ten_steps_within_the_bounds()
    {
        var value = new Signal<double>(0.5);
        var (ui, box) = Make(value, minimum: 0, maximum: 2, step: 0.25, decimals: 2);
        using var _ = ui;
        ui.Driver.Click(ui.Driver.Find("Copies", AccessibilityRole.TextField));
        ui.Press(Key.ArrowUp);
        Assert.Equal(0.75, value.Value);
        Assert.Equal((0.75).ToString("N2", CultureInfo.CurrentCulture), box.Text);
        ui.Press(Key.PageUp);
        Assert.Equal(2, value.Value);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        Assert.Equal(1.5, value.Value);
        ui.Press(Key.PageDown);
        Assert.Equal(0, value.Value);

        // What was typed is committed first.
        TypeOver(ui, "1");
        ui.Press(Key.ArrowUp);
        Assert.Equal(1.25, value.Value);
    }

    /// <summary>
    /// In a box too short for two full-size chevrons meeting in the middle (a small font: the system's text measured a
    /// box 28.5 points tall, its stepper 20.5), the chevrons shrink to fit, neither running past the stepper, which the
    /// layout audit checks every frame; at every height from that up, and in a box of the usual size they keep theirs.
    /// </summary>
    [Fact]
    public void In_a_short_box_the_stepper_s_chevrons_shrink_to_fit_it()
    {
        foreach (var size in s_fontSizes)
        {
            var (ui, box) = Make(new Signal<double>(5), theme: Theme.Light with { FontSize = size });
            using (ui)
            {
                var stepper = box.GetChild(0);
                for (var i = 0; i < stepper.ChildCount; i++)
                {
                    var half = stepper.GetChild(i);
                    Assert.InRange(half.Bounds.Y, 0, stepper.Bounds.Height - half.Bounds.Height);
                }
                Assert.True(stepper.Bounds.Height >= 22 || stepper.GetChild(0).Bounds.Height < 12, $"at {size} points");
            }
        }
        var (usual, usualBox) = Make(new Signal<double>(5), theme: Theme.Light with { FontSize = 18 });
        using (usual) Assert.Equal(12, usualBox.GetChild(0).GetChild(0).Bounds.Height);
    }

    /// <summary>
    /// Given a height other than it measured (shorter or taller than its text needs), the box's stepper is measured
    /// again for the height it gets as it is arranged: the chevrons fit it (full size once there is room), the layout
    /// audit passes, and the window settles rather than measuring at one height and arranging at another frame after frame.
    /// </summary>
    [Fact]
    public void Given_another_height_its_stepper_fits_the_height_it_gets_and_the_layout_settles()
    {
        var height = new Signal<float>(18);
        NumberBox? box = null;
        using var ui = new UIHarness(Window("Numbers", size: new Size(300, 160), content: () =>
            StackPanel(padding: 16, content: () =>
                box = NumberBox(new Signal<double>(5), accessibilityLabel: "Copies", width: 120, height: height, horizontalAlignment: Alignment.Start))));
        foreach (var given in (float[])[18, 22, 26, 30, 40, 64, 20])
        {
            height.Value = given;
            ui.Frames();
            Assert.False(box!.IsLayoutDirty, $"at {given} points");
            var stepper = box.GetChild(0);
            Assert.Equal(given - 8, stepper.Bounds.Height);
            var up = stepper.GetChild(0);
            var down = stepper.GetChild(1);
            Assert.Equal(Math.Clamp(MathF.Floor(((given - 8) / 2) + 1), 0, 12), up.Bounds.Height);
            Assert.InRange(up.Bounds.Y, 0, stepper.Bounds.Height - up.Bounds.Height);
            Assert.InRange(down.Bounds.Y, 0, stepper.Bounds.Height - down.Bounds.Height);
            // Nothing left to lay out: another frame changes nothing.
            Assert.Equal(0, ui.Frames());
        }
    }

    private static readonly float[] s_fontSizes = [9, 10, 11, 12, 13, 13.5f, 14];

    [Fact]
    public void Its_stepper_steps_it_and_held_repeats_until_the_bound()
    {
        var value = new Signal<double>(95);
        var (ui, box) = Make(value);
        using var _ = ui;
        var bounds = box.BoundsInWindow;
        var up = new Point(bounds.Right - 12, bounds.Y + (bounds.Height / 4) + 1);
        var down = new Point(bounds.Right - 12, bounds.Bottom - (bounds.Height / 4) - 1);
        ui.Driver.Click(down);
        Assert.Equal(94, value.Value);
        // The keyboard came to the box.
        Assert.Same(box, ui.Window.FocusedElement);

        ui.Driver.Down(up);
        Assert.Equal(95, value.Value);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(400));
        Assert.Equal(96, value.Value);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(600));
        Assert.Equal(100, value.Value);
        ui.Driver.Up(up);
        ui.Frames();
    }

    [Fact]
    public void Held_its_stepper_repeats_as_a_held_key_does_by_the_users_setting()
    {
        var value = new Signal<double>(10);
        var (ui, box) = Make(value);
        using var _ = ui;
        ui.Platform.SetInputSettings(InputSettings.Default with { RepeatDelay = TimeSpan.FromMilliseconds(250), RepeatInterval = TimeSpan.FromMilliseconds(30) });
        var bounds = box.BoundsInWindow;
        var up = new Point(bounds.Right - 12, bounds.Y + (bounds.Height / 4) + 1);
        ui.Driver.Down(up);
        Assert.Equal(11, value.Value);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(249));
        Assert.Equal(11, value.Value);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(1));
        Assert.Equal(12, value.Value);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(90));
        Assert.Equal(15, value.Value);
        ui.Driver.Up(up);
        ui.Frames();
    }

    [Fact]
    public void Assistive_technology_increments_and_decrements_the_field()
    {
        var value = new Signal<double>(10);
        var (ui, _) = Make(value);
        using var __ = ui;
        var field = ui.Driver.Find("Copies", AccessibilityRole.TextField);
        Assert.True(field.Actions.HasFlag(AccessibilityActions.Increment));
        Assert.True(field.Perform(AccessibilityActions.Increment));
        ui.Frames();
        Assert.Equal(11, value.Value);
        Assert.Equal("11", ui.Driver.Find("Copies", AccessibilityRole.TextField).Value);
        Assert.True(field.Perform(AccessibilityActions.Decrement));
        Assert.True(field.Perform(AccessibilityActions.Decrement));
        ui.Frames();
        Assert.Equal(9, value.Value);
    }

    [Fact]
    public void Text_assistive_technology_sets_becomes_the_value_at_once()
    {
        var value = new Signal<double>(10);
        var (ui, box) = Make(value);
        using var __ = ui;
        var field = ui.Driver.Find("Copies", AccessibilityRole.TextField);
        Assert.True(field.Actions.HasFlag(AccessibilityActions.SetValue));
        Assert.True(field.SetValue("42"));
        ui.Frames();
        Assert.Equal(42, value.Value);
        Assert.Equal("42", box.Text);

        // What isn't a number puts the value's text back.
        Assert.True(field.SetValue("many"));
        ui.Frames();
        Assert.Equal(42, value.Value);
        Assert.Equal("42", box.Text);
    }

    [Fact]
    public void It_shows_and_reads_numbers_in_the_culture_s_format()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var value = new Signal<double>(1234.5);
            var (ui, box) = Make(value, maximum: 1e6, decimals: 1);
            using var _ = ui;
            Assert.Equal("1.234,5", box.Text);
            TypeOver(ui, "2.000,25");
            ui.Press(Key.Enter);
            Assert.Equal(2000.3, value.Value);
            Assert.Equal("2.000,3", box.Text);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_number_box_draws_in_both_themes(string scheme)
    {
        var value = new Signal<double>(100);
        var (ui, _) = Make(value, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        using var __ = ui;
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"number-box-{scheme}");
    }

    [Fact]
    public void With_focus_and_nothing_changing_its_frames_allocate_nothing()
    {
        var value = new Signal<double>(5);
        var (ui, _) = Make(value, checkFrames: false);
        using var __ = ui;
        ui.Driver.Click(ui.Driver.Find("Copies", AccessibilityRole.TextField));
        void Go()
        {
            for (var i = 0; i < 4; i++)
            {
                ui.Platform.AdvanceTime(InputSettings.Default.CaretBlink!.Value.Shown);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Go();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Go));
    }
}
