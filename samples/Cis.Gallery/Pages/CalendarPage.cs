using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Calendars: a month to choose a day in, kept between limits, starting the week on another day, and disabled.</summary>
public static class CalendarPage
{
    /// <summary>The day the page's calendars start on: fixed, so the page looks the same whatever day it is.</summary>
    public static readonly DateOnly Start = new(2026, 3, 14);

    public static void Build() =>
        Page(GalleryPage.Calendar, () =>
        {
            Example("Choosing a day", () =>
            {
                DateOnly? start = Start;
                var day = new Signal<DateOnly?>(start);
                StackPanel(spacing: 10, content: () =>
                {
                    Calendar(day, horizontalAlignment: Alignment.Start, accessibilityLabel: "Delivery day");
                    // Written the same way everywhere, so what the page says doesn't depend on the machine's region.
                    Note(() => day.Value is { } chosen ? $"Delivery on {chosen.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}." : "No day chosen.");
                });
            });
            Example("Limits and the week's first day", () =>
                Variants(() =>
                {
                    DateOnly? start = Start;
                    // Days before the first or after the last can't be chosen, and are drawn dimmed.
                    Variant("Only the next two weeks", () => Calendar(new Signal<DateOnly?>(start), minimum: Start, maximum: Start.AddDays(14),
                        accessibilityLabel: "Booking day"));
                    Variant("Weeks from Monday", () => Calendar(new Signal<DateOnly?>(start), firstDayOfWeek: DayOfWeek.Monday,
                        accessibilityLabel: "Week from Monday"));
                    Variant("Disabled", () => Calendar(new Signal<DateOnly?>(start), enabled: false, accessibilityLabel: "Disabled calendar"));
                }));
            Keyboard(
                ("Tab", "Moves to the calendar: it is one stop, on the day chosen (or today, or the month's first)."),
                ("Arrow keys", "Move by a day, or a week."),
                ("Page Up, Page Down", "Move by a month; with Shift, by a year."),
                ("Home, End", "Go to the ends of the week."),
                ("Enter, Space", "Choose the day."));
            ScreenReader("Each day reads as a button named by its whole date (“Saturday, March 14, 2026”), the chosen one as " +
                "selected. Weeks start on the region's first day unless the app says otherwise; dates are in the Gregorian calendar.");
        });
}
