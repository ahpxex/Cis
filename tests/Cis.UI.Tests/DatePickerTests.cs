using System.Globalization;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A field showing a date that opens a calendar to choose another from.</summary>
public class DatePickerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 3, 18, 9, 30, 0, TimeSpan.Zero);

    private static (UIHarness Ui, DatePicker Picker) Make(Signal<DateOnly?> date, DateOnly? minimum = null, Theme? theme = null,
        Action? lostFocus = null, Size? size = null, bool checkFrames = true)
    {
        var ui = new UIHarness(Window("Dates", size: size ?? new Size(320, 380), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 8, content: () =>
            {
                DatePicker(date, minimum: minimum, placeholder: "Choose a date", accessibilityLabel: "Due", horizontalAlignment: Alignment.Start,
                    onLostFocus: lostFocus);
                Button("Done");
            })), new HeadlessOptions { StartTime = s_now }, checkFrames: checkFrames);
        ui.Frames();
        return (ui, (DatePicker)((Panel)ui.Window.Content!).GetChild(0));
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

    private static string Name(DateOnly date) => date.ToString(CultureInfo.CurrentCulture.DateTimeFormat.LongDatePattern, CultureInfo.CurrentCulture);

    private static Calendar OpenCalendar(UIHarness ui) =>
        Assert.IsType<Calendar>(ui.Window.FocusedElement);

    [Fact]
    public void A_press_opens_the_calendar_with_focus_in_it_and_choosing_a_day_closes_it_with_that_date()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var lost = 0;
            var (ui, picker) = Make(date, lostFocus: () => lost++);
            using var _ = ui;
            Assert.Equal("Choose a date", ui.Driver.Find("Due", AccessibilityRole.PopUpButton).Value ?? "Choose a date");
            ui.Driver.Click("Due", AccessibilityRole.PopUpButton);
            Assert.True(picker.IsDropDownOpen);
            var calendar = OpenCalendar(ui);
            Assert.Equal(new DateOnly(2026, 3, 1), calendar.DisplayMonth);

            // Moving through the days isn't choosing.
            ui.Press(Key.ArrowRight);
            ui.Press(Key.ArrowDown);
            Assert.Null(date.Value);
            ui.Press(Key.Enter);
            ui.Frames();
            Assert.False(picker.IsDropDownOpen);
            Assert.Equal(new DateOnly(2026, 3, 26), date.Value);
            Assert.Same(picker, ui.Window.FocusedElement);
            // To the app focus never left the field.
            Assert.Equal(0, lost);
            ui.Frames();
            Assert.Equal(Name(new DateOnly(2026, 3, 26)), ui.Driver.Find("Due", AccessibilityRole.PopUpButton).Value);

            // Opened again, on the date's month, and a press on a day chooses it.
            ui.Press(Key.Space);
            ui.Frames();
            ui.Driver.Click(Name(new DateOnly(2026, 3, 5)), AccessibilityRole.Button);
            ui.Frames();
            Assert.Equal(new DateOnly(2026, 3, 5), date.Value);
            Assert.False(picker.IsDropDownOpen);
            Assert.Same(picker, ui.Window.FocusedElement);
        });
    }

    [Fact]
    public void Escape_and_a_press_outside_close_the_calendar_with_the_date_as_it_was()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 1, 9));
            var (ui, picker) = Make(date);
            using var _ = ui;
            ui.Press(Key.Tab);
            ui.Press(Key.ArrowDown);
            Assert.True(picker.IsDropDownOpen);
            Assert.Equal(new DateOnly(2026, 1, 1), OpenCalendar(ui).DisplayMonth);
            ui.Press(Key.PageDown);
            Assert.True(ui.Press(Key.Escape));
            ui.Frames();
            Assert.False(picker.IsDropDownOpen);
            Assert.Equal(new DateOnly(2026, 1, 9), date.Value);
            Assert.Same(picker, ui.Window.FocusedElement);

            ui.Press(Key.Enter);
            Assert.True(picker.IsDropDownOpen);
            ui.Driver.Click(new Point(300, 370));
            Assert.False(picker.IsDropDownOpen);
            Assert.Equal(new DateOnly(2026, 1, 9), date.Value);
        });
    }

    [Fact]
    public void The_calendar_keeps_the_field_s_bounds_and_follows_a_date_set_while_it_is_open()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 20));
            var (ui, picker) = Make(date, minimum: new DateOnly(2026, 3, 15));
            using var _ = ui;
            ui.Driver.Click("Due", AccessibilityRole.PopUpButton);
            Assert.True(ui.Driver.Find(Name(new DateOnly(2026, 3, 14)), AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));
            for (var i = 0; i < 3; i++) ui.Press(Key.ArrowUp);
            ui.Press(Key.Enter);
            ui.Frames();
            Assert.Equal(new DateOnly(2026, 3, 15), date.Value);

            ui.Press(Key.Enter);
            date.Value = new DateOnly(2026, 6, 2);
            ui.Frames();
            var calendar = OpenCalendar(ui);
            Assert.Equal(new DateOnly(2026, 6, 2), calendar.SelectedDate);
            Assert.Equal(new DateOnly(2026, 6, 1), calendar.DisplayMonth);
            picker.CloseDropDown();
        });
    }

    [Fact]
    public void It_reads_as_a_pop_up_button_whose_value_is_the_whole_date_and_opens_from_assistive_technology()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 12));
            var (ui, picker) = Make(date);
            using var __ = ui;
            var node = ui.Driver.Find("Due", AccessibilityRole.PopUpButton);
            Assert.Equal("Thursday, March 12, 2026", node.Value);
            Assert.True(node.Perform(AccessibilityActions.Press));
            Assert.True(picker.IsDropDownOpen);
            ui.Frames();
            // The calendar's popover is named by the field.
            Assert.True(ui.Driver.Has("Due", AccessibilityRole.Group));
        });
    }

    [Fact]
    public void Its_width_doesn_t_change_with_the_date()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var (ui, picker) = Make(date);
            using var _ = ui;
            var width = picker.Bounds.Width;
            foreach (var day in (DateOnly[])[new(2026, 1, 1), new(2026, 12, 28), new(2026, 11, 11)])
            {
                date.Value = day;
                ui.Frames();
                Assert.Equal(width, picker.Bounds.Width);
            }
        });
    }

    [Fact]
    public void In_a_short_window_the_calendar_opens_above_the_field_within_it()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 12));
            var ui = new UIHarness(Window("Dates", size: new Size(320, 400), content: () =>
                StackPanel(padding: 16, verticalAlignment: Alignment.End, content: () =>
                    DatePicker(date, accessibilityLabel: "Due", horizontalAlignment: Alignment.Start))),
                new HeadlessOptions { StartTime = s_now });
            using var _ = ui;
            ui.Frames();
            var picker = (DatePicker)((Panel)ui.Window.Content!).GetChild(0);
            ui.Driver.Click("Due", AccessibilityRole.PopUpButton);
            ui.Frames();
            var popover = Assert.Single(ui.Window.Popups).Content.BoundsInWindow;
            Assert.True(popover.Bottom <= picker.BoundsInWindow.Top);
            Assert.True(popover.Top >= 0);
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_date_picker_draws_closed_and_open_in_both_themes(string scheme)
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 24));
            var (ui, picker) = Make(date, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
            using var __ = ui;
            ui.Press(Key.Tab);
            ui.Frames();
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"date-picker-{scheme}");
            ui.Press(Key.Enter);
            ui.Frames();
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"date-picker-open-{scheme}");
            picker.CloseDropDown();
        });
    }

    [Fact]
    public void Moving_through_the_days_of_the_open_calendar_allocates_nothing()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 11));
            var (ui, _) = Make(date, checkFrames: false);
            using var __ = ui;
            ui.Press(Key.Tab);
            ui.Press(Key.Enter);
            ui.Frames();
            void Go()
            {
                ui.Press(Key.ArrowRight);
                ui.Platform.RenderFrames();
                ui.Press(Key.ArrowLeft);
                ui.Platform.RenderFrames();
            }
            for (var i = 0; i < 40; i++) Go();
            Allocations.SkipUnlessOptimized();
            Assert.Equal(0, Allocations.Measure(Go));
        });
    }
}
