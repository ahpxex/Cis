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

    /// <summary>The narrowest the controls get before they go on to a line of their own.</summary>
    private const float ControlMinWidth = 120;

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
        StackPanel(spacing: 12, content: () =>
        {
            Row("Level",
                () => Slider(level, maximum: 100, step: 1, grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth, accessibilityLabel: "Level"),
                () => Label(() => $"{level.Value:0}"));

            // Steps of a quarter, read the way the label beside it shows them.
            Row("Speed",
                () => Slider(speed, minimum: 0.25, maximum: 2, step: 0.25, valueText: SpeedText, grow: 1, minWidth: ControlMinWidth,
                    maxWidth: ControlWidth, accessibilityLabel: "Speed"),
                () => Label(() => SpeedText(speed.Value)));

            Row("Disabled",
                () => Slider(30, maximum: 100, grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth, enabled: false,
                    accessibilityLabel: "Disabled slider"));
        });
    }

    private static void Progress(Signal<double> level, Signal<bool> busy)
    {
        StackPanel(spacing: 12, content: () =>
        {
            Row("Level reached",
                () => ProgressBar(Bind(() => level.Value / 100), grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth,
                    accessibilityLabel: "Level reached"),
                () => Label(() => $"{level.Value:0}%"));

            // Work of unknown length: the bar sweeps while the box is ticked, and shows nothing done when it isn't.
            Row("Unknown length",
                () => ProgressBar(indeterminate: busy, grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth,
                    accessibilityLabel: "Work of unknown length"),
                () => CheckBox(busy, text: "Working"));
        });
    }

    /// <summary>
    /// A control's row: its name, the control (taking what is left, up to its widest) and what it shows, centered on
    /// one line. In a window too narrow for them all, the control and then what it shows go on to the next lines.
    /// </summary>
    private static void Row(string name, Content control, Content? shows = null) =>
        Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
        {
            Label(name, width: NameWidth);
            control();
            shows?.Invoke();
        });

    private static string SpeedText(double speed) => $"{speed:0.##}×";
}
