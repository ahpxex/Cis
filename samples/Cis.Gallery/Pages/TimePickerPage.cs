using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Time pickers: hours and minutes set part by part, with seconds, in quarter hours, none yet, and disabled.</summary>
public static class TimePickerPage
{
    public static void Build() =>
        Page(GalleryPage.TimePicker, () =>
        {
            Example("Setting a time", () =>
            {
                TimeOnly? start = new TimeOnly(9, 30);
                var alarm = new Signal<TimeOnly?>(start);
                StackPanel(spacing: 10, content: () =>
                {
                    TimePicker(alarm, horizontalAlignment: Alignment.Start, accessibilityLabel: "Alarm");
                    Note(() => alarm.Value is { } time ? $"The alarm rings at {time.ToString("HH:mm", CultureInfo.InvariantCulture)}." : "No alarm.");
                });
            });
            Example("Variations", () =>
            {
                TimeOnly? none = null;
                TimeOnly? lap = new TimeOnly(0, 4, 37);
                TimeOnly? meeting = new TimeOnly(14, 0);
                Variants(() =>
                {
                    Variant("With seconds", () => TimePicker(new Signal<TimeOnly?>(lap), showsSeconds: true, accessibilityLabel: "Lap time"));
                    // Minutes in quarter hours: the arrows step 15, landing on a multiple of it.
                    Variant("Quarter hours", () => TimePicker(new Signal<TimeOnly?>(meeting), minuteIncrement: 15, accessibilityLabel: "Meeting"));
                    Variant("None yet", () => TimePicker(new Signal<TimeOnly?>(none), accessibilityLabel: "Reminder"));
                    Variant("Disabled", () => TimePicker(new Signal<TimeOnly?>(meeting), enabled: false, accessibilityLabel: "Disabled time"));
                });
            });
            Keyboard(
                ("Tab", "Moves to the picker: it is one stop, on the part last used."),
                ("Left, Right", "Move between the hour, the minutes, the seconds and AM or PM."),
                ("Up, Down", "Step the part, going around within it without changing the others."),
                ("Digits", "Type the part, two digits each; it moves on once no other digit could follow."),
                ("A, P", "Set AM or PM, where the region writes the time in twelve hours."));
            ScreenReader("The picker reads as a group of its name; each part reads as an incrementor (“9 hours”) that " +
                "VoiceOver's increment and decrement step. Parts with no time yet show “--”, and the first change starts from midnight.",
                windows: "The picker reads as a group of its name; each part reads as a spinner (“9 hours”) that " +
                    "the up and down keys step. Parts with no time yet show “--”, and the first change starts from " +
                    "midnight.",
                linux: "The picker reads as a panel of its name; each part reads as a spin button (“9 hours”) that the up " +
                    "and down keys, or its increment and decrement actions, step. Parts with no time yet show “--”, and " +
                    "the first change starts from midnight.");
        });
}
