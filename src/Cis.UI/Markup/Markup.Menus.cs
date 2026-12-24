using Cis.Reactive;

namespace Cis.UI;

public static partial class Markup
{
    /// <summary>
    /// Makes a menu of what <paramref name="block"/> builds (its <c>MenuItem</c>s and <c>MenuSeparator</c>s), each time
    /// it is called: a menu is made as it opens and disposed, with what the block built, as it closes.
    /// </summary>
    /// <remarks>
    /// The menu belongs to nothing but itself (it is made as an event handler or a timer runs, and outlives neither its
    /// opening nor whatever was being computed), and the block is built in the theme and for the window of the block
    /// that declared it, with the values provided to it, as a list's rows are.
    /// </remarks>
    private static Func<Menu> MenuMaker(Content block, IReadOnlySignal<Theme> theme, Window? window, ContextValues? values)
    {
        ArgumentNullException.ThrowIfNull(block);
        return () =>
        {
            Menu? made = null;
            Reactive.Reactive.Detached(0, _ =>
            {
                var menu = new Menu();
                made = menu;
                using (menu.Enter()) Builder.Fill(new Region(new PanelHost(menu.Entries), theme, window, values), block);
            });
            return made!;
        };
    }

    private static MenuButton NewMenuButton(Content menu, Prop<string>? text, Prop<ButtonStyle>? style, Prop<bool>? chevron, PopupPlacement placement,
        Prop<Theme>? theme)
    {
        var button = new MenuButton
        {
            Menu = MenuMaker(menu, Builder.ThemeFor(theme), Builder.Target.Window, Builder.Target.Values),
            Placement = placement,
        };
        style?.Apply(button, static (b, v) => b.Style = v);
        chevron?.Apply(button, static (b, v) => b.ShowsChevron = v);
        if (text is { } t)
        {
            var label = UI.Button.TextContent();
            t.Apply(label, static (l, v) => l.Text = v);
            button.Content = label;
        }
        return button;
    }

    private static Toolbar NewToolbar(Prop<float>? spacing)
    {
        var toolbar = new Toolbar();
        spacing?.Apply(toolbar, static (t, v) => t.Spacing = v);
        return toolbar;
    }

    private static void BuildContent(Toolbar toolbar, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(toolbar.Items, content, Builder.ThemeFor(theme));
    }

    private static MenuItem NewMenuItem(Prop<string> text, Action? onClick, Prop<VectorIcon?>? icon, KeyGesture? shortcut, Prop<bool>? isChecked,
        Content? submenu, Prop<string>? subtitle, Prop<Theme>? theme)
    {
        var item = new MenuItem { Shortcut = shortcut };
        text.Apply(item, static (i, v) => i.Text = v);
        icon?.Apply(item, static (i, v) => i.Icon = v);
        isChecked?.Apply(item, static (i, v) => i.IsChecked = v);
        subtitle?.Apply(item, static (i, v) => i.Subtitle = v);
        if (onClick is not null) item.Click += onClick;
        if (submenu is not null) item.Submenu = MenuMaker(submenu, Builder.ThemeFor(theme), Builder.Target.Window, Builder.Target.Values);
        return item;
    }
}
