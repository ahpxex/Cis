using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>The strip over a pane: its title, and a word about what it shows; and the lines that part the window.</summary>
public static class PaneHeader
{
    public static void Build(string title, Func<string> note, int row, Content? actions = null)
    {
        StackPanel(row: row, content: () =>
        {
            Flex(alignItems: Alignment.Center, spacing: 8, padding: new Thickness(10, 0, 6, 0), height: Palette.HeaderHeight,
                background: Themed(Palette.Bar), content: () =>
                {
                    Label(title, fontWeight: 600, shrink: 0);
                    Label(note, fontSize: Palette.SmallSize, style: LabelStyle.Secondary, maxLines: 1, shrink: 1, minWidth: 0);
                    Spacer();
                    actions?.Invoke();
                });
            Rule();
        });
    }

    /// <summary>A line across, under a bar.</summary>
    public static void Rule() => Separator();

    /// <summary>
    /// A search field that grows to <paramref name="width"/> where there is room and gives it up, down to a few words'
    /// width, where there isn't.
    /// </summary>
    public static void SearchField(Signal<string> text, string placeholder, string accessibilityLabel, Func<bool> enabled,
        float width, Action<string>? onTextChanged = null, Action? onSubmit = null) =>
        SearchBox(text, placeholder: placeholder, fontSize: Palette.SmallSize, onTextChanged: onTextChanged, onSubmit: onSubmit,
            maxWidth: width, grow: 1, shrink: 1, minWidth: 72, enabled: Bind(enabled), accessibilityLabel: accessibilityLabel);

    /// <summary>
    /// What a pane says when it has nothing to show: centered, in secondary words kept to a readable width; scrolled in
    /// a pane too short for it.
    /// </summary>
    public static void EmptyMessage(string text) => EmptyMessage(() => text);

    public static void EmptyMessage(Func<string> text) =>
        ScrollView(content: () => EmptyState(message: Bind(text), maxWidth: 380, margin: new Thickness(20, 28), horizontalAlignment: Alignment.Center));
}
