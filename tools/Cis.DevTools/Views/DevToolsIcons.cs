using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The icon DevTools has of its own, beside words: picking an element, <see cref="Size"/> points across.
/// </summary>
public static class DevToolsIcons
{
    public const float Size = 14;

    /// <summary>Picking: a box open at its lower right, where an arrow points into it, as web inspectors draw it.</summary>
    private static readonly VectorIcon s_pick = new(14,
        IconPart.Stroke("M5.5 12.5H3A1.5 1.5 0 0 1 1.5 11V3A1.5 1.5 0 0 1 3 1.5H11A1.5 1.5 0 0 1 12.5 3V5.5"),
        IconPart.Fill("M7 7L13.2 9.4L10.4 10.4L9.4 13.2Z"));

    /// <summary>The picking icon, in the color of the words beside it.</summary>
    public static void Pick() => Icon(s_pick, size: Size, shrink: 0, verticalAlignment: Alignment.Center);
}
