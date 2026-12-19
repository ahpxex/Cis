using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The app's own icons, beside the built-in ones (<see cref="Icons"/>): drawn on the same 16 by 16 grid. They only
/// decorate (each sits beside text that says the same), so assistive technology skips them.
/// </summary>
public static class TodoIcons
{
    /// <summary>A calendar with today marked on it.</summary>
    public static VectorIcon Today { get; } = new(
        IconPart.Stroke("M4 3H12Q14 3 14 5V12Q14 14 12 14H4Q2 14 2 12V5Q2 3 4 3ZM2 6.5H14M5.5 1.5V4M10.5 1.5V4"),
        IconPart.Fill("M5.75 8.5H7.25Q8 8.5 8 9.25V10.75Q8 11.5 7.25 11.5H5.75Q5 11.5 5 10.75V9.25Q5 8.5 5.75 8.5Z"));

    /// <summary>A tray: everything.</summary>
    public static VectorIcon Tray { get; } = VectorIcon.Stroked("M2 9L4 3H12L14 9V13H2ZM2 9H5.5L6.5 10.5H9.5L10.5 9H14");

    /// <summary>Bullets and lines: a list.</summary>
    public static VectorIcon List { get; } = new(
        IconPart.Fill("M2.25 4A1.25 1.25 0 1 0 4.75 4A1.25 1.25 0 1 0 2.25 4ZM2.25 8A1.25 1.25 0 1 0 4.75 8A1.25 1.25 0 1 0 2.25 8ZM2.25 12A1.25 1.25 0 1 0 4.75 12A1.25 1.25 0 1 0 2.25 12Z"),
        IconPart.Stroke("M6.5 4H13M6.5 8H13M6.5 12H13"));

    /// <summary>
    /// <paramref name="icon"/> on a disc in <paramref name="disc"/>, <paramref name="size"/> across, as the sidebar shows
    /// each list: in white, or in <paramref name="glyph"/> (each worked out from the theme, as it changes). The icon fills
    /// about the middle three fifths of the disc, inside a whole number of points of padding, so the disc is exactly its
    /// size.
    /// </summary>
    /// <remarks>
    /// In a high contrast theme of the system's, whose colors pair only with its own, the disc is its icon alone, in the
    /// same place: in <paramref name="highContrastGlyph"/>, else in the foreground around it (the text's, or a chosen
    /// row's selection foreground).
    /// </remarks>
    public static void Disc(VectorIcon icon, float size, Func<Theme, Color> disc, Func<Theme, Color>? glyph = null,
        Func<Theme, Color>? highContrastGlyph = null, Alignment? horizontalAlignment = null)
    {
        var padding = MathF.Round(size * 0.2f);
        var theme = UseTheme();
        Switch(() => Palette.InHighContrast(theme.Value), inHighContrast =>
        {
            if (inHighContrast)
            {
                Icon(icon, size: size - (2 * padding), padding: padding, foreground: highContrastGlyph is null ? null : (BrushValue?)Themed(highContrastGlyph),
                    horizontalAlignment: horizontalAlignment, verticalAlignment: Alignment.Center);
            }
            else
            {
                Icon(icon, size: size - (2 * padding), padding: padding, background: Themed(disc), cornerRadius: size / 2,
                    foreground: glyph is null ? (BrushValue)Colors.White : Themed(glyph), horizontalAlignment: horizontalAlignment, verticalAlignment: Alignment.Center);
            }
        });
    }
}
