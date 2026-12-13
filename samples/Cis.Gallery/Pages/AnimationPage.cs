using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Animation: values that move to where their target goes (Animate), the same move under each easing side by side, and
/// a color easing from one to another.
/// </summary>
public static class AnimationPage
{
    /// <summary>How long the page's moves take.</summary>
    private static readonly TimeSpan s_duration = TimeSpan.FromMilliseconds(700);

    private const float Dot = 14;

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
                        Track(0, "Linear", Easing.Linear, across);
                        Track(1, "Ease", Easing.Ease, across);
                        Track(2, "Ease in", Easing.EaseIn, across);
                        Track(3, "Ease out", Easing.EaseOut, across);
                    });
                    Button(() => across.Value ? "Move back" : "Move across", horizontalAlignment: Alignment.Start,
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
            Keyboard(("Tab", "Animation changes nothing for the keyboard: the controls that start the moves are buttons and switches."));
            ScreenReader("What moves isn't read as moving: the dots are a picture named by their easing, and a screen reader reads " +
                "the state they move to. Moves run only while they move, and stop with the block that made them.");
        });

    /// <summary>A row: an easing's name, and a dot crossing its track under it as <paramref name="across"/> says.</summary>
    private static void Track(int row, string name, Easing easing, Signal<bool> across)
    {
        var position = Animate(() => across.Value ? 1f : 0f, s_duration, easing);
        Label(name, row: row, verticalAlignment: Alignment.Center, style: LabelStyle.Secondary);
        var theme = UseTheme();
        Paint(row: row, column: 1, height: Dot, accessibilityRole: AccessibilityRole.Image, accessibilityLabel: $"A dot moving with {name.ToLowerInvariant()}",
            draw: (context, size) =>
            {
                var colors = theme.Value;
                context.FillRectangle(new Rect(0, (Dot / 2) - 1, size.Width, 2), colors.Border, default);
                var x = position.Value * (size.Width - Dot);
                context.FillRectangle(new Rect(x, 0, Dot, Dot), colors.Accent, new CornerRadius(Dot / 2));
            });
    }
}
