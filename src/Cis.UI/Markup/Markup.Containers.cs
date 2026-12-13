using Cis.Reactive;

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
        var values = Builder.Target.Values;
        void BuildOnce(bool expanded)
        {
            if (!expanded || expander.IsDisposed) return;
            expander.ExpandedChanged -= BuildOnce;
            Reactive.Reactive.Untracked(() => expander.Run(() =>
                Builder.Fill(new Region(new PanelHost(expander.Content), inTheme, window ?? expander.Window, values), content)));
        }
        expander.ExpandedChanged += BuildOnce;
    }

    private static Drawer NewDrawer(Binding<bool> isOpen, Binding<float>? length, DrawerEdge edge, Prop<float>? minLength, Prop<float>? minContentLength,
        Prop<float>? headerLength, BrushValue? headerBackground, Prop<Thickness>? headerPadding, bool showsOpenButton, Action<bool>? onOpenChanged)
    {
        var drawer = new Drawer { Edge = edge, ShowsOpenButton = showsOpenButton };
        minLength?.Apply(drawer, static (d, v) => d.MinLength = v);
        minContentLength?.Apply(drawer, static (d, v) => d.MinContentLength = v);
        headerLength?.Apply(drawer, static (d, v) => d.HeaderLength = v);
        headerBackground?.Apply(drawer, static (d, v) => d.HeaderBackground = v);
        headerPadding?.Apply(drawer, static (d, v) => d.HeaderPadding = v);
        // Whether it is open before its length: built open (state put back), it is as long as it was, not opened to
        // its least length.
        if (isOpen.Apply(drawer, static (d, v) => d.IsOpen = v) is { } writeOpen) drawer.OpenChanged += writeOpen;
        if (length is { } given && given.Apply(drawer, static (d, v) => d.Length = v) is { } writeLength) drawer.LengthChanged += writeLength;
        if (onOpenChanged is not null) drawer.OpenChanged += onOpenChanged;
        return drawer;
    }

    /// <summary>
    /// Builds the header and the content now, and the drawer's body now if it is open, else the first time it opens: in
    /// the theme and for the window of the block it is made in, owned by the drawer, as if built then.
    /// </summary>
    private static void BuildDrawer(Drawer drawer, Content? header, Content? body, Content? content, Prop<Theme>? theme)
    {
        var inTheme = Builder.ThemeFor(theme);
        if (header is not null) Builder.FillPanel(drawer.Header, header, inTheme);
        if (content is not null) Builder.FillPanel(drawer.Content, content, inTheme);
        if (body is null) return;
        if (drawer.IsOpen)
        {
            Builder.FillPanel(drawer.Body, body, inTheme);
            return;
        }
        var window = Builder.Target.Window;
        var values = Builder.Target.Values;
        void BuildOnce(bool open)
        {
            if (!open || drawer.IsDisposed) return;
            drawer.OpenChanged -= BuildOnce;
            Reactive.Reactive.Untracked(() => drawer.Run(() =>
                Builder.Fill(new Region(new PanelHost(drawer.Body), inTheme, window ?? drawer.Window, values), body)));
        }
        drawer.OpenChanged += BuildOnce;
    }

    private static TabBar NewTabBar(Prop<bool>? showsSelection, Prop<bool>? showsRule)
    {
        var bar = new TabBar();
        showsSelection?.Apply(bar, static (b, v) => b.ShowsSelection = v);
        showsRule?.Apply(bar, static (b, v) => b.ShowsRule = v);
        return bar;
    }

    private static void BuildContent(TabBar bar, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(bar.Items, content, Builder.ThemeFor(theme));
    }

    private static void BuildContent(TabView view, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(view.Bar.Items, content, Builder.ThemeFor(theme));
    }

    private static TabItem NewTabItem<T>(Signal<T> selection, T value, Prop<string> text, Prop<VectorIcon?>? icon, Prop<int?>? count, Action? onChosen,
        Action? onClose)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return NewTabItem(() => selection.Value, chosen => selection.Value = chosen, value, text, icon, count, onChosen, onClose);
    }

    private static TabItem NewTabItem<T>(Binding<T> selection, T value, Prop<string> text, Prop<VectorIcon?>? icon, Prop<int?>? count, Action? onChosen,
        Action? onClose)
    {
        var (read, write) = selection.Shared("The tabs of a bar");
        return NewTabItem(read, write, value, text, icon, count, onChosen, onClose);
    }

    private static TabItem NewTabItem<T>(Func<T> read, Action<T> write, T value, Prop<string> text, Prop<VectorIcon?>? icon, Prop<int?>? count,
        Action? onChosen, Action? onClose)
    {
        var item = new TabItem();
        text.Apply(item, static (i, v) => i.Text = v);
        icon?.Apply(item, static (i, v) => i.Icon = v);
        count?.Apply(item, static (i, v) => i.Count = v);
        item.Bind(() => EqualityComparer<T>.Default.Equals(read(), value), selected => item.IsSelected = selected);
        item.Chosen += () =>
        {
            write(value);
            onChosen?.Invoke();
        };
        if (onClose is not null)
        {
            item.IsClosable = true;
            item.CloseRequested += onClose;
        }
        return item;
    }

    /// <summary>Gives the tab its page, built later (the first time it is chosen in a view) in the block's theme and for its window.</summary>
    private static void BuildContent(TabItem item, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) item.SetPage(content, Builder.ThemeFor(theme), Builder.Target.Window, Builder.Target.Values);
    }
}
