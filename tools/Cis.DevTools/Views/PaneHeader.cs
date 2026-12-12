using Cis.Reactive;
using Cis.Text;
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
                    Label(note, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1, shrink: 1, minWidth: 0);
                    Spacer();
                    actions?.Invoke();
                });
            Rule();
        });
    }

    /// <summary>A line across, under a bar.</summary>
    public static void Rule() => Box(height: 1, background: Themed(Palette.Separator), accessibilityHidden: true);

    /// <summary>A short line up and down between groups of a bar.</summary>
    public static void VerticalRule(Thickness margin = default, Prop<bool>? visible = null) =>
        Box(width: 1, height: 16, margin: margin, shrink: 0, background: Themed(Palette.Separator), accessibilityHidden: true, visible: visible);

    /// <summary>
    /// A search field: a glass, then the words typed, in a rounded well that shows the accent's ring while it has focus.
    /// It grows to <paramref name="width"/> where there is room and gives it up, down to a few words' width, where there isn't.
    /// </summary>
    public static void SearchField(Signal<string> text, string placeholder, string accessibilityLabel, Func<bool> enabled,
        float width, Action<string>? onTextChanged = null, Action? onSubmit = null)
    {
        var usable = Bind(enabled);
        // Follows focus wherever it goes, back to false also when the field is disabled or leaves the tree.
        var focused = new Signal<bool>(false);
        Flex(alignItems: Alignment.Center, spacing: 5, padding: new Thickness(6, 0), height: 22, maxWidth: width, grow: 1, shrink: 1, minWidth: 72,
            cornerRadius: 5, background: Themed(t => usable.Value ? t.ControlFill : t.ControlFillDisabled), borderWidth: 1,
            borderBrush: Themed(t => focused.Value ? t.Accent : t.Border), content: () =>
            {
                Icons.Search();
                TextBox(text, placeholder: placeholder, style: TextBoxStyle.Plain, fontSize: Palette.SmallSize, grow: 1, shrink: 1, minWidth: 0,
                    accessibilityLabel: accessibilityLabel, enabled: usable, onTextChanged: onTextChanged, onSubmit: onSubmit,
                    focused: focused.Is(true));
            });
    }

    /// <summary>
    /// What a pane says when it has nothing to show: centered, in secondary words kept to a readable width; scrolled in
    /// a pane too short for it.
    /// </summary>
    public static void EmptyMessage(string text) => EmptyMessage(() => text);

    public static void EmptyMessage(Func<string> text) =>
        ScrollView(content: () => Label(text, wrapping: TextWrapping.Wrap, textAlignment: TextAlignment.Center,
            foreground: Themed(t => t.SecondaryForeground), maxWidth: 340, margin: new Thickness(20, 28), horizontalAlignment: Alignment.Center));
}
