using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Animation: values that move to where their target goes (Animate), the same move under each easing and on each spring
/// side by side, a color easing from one to another, and views that fade into each other as a choice changes.
/// </summary>
public static class AnimationPage
{
    /// <summary>How long the page's moves take.</summary>
    private static readonly TimeSpan s_duration = TimeSpan.FromMilliseconds(700);

    private const float Dot = 14;

    private static readonly string[] s_views = ["Photos", "Notes", "Files"];

    public static void Build() =>
        Page(GalleryPage.Animation, () =>
        {
            Example("Easing", () =>
            {
                var across = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    // One target, four ways of getting there: each dot starts from where it is, so pressing again midway
                    // turns it back smoothly.
                    Grid(columns: [Auto, Fill()], columnSpacing: 12, rowSpacing: 10, rows: [Auto, Auto, Auto, Auto], content: () =>
                    {
                        Track(0, "Linear", Animate(() => across.Value ? 1f : 0f, s_duration, Easing.Linear));
                        Track(1, "Ease", Animate(() => across.Value ? 1f : 0f, s_duration, Easing.Ease));
                        Track(2, "Ease in", Animate(() => across.Value ? 1f : 0f, s_duration, Easing.EaseIn));
                        Track(3, "Ease out", Animate(() => across.Value ? 1f : 0f, s_duration, Easing.EaseOut));
                    });
                    Button(() => across.Value ? "Move back" : "Move across", horizontalAlignment: Alignment.Start,
                        onClick: () => across.Value = !across.Peek());
                });
            });
            Example("Springs", () =>
            {
                var across = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    // A spring keeps its speed when its target turns: pressing again midway swings the dot back. These
                    // are motion, so they go straight to their place while the user asks for less.
                    Grid(columns: [Auto, Fill()], columnSpacing: 12, rowSpacing: 10, rows: [Auto, Auto, Auto], content: () =>
                    {
                        Track(0, "Smooth", Animate(() => across.Value ? 1f : 0f, Spring.Smooth, motion: true));
                        Track(1, "Snappy", Animate(() => across.Value ? 1f : 0f, Spring.Snappy, motion: true));
                        Track(2, "Bouncy", Animate(() => across.Value ? 1f : 0f, Spring.Bouncy, motion: true));
                    });
                    Button(() => across.Value ? "Spring back" : "Spring across", horizontalAlignment: Alignment.Start,
                        onClick: () => across.Value = !across.Peek());
                });
            });
            Example("Colors", () =>
            {
                var on = new Signal<bool>(false);
                var theme = UseTheme();
                // Eased in linear light, so the colors between stay as bright as the ends.
                var fill = Animate(() => on.Value ? theme.Value.Accent : theme.Value.Background, s_duration, Easing.EaseInOut);
                var text = Animate(() => on.Value ? theme.Value.AccentForeground : theme.Value.Foreground, s_duration, Easing.EaseInOut);
                Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                {
                    Box(width: 160, height: 56, cornerRadius: 10, background: fill, borderBrush: Themed(t => t.Border), borderWidth: 1, content: () =>
                        Label(() => on.Value ? "On" : "Off", foreground: text, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
                    CheckBox(on, text: "Switched on", style: CheckBoxStyle.Switch);
                });
            });
            Example("Transitions", () =>
            {
                var view = new Signal<string>(s_views[0]);
                StackPanel(spacing: 10, content: () =>
                {
                    SegmentedControl(view, s_views, horizontalAlignment: Alignment.Start, accessibilityLabel: "View");
                    // In a box the views lie over each other, so the one coming fades in where the one going fades out;
                    // the one going can't be pressed or focused, and isn't read, while it fades.
                    Box(minHeight: 64, content: () => Switch(() => view.Value, shown =>
                        Card(padding: 12, content: () =>
                            Label($"{shown}: the view for this choice, faded in as the last one fades out.", wrapping: TextWrapping.Wrap)),
                        Transition.Fade()));
                });
            });
            Keyboard(("Tab", "Animation changes nothing for the keyboard: the controls that start the moves are buttons, switches and a segmented control. A view fading out can't take focus."));
            ScreenReader("What moves isn't read as moving: the dots are a picture named by their easing or spring, and a screen " +
                "reader reads the state they move to. A view fading out is no longer read; the one coming in is from its first frame. " +
                "Moves run only while they move, and stop with the block that made them.");
        });

    /// <summary>
    /// A row: the name of how a dot moves, and the dot at <paramref name="position"/> (0 to 1, a little past either end
    /// where a spring overshoots) along its track.
    /// </summary>
    private static void Track(int row, string name, Computed<float> position)
    {
        Label(name, row: row, verticalAlignment: Alignment.Center, style: LabelStyle.Secondary);
        var theme = UseTheme();
        Paint(row: row, column: 1, height: Dot, accessibilityRole: AccessibilityRole.Image, accessibilityLabel: $"A dot moving with {name.ToLowerInvariant()}",
            draw: (context, size) =>
            {
                var colors = theme.Value;
                // Inset by a tenth of the room each side, so a spring's overshoot stays on the track.
                var room = size.Width - Dot;
                context.FillRectangle(new Rect(0, (Dot / 2) - 1, size.Width, 2), colors.Border, default);
                var x = Math.Clamp((0.1f + (position.Value * 0.8f)) * room, 0, room);
                context.FillRectangle(new Rect(x, 0, Dot, Dot), colors.Accent, new CornerRadius(Dot / 2));
            });
    }
}
