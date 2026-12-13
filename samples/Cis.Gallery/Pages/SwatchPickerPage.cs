using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Swatch pickers: one color chosen from a few, worked out for the theme, at two sizes, and disabled.</summary>
public static class SwatchPickerPage
{
    private enum Tag
    {
        Red,
        Orange,
        Yellow,
        Green,
        Blue,
        Purple,
        Graphite,
    }

    private static readonly Tag[] s_tags = Enum.GetValues<Tag>();

    public static void Build() =>
        Page(GalleryPage.SwatchPicker, () =>
        {
            Example("Choosing a color", () =>
            {
                var tag = new Signal<Tag>(Tag.Blue);
                StackPanel(spacing: 10, content: () =>
                {
                    SwatchPicker(tag, s_tags, ColorOf, accessibilityLabel: "Tag color");
                    Flex(spacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Icon(Icons.Flag, size: 18, foreground: Themed(t => ColorOf(tag.Value, t)));
                        Label(() => $"Tagged {tag.Value.ToString().ToLowerInvariant()}.");
                    });
                });
            });
            Example("Sizes and states", () =>
                Variants(() =>
                {
                    Variant("Small", () => SwatchPicker(new Signal<Tag>(Tag.Green), s_tags, ColorOf, swatchSize: 16, spacing: 8,
                        accessibilityLabel: "Small tag color"));
                    Variant("Disabled", () => SwatchPicker(new Signal<Tag>(Tag.Red), s_tags, ColorOf, enabled: false,
                        accessibilityLabel: "Disabled tag color"));
                }));
            Keyboard(
                ("Tab", "Moves to the picker: it is one stop, on the color chosen."),
                ("Left, Right", "Choose the color before or after."),
                ("Up, Down", "Choose the color above or below, when the swatches take more than one line."));
            ScreenReader("A swatch picker reads as a radio group of its name, each swatch a radio button named by its color " +
                "(“Blue”), chosen or not: its color alone isn't read, so it is named in words.");
        });

    /// <summary>
    /// Each tag's color, lighter in the dark theme, as the system's are: the picker works them out for the theme it is
    /// in, and rings the chosen one in its own color (or the secondary text color, when that is about as light as the
    /// background).
    /// </summary>
    private static Color ColorOf(Tag tag, Theme theme)
    {
        var dark = theme.ColorScheme == Platform.ColorScheme.Dark;
        return tag switch
        {
            Tag.Red => dark ? Color.FromRgb(255, 105, 97) : Color.FromRgb(215, 0, 21),
            Tag.Orange => dark ? Color.FromRgb(255, 179, 64) : Color.FromRgb(201, 52, 0),
            Tag.Yellow => dark ? Color.FromRgb(255, 212, 38) : Color.FromRgb(178, 80, 0),
            Tag.Green => dark ? Color.FromRgb(48, 219, 91) : Color.FromRgb(36, 138, 61),
            Tag.Blue => dark ? Color.FromRgb(64, 156, 255) : Color.FromRgb(0, 64, 221),
            Tag.Purple => dark ? Color.FromRgb(218, 143, 255) : Color.FromRgb(137, 68, 171),
            _ => dark ? Color.FromRgb(152, 152, 157) : Color.FromRgb(105, 105, 110),
        };
    }
}
