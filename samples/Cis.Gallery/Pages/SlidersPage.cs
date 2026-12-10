using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Sliders and progress bars: values dragged or stepped with the keyboard, and work shown as it goes.</summary>
public static class SlidersPage
{
    /// <summary>The widest the controls get; in a narrow window they take what the names and values leave.</summary>
    private const float ControlWidth = 240;

    /// <summary>The width of the names before the controls, the same in both sections so that their controls line up.</summary>
    private const float NameWidth = 130;

    /// <param name="level">The level the first slider sets and the first progress bar follows, from 0 to 100.</param>
    /// <param name="busy">Whether the second progress bar sweeps, for work of unknown length; the page's check box turns it on and off.</param>
    public static void Build(Signal<double> level, Signal<bool> busy) =>
        Page("Sliders and progress",
            "Sliders are dragged, or stepped with the arrow keys, Page Up and Page Down, Home and End once Tab gives them focus. Progress bars show how far work has gone, or that it goes on.",
            () =>
            {
                Section("Sliders", () => Sliders(level));
                Section("Progress", () => Progress(level, busy));
            });

    private static void Sliders(Signal<double> level)
    {
        var speed = new Signal<double>(1);
        Rows(3, () =>
        {
            Label("Level", verticalAlignment: Alignment.Center);
            Slider(level, maximum: 100, step: 1, maxWidth: ControlWidth, column: 1, accessibilityLabel: "Level");
            Label(() => $"{level.Value:0}", column: 2, verticalAlignment: Alignment.Center);

            // Steps of a quarter, read the way the label beside it shows them.
            Label("Speed", row: 1, verticalAlignment: Alignment.Center);
            Slider(speed, minimum: 0.25, maximum: 2, step: 0.25, valueText: SpeedText, maxWidth: ControlWidth, row: 1, column: 1,
                accessibilityLabel: "Speed");
            Label(() => SpeedText(speed.Value), row: 1, column: 2, verticalAlignment: Alignment.Center);

            Label("Disabled", row: 2, verticalAlignment: Alignment.Center);
            Slider(30, maximum: 100, maxWidth: ControlWidth, row: 2, column: 1, enabled: false, accessibilityLabel: "Disabled slider");
        });
    }

    private static void Progress(Signal<double> level, Signal<bool> busy)
    {
        Rows(2, () =>
        {
            Label("Level reached", verticalAlignment: Alignment.Center);
            ProgressBar(Bind(() => level.Value / 100), maxWidth: ControlWidth, column: 1, verticalAlignment: Alignment.Center,
                accessibilityLabel: "Level reached");
            Label(() => $"{level.Value:0}%", column: 2, verticalAlignment: Alignment.Center);

            // Work of unknown length: the bar sweeps while the box is ticked, and shows nothing done when it isn't.
            Label("Unknown length", row: 1, verticalAlignment: Alignment.Center);
            ProgressBar(indeterminate: busy, maxWidth: ControlWidth, row: 1, column: 1, verticalAlignment: Alignment.Center,
                accessibilityLabel: "Work of unknown length");
            CheckBox(busy, text: "Working", row: 1, column: 2);
        });
    }

    /// <summary>
    /// A section's controls in <paramref name="count"/> rows: each a name, the control, and what it shows. The grid is
    /// as wide as it needs, the controls' column taking what is left up to their widest.
    /// </summary>
    private static void Rows(int count, Content content)
    {
        var rows = new GridLength[count];
        Array.Fill(rows, Auto);
        Grid(columns: [NameWidth, Fill(), Auto], rows: rows, columnSpacing: 12, rowSpacing: 12, horizontalAlignment: Alignment.Start, content: content);
    }

    private static string SpeedText(double speed) => $"{speed:0.##}×";
}
