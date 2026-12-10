using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>The strip over a pane: its title, and a word about what it shows.</summary>
public static class PaneHeader
{
    public static void Build(string title, Func<string> note, int row, Content? actions = null)
    {
        Flex(alignItems: Alignment.Center, spacing: 8, padding: new Thickness(10, 0), height: Palette.HeaderHeight, row: row, background: Themed(Palette.Bar), content: () =>
        {
            Label(title, fontWeight: 600, shrink: 0);
            Label(note, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1, shrink: 1, minWidth: 0);
            Spacer();
            actions?.Invoke();
        });
    }
}
