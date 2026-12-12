namespace Cis.UI;

public static partial class Markup
{
    private static Expander NewExpander(Binding<bool> isExpanded, Prop<string> header, Action<bool>? onExpandedChanged)
    {
        var expander = new Expander();
        header.Apply(expander, static (e, v) => e.Header = v);
        // The expander setting back what it reported changes nothing.
        if (isExpanded.Apply(expander, static (e, v) => e.IsExpanded = v) is { } write) expander.ExpandedChanged += write;
        if (onExpandedChanged is not null) expander.ExpandedChanged += onExpandedChanged;
        return expander;
    }

    /// <summary>
    /// Builds the heading's content now, and what the expander holds now if it is expanded, else the first time it
    /// expands: in the theme and for the window of the block it is made in, owned by the expander, as if built then.
    /// </summary>
    private static void BuildExpander(Expander expander, Content? headerContent, Content? content, Prop<Theme>? theme)
    {
        var inTheme = Builder.ThemeFor(theme);
        if (headerContent is not null) Builder.FillPanel(expander.HeaderContent, headerContent, inTheme);
        if (content is null) return;
        if (expander.IsExpanded)
        {
            Builder.FillPanel(expander.Content, content, inTheme);
            return;
        }
        var window = Builder.Target.Window;
        void BuildOnce(bool expanded)
        {
            if (!expanded || expander.IsDisposed) return;
            expander.ExpandedChanged -= BuildOnce;
            Reactive.Reactive.Untracked(() => expander.Run(() =>
                Builder.Fill(new Region(new PanelHost(expander.Content), inTheme, window ?? expander.Window), content)));
        }
        expander.ExpandedChanged += BuildOnce;
    }
}
