using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Sliders: a value dragged or stepped with the keyboard, in steps read as the app writes them, disabled, and driving other controls.</summary>
public static class SliderPage
{
    /// <summary>The name of the slider that sets the state's level, which the scripted runs find it by.</summary>
    public const string LevelName = "Level";

    /// <summary>The name of the progress bar that follows the level, which the scripted runs find it by.</summary>
    public const string LevelReachedName = "Level reached";

    /// <summary>The widest the controls get; in a narrow window they take what the names and values leave.</summary>
    private const float ControlWidth = 240;

    /// <summary>The narrowest the controls get before they go on to a line of their own.</summary>
    private const float ControlMinWidth = 120;

    /// <summary>The width of the names before the controls, the same in every row so that their controls line up.</summary>
    private const float NameWidth = 110;

    /// <param name="level">The level the first slider sets and the progress bar under it follows, from 0 to 100.</param>
    public static void Build(Signal<double> level) =>
        Page(GalleryPage.Slider, () =>
        {
            Example("Sliders", () =>
            {
                var speed = new Signal<double>(1);
                StackPanel(spacing: 12, content: () =>
                {
                    Row(LevelName,
                        () => Slider(level, maximum: 100, step: 1, grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth, accessibilityLabel: LevelName),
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
            });
            Example("Driving other controls", () =>
                // The bar reads the level the slider above sets: one signal, shown twice.
                Row("Reached",
                    () => ProgressBar(Bind(() => level.Value / 100), grow: 1, minWidth: ControlMinWidth, maxWidth: ControlWidth,
                        accessibilityLabel: LevelReachedName),
                    () => Label(() => $"{level.Value:0}%")));
            Keyboard(
                ("Tab", "Moves to the next slider."),
                ("Arrow keys", "Step the value down or up."),
                ("Page Up, Page Down", "Step it by a tenth of the range."),
                ("Home, End", "Go to the least or greatest value."));
            ScreenReader("A slider reads as a slider of its name, with its value (as the app writes it, such as “1.25×”) and " +
                "its least and greatest; VoiceOver's increment and decrement step it.",
                windows: "A slider reads as a slider of its name, with its value (as the app writes it, such as " +
                    "“1.25×”) and its least and greatest; with Narrator on it, the arrow keys step it.",
                linux: "A slider reads as a slider of its name, with its value (as the app writes it, such as “1.25×”) and " +
                    "its least and greatest; its increment and decrement actions step it, as the arrow keys do.");
        });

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
