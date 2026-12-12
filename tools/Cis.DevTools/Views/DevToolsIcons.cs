using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The few icons DevTools shows beside words: picking an element, finding one, and chevrons for what opens and closes,
/// each <see cref="Size"/> points across. The chevrons and the magnifier are the built-in ones (<see cref="Icons"/>).
/// </summary>
public static class DevToolsIcons
{
    public const float Size = 14;

    /// <summary>Picking: a box open at its lower right, where an arrow points into it, as web inspectors draw it.</summary>
    private static readonly VectorIcon s_pick = new(14,
        IconPart.Stroke("M5.5 12.5H3A1.5 1.5 0 0 1 1.5 11V3A1.5 1.5 0 0 1 3 1.5H11A1.5 1.5 0 0 1 12.5 3V5.5"),
        IconPart.Fill("M7 7L13.2 9.4L10.4 10.4L9.4 13.2Z"));

    /// <summary>The picking icon, in the color <paramref name="color"/> gives for the theme around it.</summary>
    public static void Pick(Func<Theme, Color> color) =>
        Icon(s_pick, size: Size, foreground: Themed(t => color(t)), shrink: 0, verticalAlignment: Alignment.Center);

    /// <summary>The finding icon, in the theme's secondary text color.</summary>
    public static void Search() =>
        Icon(Icons.Search, size: Size, foreground: Themed(t => t.SecondaryForeground), shrink: 0, verticalAlignment: Alignment.Center);

    /// <summary>
    /// What a drawer's button shows: a chevron pointing down while <paramref name="open"/> says the drawer is open (to
    /// put it away), up while it is closed (to bring it up); in the theme's secondary text color.
    /// </summary>
    public static void Drawer(Func<bool> open) =>
        // A button's content, alone in it: not in a Flex, so no shrink: to say.
        Icon(Bind(() => open() ? Icons.ChevronDown : Icons.ChevronUp), size: Size, foreground: Themed(t => t.SecondaryForeground),
            verticalAlignment: Alignment.Center);

    /// <summary>
    /// What a heading that shows and hides what is under it shows: a chevron pointing down while <paramref name="open"/>
    /// says it shows, right while it doesn't; in the theme's secondary text color.
    /// </summary>
    public static void Disclosure(Func<bool> open) =>
        Icon(Bind(() => open() ? Icons.ChevronDown : Icons.ChevronRight), size: Size, foreground: Themed(t => t.SecondaryForeground), shrink: 0,
            verticalAlignment: Alignment.Center);
}
