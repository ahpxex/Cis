using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Date pickers: a field that opens a calendar, with a placeholder before a date, limits, marked invalid, and disabled.</summary>
public static class DatePickerPage
{
    public static void Build() =>
        Page(GalleryPage.DatePicker, () =>
        {
            Example("Choosing a date", () =>
            {
                DateOnly? start = CalendarPage.Start;
                var due = new Signal<DateOnly?>(start);
                StackPanel(spacing: 10, content: () =>
                {
                    DatePicker(due, horizontalAlignment: Alignment.Start, accessibilityLabel: "Due date");
                    Note(() => due.Value is { } date ? $"Due {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}." : "No due date.");
                });
            });
            Example("States", () =>
            {
                DateOnly? none = null;
                DateOnly? start = CalendarPage.Start;
                var departure = new Signal<DateOnly?>(none);
                Variants(() =>
                {
                    // Nothing chosen yet: the placeholder shows, and the field is marked until a date is.
                    Variant("Required, none yet", () => DatePicker(departure, placeholder: "Departure", invalid: Bind(() => departure.Value is null),
                        minimum: CalendarPage.Start, accessibilityLabel: "Departure"));
                    Variant("Disabled", () => DatePicker(new Signal<DateOnly?>(start), enabled: false, accessibilityLabel: "Disabled date"));
                });
            });
            Keyboard(
                ("Space, Enter, Up or Down", "Open the calendar, with the keyboard on its day."),
                ("In the calendar", "The arrows, Page Up and Page Down move; Enter or Space chooses and closes it."),
                ("Escape, or a press outside", "Closes the calendar, keeping the date."));
            ScreenReader("A date picker reads as a pop-up button of its name, its value the whole date. Its calendar reads as " +
                "the calendar page's does; choosing a day closes it and puts the keyboard back on the field before the app hears.");
        });
}
