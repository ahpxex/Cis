using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A field holding a time of day whose parts are changed one at a time.</summary>
public class TimePickerTests
{
    private static (UIHarness Ui, TimePicker Picker) Make(Signal<TimeOnly?> time, bool seconds = false, int minuteIncrement = 1, Theme? theme = null,
        bool checkFrames = true)
    {
        var ui = new UIHarness(Window("Times", size: new Size(300, 160), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 8, content: () =>
            {
                Button("Before");
                TimePicker(time, showsSeconds: seconds, minuteIncrement: minuteIncrement, accessibilityLabel: "Starts", horizontalAlignment: Alignment.Start);
                Button("After");
            })), checkFrames: checkFrames);
        ui.Frames();
        return (ui, (TimePicker)((Panel)ui.Window.Content!).GetChild(1));
    }

    private static void In(string culture, Action test)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            test();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static List<IAccessibilityNode> Parts(UIHarness ui) => ui.Driver.FindAll(role: AccessibilityRole.SpinButton);

    [Fact]
    public void It_shows_the_culture_s_parts_in_its_order()
    {
        In("en-US", () =>
        {
            var (ui, _) = Make(new Signal<TimeOnly?>(new TimeOnly(21, 5)));
            using var _ = ui;
            Assert.Equal(["Hour", "Minute", "AM/PM"], Parts(ui).Select(p => p.Label));
            Assert.Equal(["9", "5", "PM"], Parts(ui).Select(p => p.Value));
        });
        In("de-DE", () =>
        {
            var (ui, _) = Make(new Signal<TimeOnly?>(new TimeOnly(21, 5, 30)), seconds: true);
            using var _ = ui;
            Assert.Equal(["Hour", "Minute", "Second"], Parts(ui).Select(p => p.Label));
            Assert.Equal(["21", "5", "30"], Parts(ui).Select(p => p.Value));
        });
        In("ko-KR", () =>
        {
            var (ui, _) = Make(new Signal<TimeOnly?>(new TimeOnly(9, 0)));
            using var _ = ui;
            // The day's half comes first here.
            Assert.Equal("AM/PM", Parts(ui)[0].Label);
        });
    }

    [Fact]
    public void Tab_stops_once_on_the_part_last_used_and_Left_and_Right_move_between_the_parts()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(9, 30));
            var (ui, picker) = Make(time);
            using var _ = ui;
            ui.Press(Key.Tab);
            ui.Press(Key.Tab);
            Assert.Equal("Hour", ui.Driver.Focused()?.Label);
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowRight);
            Assert.Equal("AM/PM", ui.Driver.Focused()?.Label);
            // At the end it stays.
            ui.Press(Key.ArrowRight);
            Assert.Equal("AM/PM", ui.Driver.Focused()?.Label);
            ui.Press(Key.ArrowLeft);
            Assert.Equal("Minute", ui.Driver.Focused()?.Label);
            ui.Press(Key.Tab);
            Assert.Equal("After", ui.Driver.Focused()?.Label);
            ui.Press(Key.Tab, KeyModifiers.Shift);
            Assert.Equal("Minute", ui.Driver.Focused()?.Label);
            ui.Press(Key.Tab, KeyModifiers.Shift);
            Assert.Equal("Before", ui.Driver.Focused()?.Label);
            Assert.Equal(new TimeOnly(9, 30), time.Value);
            GC.KeepAlive(picker);
        });
    }

    [Fact]
    public void Up_and_Down_step_the_part_round_its_ends_leaving_the_others()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(11, 58));
            var (ui, _) = Make(time, minuteIncrement: 1);
            using var _ = ui;
            ui.Driver.Click("Minute", AccessibilityRole.SpinButton);
            ui.Press(Key.ArrowUp);
            ui.Press(Key.ArrowUp);
            // Round to 0, the hour as it was.
            Assert.Equal(new TimeOnly(11, 0), time.Value);
            ui.Press(Key.ArrowLeft);
            ui.Press(Key.ArrowUp);
            // 12, still AM: the half of the day is its own part.
            Assert.Equal(new TimeOnly(0, 0), time.Value);
            ui.Press(Key.ArrowDown);
            Assert.Equal(new TimeOnly(11, 0), time.Value);
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowDown);
            Assert.Equal(new TimeOnly(23, 0), time.Value);
            Assert.Equal("PM", Parts(ui)[2].Value);
        });
    }

    [Fact]
    public void Minutes_step_by_the_increment_to_its_multiples()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(9, 7));
            var (ui, _) = Make(time, minuteIncrement: 15);
            using var _ = ui;
            ui.Driver.Click("Minute", AccessibilityRole.SpinButton);
            ui.Press(Key.ArrowUp);
            Assert.Equal(new TimeOnly(9, 15), time.Value);
            ui.Press(Key.ArrowUp);
            ui.Press(Key.ArrowUp);
            ui.Press(Key.ArrowUp);
            Assert.Equal(new TimeOnly(9, 0), time.Value);
            ui.Press(Key.ArrowDown);
            Assert.Equal(new TimeOnly(9, 45), time.Value);
        });
    }

    [Fact]
    public void Digits_type_the_part_and_move_on_once_no_digit_could_follow()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(null);
            var (ui, _) = Make(time);
            using var _ = ui;
            Assert.Equal(["", "", ""], Parts(ui).Select(p => p.Value ?? ""));
            ui.Driver.Click("Hour", AccessibilityRole.SpinButton);
            ui.Press(Key.Digit1);
            Assert.Equal(new TimeOnly(1, 0), time.Value);
            Assert.Equal("Hour", ui.Driver.Focused()?.Label);
            ui.Press(Key.Digit0);
            Assert.Equal(new TimeOnly(10, 0), time.Value);
            Assert.Equal("Minute", ui.Driver.Focused()?.Label);
            ui.Press(Key.Digit4);
            ui.Press(Key.Digit5);
            Assert.Equal(new TimeOnly(10, 45), time.Value);
            Assert.Equal("AM/PM", ui.Driver.Focused()?.Label);
            ui.Press(Key.P);
            Assert.Equal(new TimeOnly(22, 45), time.Value);
            ui.Press(Key.A);
            Assert.Equal(new TimeOnly(10, 45), time.Value);

            // A digit no other could follow moves on at once.
            ui.Press(Key.ArrowLeft);
            ui.Press(Key.ArrowLeft);
            ui.Press(Key.Digit7);
            Assert.Equal(new TimeOnly(7, 45), time.Value);
            Assert.Equal("Minute", ui.Driver.Focused()?.Label);
        });
    }

    [Fact]
    public void Assistive_technology_steps_the_parts_and_reads_them_in_a_group()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(9, 30));
            var (ui, _) = Make(time);
            using var _ = ui;
            Assert.True(ui.Driver.Has("Starts", AccessibilityRole.Group));
            var hour = ui.Driver.Find("Hour", AccessibilityRole.SpinButton);
            Assert.True(hour.Perform(AccessibilityActions.Increment));
            Assert.Equal(new TimeOnly(10, 30), time.Value);
            ui.Frames();
            Assert.Equal("10", ui.Driver.Find("Hour", AccessibilityRole.SpinButton).Value);
            Assert.True(ui.Driver.Find("AM/PM", AccessibilityRole.SpinButton).Perform(AccessibilityActions.Decrement));
            Assert.Equal(new TimeOnly(22, 30), time.Value);
        });
    }

    [Fact]
    public void Its_width_doesn_t_change_with_the_time()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(null);
            var (ui, picker) = Make(time);
            using var _ = ui;
            var width = picker.Bounds.Width;
            foreach (var each in (TimeOnly[])[new(1, 1), new(23, 59), new(10, 0), new(12, 11)])
            {
                time.Value = each;
                ui.Frames();
                Assert.Equal(width, picker.Bounds.Width);
            }
        });
    }

    [Fact]
    public void Shortcuts_pass_through_its_parts_to_the_app()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(9, 30));
            var (ui, picker) = Make(time);
            using var _ = ui;
            var heard = new List<Key>();
            picker.KeyDown += e => heard.Add(e.Key);
            ui.Driver.Click("AM/PM", AccessibilityRole.SpinButton);
            ui.Press(Key.P, KeyModifiers.Meta);
            ui.Press(Key.A, KeyModifiers.Control);
            ui.Driver.Click("Minute", AccessibilityRole.SpinButton);
            ui.Press(Key.Digit1, KeyModifiers.Meta);
            ui.Press(Key.ArrowUp, KeyModifiers.Alt);
            Assert.Equal(new TimeOnly(9, 30), time.Value);
            Assert.Equal([Key.P, Key.A, Key.Digit1, Key.ArrowUp], heard);
        });
    }

    /// <summary>With no time, marked invalid, disabled, and with focus on an hour that keeps to its separator.</summary>
    [Fact]
    public void Its_states_draw()
    {
        In("en-US", () =>
        {
            using var ui = new UIHarness(Window("Times", size: new Size(300, 200), theme: Theme.Light, content: () =>
                StackPanel(padding: 16, spacing: 8, content: () =>
                {
                    TimePicker(new Signal<TimeOnly?>(null), accessibilityLabel: "Empty", horizontalAlignment: Alignment.Start);
                    TimePicker(new Signal<TimeOnly?>(new TimeOnly(9, 5)), invalid: true, accessibilityLabel: "Invalid", horizontalAlignment: Alignment.Start);
                    TimePicker(new Signal<TimeOnly?>(new TimeOnly(9, 5)), enabled: false, accessibilityLabel: "Disabled", horizontalAlignment: Alignment.Start);
                    TimePicker(new Signal<TimeOnly?>(new TimeOnly(9, 5, 7)), showsSeconds: true, accessibilityLabel: "Focused", horizontalAlignment: Alignment.Start);
                })));
            ui.Frames();
            ui.Press(Key.Tab);
            ui.Press(Key.Tab);
            ui.Press(Key.Tab);
            ui.Frames();
            Assert.Equal("Hour", ui.Driver.Focused()?.Label);
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "time-picker-states-light");
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_time_picker_draws_in_both_themes(string scheme)
    {
        In("en-US", () =>
        {
            var (ui, _) = Make(new Signal<TimeOnly?>(new TimeOnly(21, 5)), theme: scheme == "dark" ? Theme.Dark : Theme.Light);
            using var __ = ui;
            ui.Driver.Click("Minute", AccessibilityRole.SpinButton);
            ui.Frames();
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"time-picker-{scheme}");
        });
    }

    [Fact]
    public void Stepping_a_part_allocates_nothing()
    {
        In("en-US", () =>
        {
            var time = new Signal<TimeOnly?>(new TimeOnly(9, 30));
            var (ui, _) = Make(time, checkFrames: false);
            using var __ = ui;
            ui.Driver.Click("Minute", AccessibilityRole.SpinButton);
            void Go()
            {
                ui.Press(Key.ArrowUp);
                ui.Platform.RenderFrames();
                ui.Press(Key.ArrowDown);
                ui.Platform.RenderFrames();
            }
            for (var i = 0; i < 40; i++) Go();
            Allocations.SkipUnlessOptimized();
            Assert.Equal(0, Allocations.Measure(Go));
        });
    }
}
