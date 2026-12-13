using System.Globalization;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A month of days to choose a date from: by keys, presses and assistive technology, within bounds, in the culture's weeks.</summary>
public class CalendarTests
{
    // Today, for these tests: a Wednesday.
    private static readonly DateTimeOffset s_now = new(2026, 3, 18, 9, 30, 0, TimeSpan.Zero);

    private static (UIHarness Ui, Calendar Calendar) Make(Signal<DateOnly?> date, DateOnly? minimum = null, DateOnly? maximum = null,
        Action<DateOnly>? chosen = null, Theme? theme = null, bool checkFrames = true, DateTimeOffset? now = null)
    {
        var ui = new UIHarness(Window("Dates", size: new Size(300, 340), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 8, content: () =>
            {
                Calendar(date, minimum: minimum, maximum: maximum, onDateChosen: chosen, accessibilityLabel: "Due", horizontalAlignment: Alignment.Start);
                Button("Done");
            })), new HeadlessOptions { StartTime = now ?? s_now }, checkFrames: checkFrames);
        ui.Frames();
        return (ui, (Calendar)((Panel)ui.Window.Content!).GetChild(0));
    }

    /// <summary>Runs <paramref name="test"/> in <paramref name="culture"/>, which the calendar takes as it is made.</summary>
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

    private static void ClickDay(UIHarness ui, DateOnly date) => ui.Driver.Click(Name(date), AccessibilityRole.Button);

    [Fact]
    public void It_shows_today_s_month_in_the_culture_s_weeks()
    {
        In("en-US", () =>
        {
            var (ui, calendar) = Make(new Signal<DateOnly?>(null));
            using var _ = ui;
            Assert.Equal(new DateOnly(2026, 3, 1), calendar.DisplayMonth);
            Assert.True(ui.Driver.Has("March 2026"));
            // US weeks start on Sunday: March 1st, 2026 is one, so the first day shown is it.
            var days = ui.Driver.Labels(AccessibilityRole.Button).Where(label => label!.Contains(", 20", StringComparison.Ordinal)).ToList();
            Assert.Equal(42, days.Count);
            Assert.Equal(Name(new DateOnly(2026, 3, 1)), days[0]);
            Assert.Equal(Name(new DateOnly(2026, 4, 11)), days[^1]);
        });
        In("en-GB", () =>
        {
            var (ui, calendar) = Make(new Signal<DateOnly?>(null));
            using var _ = ui;
            Assert.Equal(DayOfWeek.Monday, calendar.FirstDayOfWeek);
            // British weeks start on Monday: the one March 1st ends.
            Assert.Equal(Name(new DateOnly(2026, 2, 23)), ui.Driver.Labels(AccessibilityRole.Button).First(label => label!.Contains(" 2026", StringComparison.Ordinal)));
        });
    }

    [Fact]
    public void At_midnight_today_moves_and_with_nothing_chosen_or_shown_its_month_shows()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var (ui, calendar) = Make(date, now: new DateTimeOffset(2026, 3, 31, 23, 59, 0, TimeSpan.Zero));
            using var _ = ui;
            Assert.Equal(new DateOnly(2026, 3, 1), calendar.DisplayMonth);
            ui.Platform.AdvanceTime(TimeSpan.FromMinutes(2));
            ui.Frames();
            Assert.Equal(new DateOnly(2026, 4, 1), calendar.DisplayMonth);
            Assert.True(ui.Driver.Has("April 2026"));

            // With a month shown by the user, it stays.
            ui.Driver.Click("Next Month", AccessibilityRole.Button);
            ui.Platform.AdvanceTime(TimeSpan.FromDays(31));
            ui.Frames();
            Assert.Equal(new DateOnly(2026, 5, 1), calendar.DisplayMonth);
            // Today is where the keys start from with nothing chosen.
            ui.Press(Key.Tab);
            ui.Press(Key.ArrowRight);
            Assert.Equal(new DateOnly(2026, 5, 3), date.Value);
        });
    }

    [Fact]
    public void Keys_choose_days_weeks_months_and_years_and_the_month_shown_follows()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var (ui, calendar) = Make(date);
            using var _ = ui;
            ui.Press(Key.Tab);
            Assert.Same(calendar, ui.Window.FocusedElement);

            // With nothing chosen, from today.
            ui.Press(Key.ArrowRight);
            Assert.Equal(new DateOnly(2026, 3, 19), date.Value);
            ui.Press(Key.ArrowDown);
            Assert.Equal(new DateOnly(2026, 3, 26), date.Value);
            ui.Press(Key.ArrowDown);
            Assert.Equal(new DateOnly(2026, 4, 2), date.Value);
            Assert.Equal(new DateOnly(2026, 4, 1), calendar.DisplayMonth);
            ui.Press(Key.ArrowUp);
            ui.Press(Key.ArrowLeft);
            Assert.Equal(new DateOnly(2026, 3, 25), date.Value);
            Assert.Equal(new DateOnly(2026, 3, 1), calendar.DisplayMonth);

            ui.Press(Key.Home);
            Assert.Equal(new DateOnly(2026, 3, 22), date.Value);
            ui.Press(Key.End);
            Assert.Equal(new DateOnly(2026, 3, 28), date.Value);

            ui.Press(Key.PageDown);
            Assert.Equal(new DateOnly(2026, 4, 28), date.Value);
            ui.Press(Key.PageUp, KeyModifiers.Shift);
            Assert.Equal(new DateOnly(2025, 4, 28), date.Value);
            Assert.Equal(new DateOnly(2025, 4, 1), calendar.DisplayMonth);
            Assert.True(ui.Driver.Has("April 2025"));

            // The keys a calendar doesn't use go on.
            Assert.False(ui.Press(Key.A));
            Assert.Same(calendar, ui.Window.FocusedElement);
        });
    }

    [Fact]
    public void Enter_Space_and_a_press_pick_the_date_and_a_press_on_another_month_s_day_shows_its_month()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var picked = new List<DateOnly>();
            var (ui, calendar) = Make(date, chosen: picked.Add);
            using var _ = ui;
            ClickDay(ui, new DateOnly(2026, 3, 10));
            Assert.Equal(new DateOnly(2026, 3, 10), date.Value);
            Assert.Equal([new DateOnly(2026, 3, 10)], picked);
            // A press on the calendar's day takes focus to it.
            Assert.Same(calendar, ui.Window.FocusedElement);

            ui.Press(Key.ArrowRight);
            Assert.Single(picked);
            ui.Press(Key.Enter);
            ui.Press(Key.Space);
            Assert.Equal([new DateOnly(2026, 3, 10), new DateOnly(2026, 3, 11), new DateOnly(2026, 3, 11)], picked);

            ClickDay(ui, new DateOnly(2026, 4, 2));
            Assert.Equal(new DateOnly(2026, 4, 1), calendar.DisplayMonth);

            // Assistive technology presses the days too.
            var day = ui.Driver.Find(Name(new DateOnly(2026, 4, 20)), AccessibilityRole.Button);
            Assert.True(day.Perform(AccessibilityActions.Press));
            Assert.Equal(new DateOnly(2026, 4, 20), date.Value);
        });
    }

    [Fact]
    public void The_month_buttons_show_the_months_around_without_choosing_or_taking_focus()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 5));
            var (ui, calendar) = Make(date);
            using var _ = ui;
            ui.Driver.Click(ui.Driver.Find("Done", AccessibilityRole.Button));
            var done = ui.Window.FocusedElement;
            ui.Driver.Click("Next Month", AccessibilityRole.Button);
            ui.Driver.Click("Next Month", AccessibilityRole.Button);
            Assert.Equal(new DateOnly(2026, 5, 1), calendar.DisplayMonth);
            ui.Driver.Click("Previous Month", AccessibilityRole.Button);
            Assert.Equal(new DateOnly(2026, 4, 1), calendar.DisplayMonth);
            Assert.Equal(new DateOnly(2026, 3, 5), date.Value);
            Assert.Same(done, ui.Window.FocusedElement);

            // Tab goes back to the calendar and on past it, not to its buttons.
            ui.Press(Key.Tab, KeyModifiers.Shift);
            Assert.Same(calendar, ui.Window.FocusedElement);
            ui.Press(Key.Tab);
            Assert.Same(done, ui.Window.FocusedElement);

            // Setting the date shows its month again.
            date.Value = new DateOnly(2027, 1, 9);
            ui.Frames();
            Assert.Equal(new DateOnly(2027, 1, 1), calendar.DisplayMonth);
            Assert.True(ui.Driver.Has("January 2027"));
        });
    }

    [Fact]
    public void Days_outside_the_bounds_can_t_be_chosen_and_keys_stop_at_them()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 12));
            var (ui, calendar) = Make(date, minimum: new DateOnly(2026, 3, 10), maximum: new DateOnly(2026, 4, 5));
            using var _ = ui;
            var early = ui.Driver.Find(Name(new DateOnly(2026, 3, 9)), AccessibilityRole.Button);
            Assert.True(early.States.HasFlag(AccessibilityStates.Disabled));
            Assert.False(early.Perform(AccessibilityActions.Press));
            Assert.True(ui.Driver.Find("Previous Month", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));

            ui.Press(Key.Tab);
            ui.Press(Key.ArrowUp);
            Assert.Equal(new DateOnly(2026, 3, 10), date.Value);
            ui.Press(Key.PageDown);
            Assert.Equal(new DateOnly(2026, 4, 5), date.Value);
            Assert.True(ui.Driver.Find("Next Month", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));
            Assert.Equal(new DateOnly(2026, 4, 1), calendar.DisplayMonth);
        });
    }

    [Fact]
    public void It_reads_as_a_group_of_days_named_by_their_dates_the_chosen_one_selected()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 12));
            var (ui, _) = Make(date);
            using var __ = ui;
            Assert.True(ui.Driver.Has("Due", AccessibilityRole.Group));
            var chosen = ui.Driver.Find("Thursday, March 12, 2026", AccessibilityRole.Button);
            Assert.True(chosen.States.HasFlag(AccessibilityStates.Selected));
            Assert.False(ui.Driver.Find("Friday, March 13, 2026", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Selected));
            // The days of the week's names aren't read: each day says its own.
            Assert.False(ui.Driver.Has("Su"));
        });
    }

    [Fact]
    public void With_nothing_chosen_in_the_month_shown_the_keys_start_from_today_or_the_month_s_first_day()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(null);
            var picked = new List<DateOnly>();
            var (ui, calendar) = Make(date, chosen: picked.Add);
            using var _ = ui;
            ui.Press(Key.Tab);
            Assert.True(ui.Press(Key.Enter));
            Assert.Equal(new DateOnly(2026, 3, 18), date.Value);
            Assert.Equal([new DateOnly(2026, 3, 18)], picked);

            // Shown another month than the date's, from its first day.
            ui.Driver.Click("Next Month", AccessibilityRole.Button);
            ui.Press(Key.ArrowRight);
            Assert.Equal(new DateOnly(2026, 4, 2), date.Value);
            ui.Driver.Click("Next Month", AccessibilityRole.Button);
            ui.Press(Key.Space);
            Assert.Equal(new DateOnly(2026, 5, 1), date.Value);
            Assert.Equal(new DateOnly(2026, 5, 1), calendar.DisplayMonth);
        });
    }

    [Fact]
    public void A_day_shows_the_pointer_over_it_and_lets_go_as_it_moves_on()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 2));
            var (ui, _) = Make(date);
            using var __ = ui;
            // The frames' damage is checked against drawing them whole: a day left lit would differ.
            foreach (var day in (int[])[10, 11, 12, 19, 18])
            {
                ui.Driver.MoveTo(ui.Driver.PointOn(ui.Driver.Find(Name(new DateOnly(2026, 3, day)), AccessibilityRole.Button)));
                ui.Frames();
            }
            ui.Driver.MoveTo(new Point(290, 330));
            ui.Frames();
            Assert.Equal(new DateOnly(2026, 3, 2), date.Value);
        });
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    public void Dates_are_Gregorian_whatever_the_culture_s_own_calendar(string culture)
    {
        In(culture, () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 12));
            var (ui, calendar) = Make(date);
            using var _ = ui;
            var chosen = ui.Driver.FindAll(role: AccessibilityRole.Button).Single(node => node.States.HasFlag(AccessibilityStates.Selected));
            // The year the grid counts in, not the culture's own (1447, 2569, 1404).
            Assert.Contains("2026", chosen.Label, StringComparison.Ordinal);
            Assert.Equal(new DateOnly(2026, 3, 1), calendar.DisplayMonth);
        });
    }

    [Fact]
    public void With_focus_and_nothing_chosen_a_ring_shows_where_the_keys_start()
    {
        In("en-US", () =>
        {
            var (ui, _) = Make(new Signal<DateOnly?>(null), theme: Theme.Light);
            using var __ = ui;
            ui.Press(Key.Tab);
            ui.Frames();
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "calendar-unchosen-light");
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_calendar_draws_in_both_themes(string scheme)
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 24));
            var (ui, _) = Make(date, minimum: new DateOnly(2026, 3, 3), theme: scheme == "dark" ? Theme.Dark : Theme.Light);
            using var __ = ui;
            ui.Press(Key.Tab);
            ui.Frames();
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"calendar-{scheme}");
        });
    }

    [Fact]
    public void Moving_the_date_within_the_month_allocates_nothing()
    {
        In("en-US", () =>
        {
            var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 11));
            var (ui, _) = Make(date, checkFrames: false);
            using var __ = ui;
            ui.Press(Key.Tab);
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
