using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Color pickers: any color by eye or by its hex code, with opacity or without, and the app's color panel.</summary>
public static class ColorPickerPage
{
    public static void Build() =>
        Page(GalleryPage.ColorPicker, () =>
        {
            var window = UseWindow();
            Example("Picking a color", () =>
            {
                var color = new Signal<Color>(Color.FromRgb(0x1E, 0x90, 0x8C));
                Flex(wrap: true, spacing: 24, lineSpacing: 16, content: () =>
                {
                    ColorPicker(color, accessibilityLabel: "Highlight color");
                    StackPanel(spacing: 10, content: () =>
                    {
                        Box(width: 96, height: 64, cornerRadius: 8, background: Bind(() => color.Value));
                        Note(() => $"Chosen: {UI.ColorPicker.HexOf(color.Value, alpha: false)}.");
                    });
                });
            });
            Example("With opacity", () =>
            {
                var tint = new Signal<Color>(Color.FromRgb(0xE8, 0x6A, 0x1F).WithAlpha(0.6f));
                StackPanel(spacing: 10, content: () =>
                {
                    // As wide as the picker above: a picker takes the width it is given, as a slider does.
                    ColorPicker(tint, showsAlpha: true, accessibilityLabel: "Tint", maxWidth: UI.ColorPicker.DefaultWidth, horizontalAlignment: Alignment.Start);
                    Note(() => string.Create(CultureInfo.CurrentCulture, $"{UI.ColorPicker.HexOf(tint.Value, alpha: false)} at {tint.Value.A * 100:0}% opacity."));
                });
            });
            Example("In the color panel", () =>
            {
                var color = new Signal<Color>(Color.FromRgb(0x6B, 0x4C, 0xD8));
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
                    {
                        Box(width: 28, height: 28, cornerRadius: 6, background: Bind(() => color.Value));
                        Button("Show Colors", onClick: () => window.Application?.ShowColorPanel(color));
                    });
                    Note("The app's one color panel, beside its windows: the system's on a Mac, and where the system has none " +
                        "(Windows, Linux) a color picker in a window of the app's own, which belongs to the window with the keyboard.");
                });
            });
            Keyboard(
                ("Tab", "Moves through the parts: the area, the hue, the opacity, the hex code."),
                ("Left, Right", "In the area, less or more saturated; on a slider, its value down or up."),
                ("Up, Down", "In the area, brighter or darker; on a slider, its value up or down."),
                ("Shift with an arrow", "Moves the area's point ten times as far."),
                ("Return", "In the hex code, takes the color typed (#RGB, #RRGGBB, or with opacity #RRGGBBAA); anything else is put back."),
                ("Escape", "In the hex code, puts back what was typed."));
            ScreenReader("A color picker reads as a group of its name. Its area is a group read as the saturation and brightness, " +
                "holding a slider for each; the hue reads as a slider in degrees and the opacity in percent, which VoiceOver's " +
                "increment and decrement step; the hex code is a text field, and a code set from VoiceOver is taken as it comes.",
                windows: "A color picker reads as a group of its name. Its area is a group read as the saturation and brightness, " +
                    "holding a slider for each; the hue reads as a slider in degrees and the opacity in percent, which the arrow " +
                    "keys step with Narrator on them; the hex code is an edit field, and a code set from Narrator is taken as it comes.",
                linux: "A color picker reads as a panel of its name. Its area is a panel read as the saturation and brightness, " +
                    "holding a slider for each; the hue reads as a slider in degrees and the opacity in percent, which Orca steps " +
                    "with the arrow keys; the hex code is a text entry, and a code set from Orca is taken as it comes.");
        });
}
