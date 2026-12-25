using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

// What each control function does with its own parameters. The functions themselves, with the parameters every
// element takes, are generated (Markup.g.cs).
public static partial class Markup
{
    /// <summary>A row or column of a <c>Grid</c> as tall or wide as what is in it.</summary>
    public static GridLength Auto => GridLength.Auto;

    /// <summary>
    /// A row or column of a <c>Grid</c> that takes a share of the space the others leave: <c>Fill()</c> one share,
    /// <c>Fill(2)</c> two. A number instead is a fixed size.
    /// </summary>
    public static GridLength Fill(float weight = 1) => GridLength.Fill(weight);

    /// <summary>
    /// A window showing what <paramref name="content"/> builds; open it with <c>Application</c>
    /// (<c>new Application(() => Window(...))</c>). What the block builds, and the bindings made for the window, go
    /// when it closes. Under hot reload (<c>dotnet watch</c>), the block builds the content again when code changes:
    /// state kept outside the block's components stays, what they make for themselves starts over.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="size">The size it opens at, in logical units; across what <paramref name="sizeToContent"/> fits, the room its content is measured in.</param>
    /// <param name="sizeToContent">Which of its sides fit its content as it opens; see <see cref="Cis.UI.Window.SizeToContent"/>.</param>
    /// <param name="minSize">The smallest size the user can resize it to, in logical units; see <see cref="Cis.UI.Window.MinSize"/>.</param>
    /// <param name="placement">Where it opens and whether in full screen, as kept from its <see cref="Cis.UI.Window.Placement"/>; see <see cref="Cis.UI.Window.InitialPlacement"/>.</param>
    /// <param name="topmost">Whether it stays above other apps' windows.</param>
    /// <param name="theme">The theme of what it shows, fixed or reactive.</param>
    /// <param name="titleBar">How its title bar is drawn; see <see cref="Cis.UI.Window.TitleBar"/>.</param>
    /// <param name="extendsIntoSafeArea">
    /// Whether what it shows fills the whole window, under an overlay title bar; see
    /// <see cref="Cis.UI.Window.ExtendsIntoSafeArea"/>.
    /// </param>
    /// <param name="kind">What kind of window it is; see <see cref="Cis.UI.Window.Kind"/>.</param>
    /// <param name="owner">The window it belongs to, open when it opens; see <see cref="Cis.UI.Window.Owner"/>.</param>
    /// <param name="borderless">Whether it has no frame of the system's; see <see cref="Cis.UI.Window.Borderless"/>.</param>
    /// <param name="transparent">Whether what is behind it shows through; see <see cref="Cis.UI.Window.Transparent"/>.</param>
    /// <param name="backdrop">A material of the system's under it; see <see cref="Cis.UI.Window.Backdrop"/>.</param>
    /// <param name="menuBar">
    /// Whether it draws the app's menu bar itself, where the platform puts menus in the windows (Windows, Linux): by default as
    /// one button beside the window's own on Linux, and on Windows under the system's title bar, not in an overlaid one
    /// (place <c>AppMenuBar()</c> there instead); see
    /// <see cref="Cis.UI.Window.MenuBarVisibility"/>.
    /// </param>
    /// <param name="placementName">A name the app remembers its placement under, to open it where the user left it; see <see cref="Cis.UI.Window.PlacementName"/>.</param>
    /// <param name="onClosed">Called once it closed.</param>
    /// <param name="content">The block that builds the one element it shows.</param>
    public static Window Window(
        string title,
        Size? size = null,
        SizeToContent sizeToContent = SizeToContent.None,
        Size? minSize = null,
        WindowPlacement? placement = null,
        bool topmost = false,
        Prop<Theme>? theme = null,
        TitleBarStyle titleBar = TitleBarStyle.Standard,
        bool extendsIntoSafeArea = false,
        WindowKind kind = WindowKind.Standard,
        Window? owner = null,
        bool borderless = false,
        bool transparent = false,
        WindowBackdrop backdrop = WindowBackdrop.None,
        MenuBarVisibility menuBar = MenuBarVisibility.Automatic,
        string? placementName = null,
        Action? onClosed = null,
        Content? content = null) =>
        NewWindow(title, size, sizeToContent, minSize, placement, topmost, theme is null ? null : _ => theme.Value, titleBar, extendsIntoSafeArea,
            new WindowShape(kind, owner, borderless, transparent, backdrop, menuBar, placementName), onClosed, content);

    /// <summary>
    /// A window showing what <paramref name="content"/> builds, its theme worked out from the system's appearance:
    /// <c>theme: scheme =&gt; settings.ThemeFor(scheme)</c>. The function runs again when the system turns light or
    /// dark, and when a signal it reads changes, so an app's own theme (its accent, its type size, the user's choice of
    /// light, dark or the system's) follows both. To follow what the user asks of contrast too, give a function of both
    /// (the other overload). Otherwise as the other <c>Window</c>.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="theme">The theme of what it shows, for the system's appearance (light or dark) as it is now.</param>
    /// <param name="size">The size it opens at, in logical units; across what <paramref name="sizeToContent"/> fits, the room its content is measured in.</param>
    /// <param name="sizeToContent">Which of its sides fit its content as it opens; see <see cref="Cis.UI.Window.SizeToContent"/>.</param>
    /// <param name="minSize">The smallest size the user can resize it to, in logical units; see <see cref="Cis.UI.Window.MinSize"/>.</param>
    /// <param name="placement">Where it opens and whether in full screen, as kept from its <see cref="Cis.UI.Window.Placement"/>; see <see cref="Cis.UI.Window.InitialPlacement"/>.</param>
    /// <param name="topmost">Whether it stays above other apps' windows.</param>
    /// <param name="titleBar">How its title bar is drawn; see <see cref="Cis.UI.Window.TitleBar"/>.</param>
    /// <param name="extendsIntoSafeArea">
    /// Whether what it shows fills the whole window, under an overlay title bar; see
    /// <see cref="Cis.UI.Window.ExtendsIntoSafeArea"/>.
    /// </param>
    /// <param name="kind">What kind of window it is; see <see cref="Cis.UI.Window.Kind"/>.</param>
    /// <param name="owner">The window it belongs to, open when it opens; see <see cref="Cis.UI.Window.Owner"/>.</param>
    /// <param name="borderless">Whether it has no frame of the system's; see <see cref="Cis.UI.Window.Borderless"/>.</param>
    /// <param name="transparent">Whether what is behind it shows through; see <see cref="Cis.UI.Window.Transparent"/>.</param>
    /// <param name="backdrop">A material of the system's under it; see <see cref="Cis.UI.Window.Backdrop"/>.</param>
    /// <param name="menuBar">
    /// Whether it draws the app's menu bar itself, where the platform puts menus in the windows (Windows, Linux): by default as
    /// one button beside the window's own on Linux, and on Windows under the system's title bar, not in an overlaid one
    /// (place <c>AppMenuBar()</c> there instead); see
    /// <see cref="Cis.UI.Window.MenuBarVisibility"/>.
    /// </param>
    /// <param name="placementName">A name the app remembers its placement under, to open it where the user left it; see <see cref="Cis.UI.Window.PlacementName"/>.</param>
    /// <param name="onClosed">Called once it closed.</param>
    /// <param name="content">The block that builds the one element it shows.</param>
    public static Window Window(
        string title,
        Func<ColorScheme, Theme> theme,
        Size? size = null,
        SizeToContent sizeToContent = SizeToContent.None,
        Size? minSize = null,
        WindowPlacement? placement = null,
        bool topmost = false,
        TitleBarStyle titleBar = TitleBarStyle.Standard,
        bool extendsIntoSafeArea = false,
        WindowKind kind = WindowKind.Standard,
        Window? owner = null,
        bool borderless = false,
        bool transparent = false,
        WindowBackdrop backdrop = WindowBackdrop.None,
        MenuBarVisibility menuBar = MenuBarVisibility.Automatic,
        string? placementName = null,
        Action? onClosed = null,
        Content? content = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return NewWindow(title, size, sizeToContent, minSize, placement, topmost, window => Bind(() => theme(window.ColorScheme)), titleBar, extendsIntoSafeArea,
            new WindowShape(kind, owner, borderless, transparent, backdrop, menuBar, placementName), onClosed, content);
    }

    /// <summary>
    /// A window showing what <paramref name="content"/> builds, its theme worked out from the system's appearance and
    /// what the user asks of contrast: <c>theme: (scheme, contrast) =&gt; settings.ThemeFor(scheme).WithContrast(contrast)</c>
    /// (see <see cref="Theme.WithContrast"/>). The function runs again when the system turns light or dark, when the
    /// user asks for more contrast or turns a high contrast theme on or off (<see cref="Cis.UI.Window.Contrast"/>), and
    /// when a signal it reads changes. Otherwise as the other <c>Window</c>.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="theme">The theme of what it shows, for the system's appearance (light or dark) and what the user asks of contrast, as they are now.</param>
    /// <param name="size">The size it opens at, in logical units; across what <paramref name="sizeToContent"/> fits, the room its content is measured in.</param>
    /// <param name="sizeToContent">Which of its sides fit its content as it opens; see <see cref="Cis.UI.Window.SizeToContent"/>.</param>
    /// <param name="minSize">The smallest size the user can resize it to, in logical units; see <see cref="Cis.UI.Window.MinSize"/>.</param>
    /// <param name="placement">Where it opens and whether in full screen, as kept from its <see cref="Cis.UI.Window.Placement"/>; see <see cref="Cis.UI.Window.InitialPlacement"/>.</param>
    /// <param name="topmost">Whether it stays above other apps' windows.</param>
    /// <param name="titleBar">How its title bar is drawn; see <see cref="Cis.UI.Window.TitleBar"/>.</param>
    /// <param name="extendsIntoSafeArea">
    /// Whether what it shows fills the whole window, under an overlay title bar; see
    /// <see cref="Cis.UI.Window.ExtendsIntoSafeArea"/>.
    /// </param>
    /// <param name="kind">What kind of window it is; see <see cref="Cis.UI.Window.Kind"/>.</param>
    /// <param name="owner">The window it belongs to, open when it opens; see <see cref="Cis.UI.Window.Owner"/>.</param>
    /// <param name="borderless">Whether it has no frame of the system's; see <see cref="Cis.UI.Window.Borderless"/>.</param>
    /// <param name="transparent">Whether what is behind it shows through; see <see cref="Cis.UI.Window.Transparent"/>.</param>
    /// <param name="backdrop">A material of the system's under it; see <see cref="Cis.UI.Window.Backdrop"/>.</param>
    /// <param name="menuBar">
    /// Whether it draws the app's menu bar itself, where the platform puts menus in the windows (Windows, Linux); see
    /// <see cref="Cis.UI.Window.MenuBarVisibility"/>.
    /// </param>
    /// <param name="placementName">A name the app remembers its placement under, to open it where the user left it; see <see cref="Cis.UI.Window.PlacementName"/>.</param>
    /// <param name="onClosed">Called once it closed.</param>
    /// <param name="content">The block that builds the one element it shows.</param>
    public static Window Window(
        string title,
        Func<ColorScheme, ContrastPreference, Theme> theme,
        Size? size = null,
        SizeToContent sizeToContent = SizeToContent.None,
        Size? minSize = null,
        WindowPlacement? placement = null,
        bool topmost = false,
        TitleBarStyle titleBar = TitleBarStyle.Standard,
        bool extendsIntoSafeArea = false,
        WindowKind kind = WindowKind.Standard,
        Window? owner = null,
        bool borderless = false,
        bool transparent = false,
        WindowBackdrop backdrop = WindowBackdrop.None,
        MenuBarVisibility menuBar = MenuBarVisibility.Automatic,
        string? placementName = null,
        Action? onClosed = null,
        Content? content = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return NewWindow(title, size, sizeToContent, minSize, placement, topmost, window => Bind(() => theme(window.ColorScheme, window.Contrast)), titleBar, extendsIntoSafeArea,
            new WindowShape(kind, owner, borderless, transparent, backdrop, menuBar, placementName), onClosed, content);
    }

    /// <summary>What kind of window, what frame and background, and whether it draws the app's menu bar, a <c>Window</c> opens with.</summary>
    private readonly record struct WindowShape(WindowKind Kind, Window? Owner, bool Borderless, bool Transparent, WindowBackdrop Backdrop, MenuBarVisibility MenuBar, string? PlacementName);

    private static Window NewWindow(string title, Size? size, SizeToContent sizeToContent, Size? minSize, WindowPlacement? placement, bool topmost, Func<Window, Prop<Theme>>? theme, TitleBarStyle titleBar,
        bool extendsIntoSafeArea, WindowShape shape, Action? onClosed, Content? content)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = sizeToContent,
            IsTopmost = topmost,
            TitleBar = titleBar,
            ExtendsIntoSafeArea = extendsIntoSafeArea,
            Kind = shape.Kind,
            Owner = shape.Owner,
            Borderless = shape.Borderless,
            Transparent = shape.Transparent,
            Backdrop = shape.Backdrop,
            MenuBarVisibility = shape.MenuBar,
            PlacementName = shape.PlacementName,
        };
        if (size is { } s) window.InitialSize = s;
        if (minSize is { } least) window.MinSize = least;
        window.InitialPlacement = placement;
        var owner = new Owner();
        window.Closed += owner.Dispose;
        if (onClosed is not null) window.Closed += onClosed;
        // Made under the window's owner, so what the theme binds goes when it closes.
        using (owner.Enter()) theme?.Invoke(window).Apply(owner, value => window.Theme = value);
        if (content is not null)
        {
            // Kept, to build the content again when its code changes under hot reload (Window.Reload).
            var block = new WindowContentBlock(owner, content);
            block.Build(window);
            window.ContentBlock = block;
        }
        return window;
    }

    private static void BuildContent(Panel panel, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(panel, content, Builder.ThemeFor(theme));
    }

    private static void BuildContent(Button button, Content? content, Prop<Theme>? theme)
    {
        if (content is null) return;
        Builder.FillSlot("A button's content", () => button.Content, element => button.Content = element, content, Builder.ThemeFor(theme));
    }

    private static void BuildContent(ScrollView view, Content? content, Prop<Theme>? theme)
    {
        if (content is null) return;
        Builder.FillSlot("A scroll view's content", () => view.Content, element => view.Content = element, content, Builder.ThemeFor(theme));
    }

    private static void BuildPanes(SplitView view, Content? first, Content? second, Prop<Theme>? theme)
    {
        var inTheme = Builder.ThemeFor(theme);
        if (first is not null) Builder.FillSlot("A split view's first pane", () => view.First, element => view.First = element, first, inTheme);
        if (second is not null) Builder.FillSlot("A split view's second pane", () => view.Second, element => view.Second = element, second, inTheme);
    }

    private static void BuildContent(Clock clock, Action<IReadOnlySignal<float>>? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(clock, () => content(clock.Time), Builder.ThemeFor(theme));
    }

    private static Clock NewClock(Prop<bool>? running)
    {
        var clock = new Clock();
        running?.Apply(clock, static (c, v) => c.IsRunning = v);
        return clock;
    }

    private static Separator NewSeparator(Orientation orientation, Prop<float>? thickness)
    {
        var separator = new Separator { Orientation = orientation };
        thickness?.Apply(separator, static (e, v) => e.Thickness = v);
        return separator;
    }

    private static Group NewGroup(Prop<string>? header, Prop<string>? footer)
    {
        var group = new Group();
        header?.Apply(group, static (g, v) => g.Header = v);
        footer?.Apply(group, static (g, v) => g.Footer = v);
        return group;
    }

    private static void BuildContent(Group group, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(group.Rows, content, Builder.ThemeFor(theme));
    }

    private static FormRow NewFormRow(Prop<string> title, Prop<string>? description)
    {
        var row = new FormRow();
        title.Apply(row, static (r, v) => r.Title = v);
        description?.Apply(row, static (r, v) => r.Description = v);
        return row;
    }

    private static void BuildContent(FormRow row, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(row.Controls, content, Builder.ThemeFor(theme));
    }

    private static NavigationItem NewNavigationItem<T>(Signal<T> selection, T value, Prop<string> text, Prop<VectorIcon?>? icon, Prop<int?>? count,
        Action? onChosen)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return NewNavigationItem(() => selection.Value, chosen => selection.Value = chosen, value, text, icon, count, onChosen);
    }

    private static NavigationItem NewNavigationItem<T>(Binding<T> selection, T value, Prop<string> text, Prop<VectorIcon?>? icon, Prop<int?>? count,
        Action? onChosen)
    {
        var (read, write) = selection.Shared("The items of a navigation list");
        return NewNavigationItem(read, write, value, text, icon, count, onChosen);
    }

    private static NavigationItem NewNavigationItem<T>(Func<T> read, Action<T> write, T value, Prop<string> text, Prop<VectorIcon?>? icon,
        Prop<int?>? count, Action? onChosen)
    {
        var item = new NavigationItem();
        text.Apply(item, static (i, v) => i.Text = v);
        icon?.Apply(item, static (i, v) => i.Icon = v);
        count?.Apply(item, static (i, v) => i.Count = v);
        item.Bind(() => EqualityComparer<T>.Default.Equals(read(), value), selected => item.IsSelected = selected);
        item.Chosen += () =>
        {
            write(value);
            onChosen?.Invoke();
        };
        return item;
    }

    private static void BuildContent(NavigationItem item, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(item.Leading, content, Builder.ThemeFor(theme));
    }

    private static NavigationHeader NewNavigationHeader(Prop<string> text)
    {
        var header = new NavigationHeader();
        text.Apply(header, static (h, v) => h.Text = v);
        return header;
    }

    private static PageHeader NewPageHeader(Prop<string> title, Prop<string>? subtitle)
    {
        var header = new PageHeader();
        title.Apply(header, static (h, v) => h.Title = v);
        subtitle?.Apply(header, static (h, v) => h.Subtitle = v);
        return header;
    }

    private static void BuildContent(PageHeader header, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(header.Actions, content, Builder.ThemeFor(theme));
    }

    private static EmptyState NewEmptyState(Prop<string>? title, Prop<string>? message, VectorIcon? icon)
    {
        var empty = new EmptyState { Icon = icon };
        title?.Apply(empty, static (e, v) => e.Title = v);
        message?.Apply(empty, static (e, v) => e.Message = v);
        return empty;
    }

    private static void BuildContent(EmptyState empty, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(empty.Actions, content, Builder.ThemeFor(theme));
    }

    private static InfoBar NewInfoBar(Prop<string>? title, Prop<string>? message, Prop<NoticeStyle>? style, Binding<bool>? isOpen, Prop<bool>? closable,
        Action? onClosed)
    {
        var bar = new InfoBar();
        title?.Apply(bar, static (e, v) => e.Title = v);
        message?.Apply(bar, static (e, v) => e.Message = v);
        style?.Apply(bar, static (e, v) => e.Style = v);
        closable?.Apply(bar, static (e, v) => e.IsClosable = v);
        // The bar setting back what it reported changes nothing.
        if (isOpen?.Apply(bar, static (e, v) => e.IsOpen = v) is { } write) bar.OpenChanged += write;
        if (onClosed is not null) bar.Closed += onClosed;
        return bar;
    }

    private static void BuildContent(InfoBar bar, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(bar.Actions, content, Builder.ThemeFor(theme));
    }

    private static KeyValueList NewKeyValueList(Prop<float>? rowSpacing, Prop<float>? columnSpacing)
    {
        var list = new KeyValueList();
        rowSpacing?.Apply(list, static (l, v) => l.RowSpacing = v);
        columnSpacing?.Apply(list, static (l, v) => l.ColumnSpacing = v);
        return list;
    }

    private static KeyValue NewKeyValue(Prop<string> key, Prop<string>? value)
    {
        var row = new KeyValue();
        key.Apply(row, static (r, v) => r.Key = v);
        value?.Apply(row, static (r, v) => r.Value = v);
        return row;
    }

    private static void BuildContent(KeyValue row, Content? content, Prop<Theme>? theme)
    {
        if (content is not null) Builder.FillPanel(row.Values, content, Builder.ThemeFor(theme));
    }

    private static Badge NewBadge(Prop<string> text, Prop<BadgeStyle>? style)
    {
        var badge = new Badge();
        text.Apply(badge, static (b, v) => b.Text = v);
        style?.Apply(badge, static (b, v) => b.Style = v);
        return badge;
    }

    private static Badge NewBadge(Func<string> text, Prop<BadgeStyle>? style) => NewBadge(Bind(text), style);

    private static Link NewLink(Prop<string> text, Prop<Uri?>? url, Action? onClick, Prop<bool>? underlined)
    {
        var link = new Link();
        text.Apply(link, static (l, v) => l.Text = v);
        url?.Apply(link, static (l, v) => l.Url = v);
        underlined?.Apply(link, static (l, v) => l.IsUnderlined = v);
        if (onClick is not null) link.Click += onClick;
        return link;
    }

    private static Icon NewIcon(Prop<VectorIcon> icon, Prop<float>? size)
    {
        var element = new Icon();
        icon.Apply(element, static (e, v) => e.Source = v);
        size?.Apply(element, static (e, v) => e.Size = v);
        return element;
    }

    private static Image NewImage(ImageValue source, Prop<Stretch>? stretch, Prop<float>? density, Prop<ImagePlayback>? playback)
    {
        var image = new Image();
        source.Apply(image, static (i, v) => i.Source = v);
        stretch?.Apply(image, static (i, v) => i.Stretch = v);
        density?.Apply(image, static (i, v) => i.Density = v);
        playback?.Apply(image, static (i, v) => i.Playback = v);
        return image;
    }

    private static VideoView NewVideoView(Prop<MediaPlayer?>? player, Prop<VideoSurface?>? source, Prop<Stretch>? stretch)
    {
        var view = new VideoView();
        player?.Apply(view, static (v, p) => v.Player = p);
        source?.Apply(view, static (v, s) => v.Source = s);
        stretch?.Apply(view, static (v, s) => v.Stretch = s);
        return view;
    }

    private static StackPanel NewStackPanel(Orientation orientation, Prop<float>? spacing)
    {
        var panel = new StackPanel(orientation);
        spacing?.Apply(panel, static (p, v) => p.Spacing = v);
        return panel;
    }

    private static Flex NewFlex(
        Orientation orientation, bool wrap, Prop<FlexJustify>? justify, Prop<Alignment>? alignItems, Prop<float>? spacing, Prop<float>? lineSpacing)
    {
        var flex = new Flex(orientation) { Wrap = wrap };
        justify?.Apply(flex, static (f, v) => f.Justify = v);
        alignItems?.Apply(flex, static (f, v) => f.AlignItems = v);
        spacing?.Apply(flex, static (f, v) => f.Spacing = v);
        lineSpacing?.Apply(flex, static (f, v) => f.LineSpacing = v);
        return flex;
    }

    private static Grid NewGrid(IReadOnlyList<GridLength>? columns, IReadOnlyList<GridLength>? rows, float columnSpacing, float rowSpacing)
    {
        var grid = new Grid { ColumnSpacing = columnSpacing, RowSpacing = rowSpacing };
        if (columns is not null) grid.Columns = columns;
        if (rows is not null) grid.Rows = rows;
        return grid;
    }

    private static ScrollView NewScrollView(bool horizontal, bool vertical, float? minContentWidth, bool followEnd) =>
        new() { HorizontalScroll = horizontal, VerticalScroll = vertical, MinContentWidth = minContentWidth ?? float.NaN, FollowsEnd = followEnd };

    private static SplitView NewSplitView(
        Orientation orientation, Binding<float>? position, Prop<float>? minFirst, Prop<float>? minSecond, SplitPane fixedPane,
        Action<float>? onPositionChanged, Action<bool>? onDraggingChanged)
    {
        var view = new SplitView { Orientation = orientation, FixedPane = fixedPane };
        minFirst?.Apply(view, static (v, m) => v.MinFirst = m);
        minSecond?.Apply(view, static (v, m) => v.MinSecond = m);
        if (position is { } where && where.Apply(view, static (v, p) => v.Position = p) is { } write) view.PositionChanged += write;
        if (onPositionChanged is not null) view.PositionChanged += onPositionChanged;
        if (onDraggingChanged is not null) view.DraggingChanged += onDraggingChanged;
        return view;
    }

    private static VirtualList NewVirtualList(
        Prop<int> count, Action<IReadOnlySignal<int>> template, float? rowHeight, float? itemWidth, float columnSpacing, Func<int, object?>? itemKey,
        float? minRowWidth, bool followEnd, Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(template);
        // Rows are made as the list scrolls, long after this block: in the theme they would have been built in now.
        var rowTheme = Builder.ThemeFor(theme);
        var rowWindow = Builder.Target.Window;
        var rowValues = Builder.Target.Values;
        var list = new VirtualList(index => Builder.BuildOne(() => template(index), "A list's row", rowTheme, rowWindow, rowValues))
        {
            RowHeight = rowHeight ?? float.NaN,
            ItemWidth = itemWidth ?? float.NaN,
            ColumnSpacing = columnSpacing,
            ItemKey = itemKey,
            // Rows kept at a least width scroll across a narrower list.
            HorizontalScroll = minRowWidth is not null,
            MinRowWidth = minRowWidth ?? float.NaN,
            FollowsEnd = followEnd,
        };
        count.Apply(list, static (l, v) => l.Count = v);
        return list;
    }

    private static VirtualList<T> NewVirtualList<T>(
        ReactiveList<T> items, Action<IReadOnlySignal<T>> template, float? rowHeight, float? itemWidth, float columnSpacing, Func<T, object?>? itemKey,
        float? minRowWidth, bool followEnd, Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(template);
        // Rows are made as the list scrolls, long after this block: in the theme they would have been built in now.
        var rowTheme = Builder.ThemeFor(theme);
        var rowWindow = Builder.Target.Window;
        var rowValues = Builder.Target.Values;
        return new VirtualList<T>(items, item => Builder.BuildOne(() => template(item), "A list's row", rowTheme, rowWindow, rowValues), itemKey)
        {
            RowHeight = rowHeight ?? float.NaN,
            ItemWidth = itemWidth ?? float.NaN,
            ColumnSpacing = columnSpacing,
            // Rows kept at a least width scroll across a narrower list.
            HorizontalScroll = minRowWidth is not null,
            MinRowWidth = minRowWidth ?? float.NaN,
            FollowsEnd = followEnd,
        };
    }

    private static ListBox<T> NewListBox<T>(ReactiveList<T> items, Action<IReadOnlySignal<T>> template, Signal<T>? selected, ReactiveList<T>? selection,
        Prop<bool>? multiple, Func<T, object?>? itemKey, Action<T>? onActivate, float? rowHeight, Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(template);
        // Rows are made as the list scrolls, long after this block: in the theme they would have been built in now.
        var rowTheme = Builder.ThemeFor(theme);
        var rowWindow = Builder.Target.Window;
        var rowValues = Builder.Target.Values;
        var list = new ListBox<T>(items, item => Builder.BuildOne(() => template(item), "A list box's row", rowTheme, rowWindow, rowValues), itemKey)
        {
            RowHeight = rowHeight ?? float.NaN,
        };
        BindSelection(list, selected, selection, multiple, onActivate);
        return list;
    }

    private static Table<T> NewTable<T>(ReactiveList<T> items, IReadOnlyList<TableColumn<T>> columns, Signal<T>? selected, ReactiveList<T>? selection,
        Prop<bool>? multiple, Func<T, object?>? itemKey, Action<T>? onActivate, Binding<TableSort?>? sort, float? rowHeight, Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(columns);
        // Cells are made as the table scrolls, long after this block: in the theme they would have been built in now.
        var rowTheme = Builder.ThemeFor(theme);
        var rowWindow = Builder.Target.Window;
        var rowValues = Builder.Target.Values;
        foreach (var column in columns)
        {
            if (column?.Template is { } template && column.Cell is null)
            {
                column.Cell = item => Builder.BuildOne(() => template(item), "A table's cell", rowTheme, rowWindow, rowValues);
            }
        }
        var table = new Table<T>(items, columns, itemKey)
        {
            RowHeight = rowHeight ?? float.NaN,
        };
        foreach (var column in columns)
        {
            if (column.WidthBinding?.Apply(table, (_, value) => column.Width = value) is { } write) column.WidthChanged += () => write(column.Width);
        }
        BindSelection(table, selected, selection, multiple, onActivate);
        if (sort?.Apply(table, static (t, value) => t.Sort = value) is { } writeSort) table.SortChanged += () => writeSort(table.Sort);
        return table;
    }

    /// <summary>Binds a list box's selection both ways: the item chosen last, every item selected, and whether many can be.</summary>
    private static void BindSelection<T>(ListBox<T> list, Signal<T>? selected, ReactiveList<T>? selection, Prop<bool>? multiple, Action<T>? onActivate)
    {
        multiple?.Apply(list, static (l, v) => l.AllowsMultipleSelection = v);
        if (onActivate is not null) list.ItemActivated += onActivate;
        var comparer = EqualityComparer<T>.Default;
        // While the selection the app set is being applied: the list isn't written back as it is followed.
        var following = false;
        list.SelectionChanged += () =>
        {
            if (selected is not null && list.HasCurrentItem && !comparer.Equals(selected.Peek(), list.CurrentItem)) selected.Value = list.CurrentItem;
            if (selection is not null && !following && !selection.Peek().SequenceEqual(list.SelectedItems, comparer)) selection.Reset(list.SelectedItems);
        };
        if (selected is not null)
        {
            // The app's choice is selected alone, unless it is the current item already (one of many selected).
            list.Bind(() => selected.Value, value =>
            {
                if (list.HasCurrentItem && comparer.Equals(list.CurrentItem, value)) return;
                list.Select(value);
            });
        }
        if (selection is not null)
        {
            void Apply()
            {
                if (selection.Peek().SequenceEqual(list.SelectedItems, comparer)) return;
                following = true;
                try
                {
                    list.SetSelection(selection.Peek());
                }
                finally
                {
                    following = false;
                }
            }
            if (selection.Peek().Count > 0) Apply();
            var follower = selection.Follow(_ => Apply());
            Reactive.Reactive.OnCleanup(follower.Dispose);
        }
    }

    /// <summary>
    /// A column of a <c>Table</c>: its heading and what its cells show of each item, as text (<paramref name="text"/>)
    /// or as what a block builds (<paramref name="template"/>), one of the two.
    /// </summary>
    /// <typeparam name="T">The type of the table's items.</typeparam>
    /// <param name="header">The column's heading.</param>
    /// <param name="text">What a cell shows of its row's item, on one line ending in an ellipsis where it doesn't fit; signals it reads are followed.</param>
    /// <param name="template">Builds what a cell shows (one element, clipped to the cell) for the item the signal holds.</param>
    /// <param name="width">How wide the column is: a signal binds both ways (it follows the user dragging the divider after the heading).</param>
    /// <param name="minWidth">The least width the column has.</param>
    /// <param name="fill">Whether the column takes the room the columns leave in a wider table, shared with the others that fill.</param>
    /// <param name="align">Where the heading and a text cell's text sit across the column: start, center or end (for numbers).</param>
    /// <param name="sortable">Whether pressing the heading sorts the rows by the column.</param>
    /// <param name="key">What names the column in the table's sort: its heading without one.</param>
    public static TableColumn<T> Column<T>(
        string header,
        Func<T, string?>? text = null,
        [ContentBlock] Action<IReadOnlySignal<T>>? template = null,
        Binding<float>? width = null,
        float minWidth = TableColumn<T>.DefaultMinWidth,
        bool fill = false,
        Alignment align = Alignment.Start,
        bool sortable = false,
        string? key = null)
    {
        if ((text is null) == (template is null)) throw new ArgumentException("A column shows its cells as text or as what a block builds: give one of the two.");
        var column = text is not null ? new TableColumn<T>(header, text) { MinWidth = minWidth, Fills = fill, Alignment = align, Sortable = sortable, Key = key ?? header }
            : new TableColumn<T>(header, template!) { MinWidth = minWidth, Fills = fill, Alignment = align, Sortable = sortable, Key = key ?? header };
        column.WidthBinding = width;
        return column;
    }

    private static TreeView NewTreeView(
        Prop<int> count,
        Action<IReadOnlySignal<int>> template,
        Func<int, int>? level,
        Func<int, bool?>? expanded,
        Func<int, object?>? itemKey,
        Binding<int>? selected,
        Action<int, bool>? onExpand,
        Action<int>? onHover,
        float? rowHeight,
        Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(template);
        // Rows are made as the tree scrolls, long after this block: in the theme they would have been built in now.
        var rowTheme = Builder.ThemeFor(theme);
        var rowWindow = Builder.Target.Window;
        var rowValues = Builder.Target.Values;
        var tree = new TreeView(index => Builder.BuildOne(() => template(index), "A tree's row", rowTheme, rowWindow, rowValues))
        {
            Level = level,
            Expanded = expanded,
            ItemKey = itemKey,
        };
        if (rowHeight is { } height) tree.RowHeight = height;
        // The items before the selection, so that an index given with the items that hold it is kept.
        count.Apply(tree, static (t, v) => t.Count = v);
        if (selected is { } chosen && chosen.Apply(tree, static (t, v) => t.SelectedIndex = v) is { } write) tree.SelectedIndexChanged += write;
        if (onExpand is not null) tree.ExpandRequested += onExpand;
        if (onHover is not null) tree.HoveredIndexChanged += onHover;
        return tree;
    }

    private static Label NewLabel(
        Prop<string> text,
        FontDescription? font,
        Prop<float>? fontSize,
        Prop<float>? fontWeight,
        TextAlignment? textAlignment,
        TextWrapping? wrapping,
        Prop<int>? maxLines,
        Prop<int>? minLines,
        Prop<LabelStyle>? style)
    {
        var label = new Label();
        text.Apply(label, static (l, v) => l.Text = v);
        SetText(label, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style);
        return label;
    }

    private static Label NewLabel(
        Func<string> text,
        FontDescription? font,
        Prop<float>? fontSize,
        Prop<float>? fontWeight,
        TextAlignment? textAlignment,
        TextWrapping? wrapping,
        Prop<int>? maxLines,
        Prop<int>? minLines,
        Prop<LabelStyle>? style)
    {
        ArgumentNullException.ThrowIfNull(text);
        var label = new Label();
        label.Bind(text, value => label.Text = value);
        SetText(label, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style);
        return label;
    }

    private static Label NewLabel(
        Action<TextBuilder> text,
        FontDescription? font,
        Prop<float>? fontSize,
        Prop<float>? fontWeight,
        TextAlignment? textAlignment,
        TextWrapping? wrapping,
        Prop<int>? maxLines,
        Prop<int>? minLines,
        Prop<LabelStyle>? style)
    {
        ArgumentNullException.ThrowIfNull(text);
        var label = new Label();
        // Written into a builder kept for the label: only the writing is tracked; the label takes a copy, and changes
        // only if it differs.
        var builder = new TextBuilder();
        using (label.Enter())
        {
            _ = new Effect(() =>
            {
                builder.Clear();
                text(builder);
                Reactive.Reactive.Detached((label, builder), static state => state.label.SetText(state.builder));
            });
        }
        SetText(label, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style);
        return label;
    }

    private static void SetText(
        Label label,
        FontDescription? font,
        Prop<float>? fontSize,
        Prop<float>? fontWeight,
        TextAlignment? textAlignment,
        TextWrapping? wrapping,
        Prop<int>? maxLines,
        Prop<int>? minLines,
        Prop<LabelStyle>? style)
    {
        if (font is not null) label.Font = font;
        fontSize?.Apply(label, static (l, v) => l.FontSize = v);
        fontWeight?.Apply(label, static (l, v) => l.FontWeight = v);
        if (textAlignment is { } alignment) label.TextAlignment = alignment;
        if (wrapping is { } w) label.Wrapping = w;
        maxLines?.Apply(label, static (l, v) => l.MaxLines = v);
        minLines?.Apply(label, static (l, v) => l.MinLines = v);
        style?.Apply(label, static (l, v) => l.Style = v);
    }

    private static Button NewButton(Prop<string> text, Action? onClick, Prop<ButtonStyle>? style)
    {
        var label = UI.Button.TextContent();
        text.Apply(label, static (l, v) => l.Text = v);
        var button = NewButton(onClick, style);
        button.Content = label;
        return button;
    }

    private static Button NewButton(Func<string> text, Action? onClick, Prop<ButtonStyle>? style)
    {
        ArgumentNullException.ThrowIfNull(text);
        var label = UI.Button.TextContent();
        label.Bind(text, value => label.Text = value);
        var button = NewButton(onClick, style);
        button.Content = label;
        return button;
    }

    private static Button NewButton(Action? onClick, Prop<ButtonStyle>? style)
    {
        var button = new Button();
        style?.Apply(button, static (b, v) => b.Style = v);
        if (onClick is not null) button.Click += onClick;
        return button;
    }

    private static CheckBox NewCheckBox(Binding<bool> isChecked, Prop<string>? text, Action<bool>? onCheckedChanged, Prop<CheckBoxStyle>? style)
    {
        var box = new CheckBox();
        style?.Apply(box, static (b, v) => b.Style = v);
        if (text is { } t)
        {
            var label = new Label();
            t.Apply(label, static (l, v) => l.Text = v);
            box.Content = label;
        }
        // The box setting back what it reported changes nothing.
        if (isChecked.Apply(box, static (b, v) => b.IsChecked = v) is { } write) box.CheckedChanged += write;
        if (onCheckedChanged is not null) box.CheckedChanged += onCheckedChanged;
        return box;
    }

    private static RadioButton NewRadioButton<T>(Signal<T> selection, T value, Prop<string>? text, Action? onChecked)
    {
        ArgumentNullException.ThrowIfNull(selection);
        // The radio buttons bound to one signal are one set.
        var radio = new RadioButton { Group = selection };
        if (text is { } t)
        {
            var label = new Label();
            t.Apply(label, static (l, v) => l.Text = v);
            radio.Content = label;
        }
        radio.Bind(() => EqualityComparer<T>.Default.Equals(selection.Value, value), chosen => radio.IsChecked = chosen);
        // Choosing it sets the selection; the selection setting it back changes nothing.
        radio.CheckedChanged += chosen =>
        {
            if (chosen) selection.Value = value;
        };
        if (onChecked is not null)
        {
            radio.CheckedChanged += chosen =>
            {
                if (chosen) onChecked();
            };
        }
        return radio;
    }

    private static ComboBox NewComboBox<T>(Signal<T> selection, IReadOnlyList<T> items, Func<T, string>? itemText, Prop<string>? placeholder,
        Prop<bool>? invalid, Action<T>? onChanged)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(items);
        var combo = new ComboBox();
        placeholder?.Apply(combo, static (c, v) => c.Placeholder = v);
        invalid?.Apply(combo, static (c, v) => c.IsInvalid = v);
        var text = itemText ?? (static item => item?.ToString() ?? "");
        // The texts follow the items (when reading them tracks), and the choice is set with them, so it is never set
        // against texts it doesn't match.
        combo.Bind(() =>
        {
            var count = items.Count;
            var texts = new string[count];
            for (var i = 0; i < count; i++) texts[i] = text(items[i]);
            return texts;
        }, texts =>
        {
            combo.Items = texts;
            combo.SelectedIndex = IndexOf(items, selection.Peek(), texts.Length);
        });
        // The choice follows the selection on its own, making nothing: choosing allocates nothing. Read before the
        // items' binding has caught up with them, an item past the texts shown chooses none until it has.
        combo.Bind(() => selection.Value, selected => combo.SelectedIndex = IndexOf(items, selected, combo.Items.Count));
        // Choosing puts the item in the selection; the selection setting it back changes nothing.
        combo.SelectedIndexChanged += index =>
        {
            if (index < 0) return;
            var item = items[index];
            selection.Value = item;
            onChanged?.Invoke(item);
        };
        return combo;
    }

    private static SegmentedControl NewSegmentedControl<T>(Signal<T> selection, IReadOnlyList<T> items, Func<T, string>? itemText,
        Func<T, VectorIcon?>? itemIcon, Prop<bool>? iconsOnly, Action<T>? onChanged)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return NewSegmentedControl(() => selection.Value, chosen => selection.Value = chosen, items, itemText, itemIcon, iconsOnly, onChanged);
    }

    private static SegmentedControl NewSegmentedControl<T>(Binding<T> selection, IReadOnlyList<T> items, Func<T, string>? itemText,
        Func<T, VectorIcon?>? itemIcon, Prop<bool>? iconsOnly, Action<T>? onChanged)
    {
        var (read, write) = selection.ReadAndWrite();
        return NewSegmentedControl(read, write, items, itemText, itemIcon, iconsOnly, onChanged);
    }

    private static SegmentedControl NewSegmentedControl<T>(Func<T> read, Action<T> write, IReadOnlyList<T> items, Func<T, string>? itemText,
        Func<T, VectorIcon?>? itemIcon, Prop<bool>? iconsOnly, Action<T>? onChanged)
    {
        ArgumentNullException.ThrowIfNull(items);
        var control = new SegmentedControl();
        iconsOnly?.Apply(control, static (c, v) => c.IconsOnly = v);
        var text = itemText ?? (static item => item?.ToString() ?? "");
        // The texts and icons follow the items (when reading them tracks), and the choice is set with them, so it is
        // never set against texts it doesn't match.
        control.Bind(() =>
        {
            var count = items.Count;
            var texts = new string[count];
            var icons = itemIcon is null ? null : new VectorIcon?[count];
            for (var i = 0; i < count; i++)
            {
                var item = items[i];
                texts[i] = text(item);
                icons?[i] = itemIcon!(item);
            }
            return (texts, icons);
        }, shown =>
        {
            control.Items = shown.texts;
            if (shown.icons is not null) control.Icons = shown.icons;
            control.SelectedIndex = IndexOf(items, Reactive.Reactive.Untracked(read), shown.texts.Length);
        });
        // The choice follows the selection on its own, making nothing: the arrow keys move it without allocating. Read
        // before the items' binding has caught up with them, an item past the texts shown chooses none until it has.
        control.Bind(read, selected => control.SelectedIndex = IndexOf(items, selected, control.Items.Count));
        // Choosing puts the item in the selection; the selection setting it is not written back. An app that doesn't
        // take the choice (through its own steps) keeps its own, and the pill goes back to it, which changed nothing.
        var restoring = false;
        control.SelectedIndexChanged += index =>
        {
            if (index < 0 || restoring) return;
            var item = items[index];
            if (!EqualityComparer<T>.Default.Equals(item, Reactive.Reactive.Untracked(read)))
            {
                write(item);
                var held = Reactive.Reactive.Untracked(read);
                if (!EqualityComparer<T>.Default.Equals(item, held))
                {
                    restoring = true;
                    try
                    {
                        control.SelectedIndex = IndexOf(items, held, control.Items.Count);
                    }
                    finally
                    {
                        restoring = false;
                    }
                    return;
                }
            }
            onChanged?.Invoke(item);
        };
        return control;
    }

    private static SwatchPicker NewSwatchPicker<T>(Signal<T> selection, IReadOnlyList<T> items, Func<T, Theme, Color> itemColor,
        Func<T, string>? itemText, Prop<float>? swatchSize, Prop<float>? spacing, Action<T>? onChanged, Prop<Theme>? theme)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(itemColor);
        var picker = new SwatchPicker();
        swatchSize?.Apply(picker, static (p, v) => p.SwatchSize = v);
        spacing?.Apply(picker, static (p, v) => p.Spacing = v);
        var text = itemText ?? (static item => item?.ToString() ?? "");
        var inTheme = Builder.ThemeFor(theme);
        // The colors and names follow the items (when reading them tracks) and the theme, and the choice is set with
        // them, so it is never set against colors it doesn't match.
        picker.Bind(() =>
        {
            var count = items.Count;
            var colors = new Color[count];
            var names = new string[count];
            var shownIn = inTheme.Value;
            for (var i = 0; i < count; i++)
            {
                var item = items[i];
                colors[i] = itemColor(item, shownIn);
                names[i] = text(item);
            }
            return (colors, names);
        }, shown =>
        {
            picker.Colors = shown.colors;
            picker.Names = shown.names;
            picker.SelectedIndex = IndexOf(items, selection.Peek(), shown.colors.Length);
        });
        // The choice follows the selection on its own, making nothing: the arrow keys move it without allocating. Read
        // before the items' binding has caught up with them, an item past the colors shown chooses none until it has.
        picker.Bind(() => selection.Value, selected => picker.SelectedIndex = IndexOf(items, selected, picker.Colors.Count));
        // Choosing puts the item in the selection; the selection setting it back changes nothing.
        picker.SelectedIndexChanged += index =>
        {
            if (index < 0) return;
            var item = items[index];
            selection.Value = item;
            onChanged?.Invoke(item);
        };
        return picker;
    }

    /// <summary>Where <paramref name="item"/> is first among the first <paramref name="limit"/> of <paramref name="items"/>; -1 if it isn't.</summary>
    private static int IndexOf<T>(IReadOnlyList<T> items, T item, int limit)
    {
        var count = Math.Min(limit, items.Count);
        for (var i = 0; i < count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(items[i], item)) return i;
        }
        return -1;
    }

    private static ProgressBar NewProgressBar(Prop<double>? value, Prop<bool>? indeterminate, Func<double, string>? valueText)
    {
        var bar = new ProgressBar();
        if (valueText is not null) bar.ValueText = valueText;
        value?.Apply(bar, static (b, v) => b.Value = v);
        indeterminate?.Apply(bar, static (b, v) => b.IsIndeterminate = v);
        return bar;
    }

    private static ProgressRing NewProgressRing(Prop<double>? value, Prop<bool>? indeterminate, Prop<float>? diameter, Func<double, string>? valueText)
    {
        var ring = new ProgressRing();
        if (valueText is not null) ring.ValueText = valueText;
        value?.Apply(ring, static (r, v) => r.Value = v);
        indeterminate?.Apply(ring, static (r, v) => r.IsIndeterminate = v);
        diameter?.Apply(ring, static (r, v) => r.Diameter = v);
        return ring;
    }

    private static Slider NewSlider(
        Binding<double> value,
        Prop<double>? minimum,
        Prop<double>? maximum,
        Prop<double>? step,
        Func<double, string>? valueText,
        Action<double>? onValueChanged)
    {
        var slider = new Slider();
        if (valueText is not null) slider.ValueText = valueText;
        // The bounds and the step before the value, each time any of them changes: a value outside the default bounds
        // isn't clamped to them first, nor a value given with wider bounds to the bounds before. A value off the slider
        // goes back to a two-way binding as the one it holds; the slider setting back what it reported changes nothing.
        var write = value.Apply(slider,
            () => (minimum?.Read(), maximum?.Read(), step?.Read()),
            static (s, settings) =>
            {
                if (settings.Item1 is { } min) s.Minimum = min;
                if (settings.Item2 is { } max) s.Maximum = max;
                if (settings.Item3 is { } step) s.Step = step;
            },
            static (s, v) => s.Value = v,
            static s => s.Value);
        if (write is not null) slider.ValueChanged += write;
        if (onValueChanged is not null) slider.ValueChanged += onValueChanged;
        return slider;
    }

    private static ColorPicker NewColorPicker(Binding<Color> color, Prop<bool>? showsAlpha, Action<Color>? onColorChanged)
    {
        var picker = new ColorPicker();
        // Whether it picks opacity before the color: a translucent color given first would show as it is either way,
        // but the picker reports colors it picks by whether it shows the opacity.
        showsAlpha?.Apply(picker, static (p, v) => p.ShowsAlpha = v);
        if (color.Apply(picker, static (p, v) => p.Color = v) is { } write) picker.ColorChanged += write;
        if (onColorChanged is not null) picker.ColorChanged += onColorChanged;
        return picker;
    }

    private static FontPicker NewFontPicker(Binding<FontChoice> font, Prop<string>? previewText, Action<FontChoice>? onFontChanged)
    {
        var picker = new FontPicker();
        previewText?.Apply(picker, static (p, v) => p.PreviewText = v);
        if (font.Apply(picker, static (p, v) => p.Font = v) is { } write) picker.FontChanged += write;
        if (onFontChanged is not null) picker.FontChanged += onFontChanged;
        return picker;
    }

    private static FlowDocumentReader NewFlowDocumentReader(
        Prop<FlowDocumentLayout?> layout,
        Prop<ReadingMode>? mode,
        Prop<PageSpread>? spread,
        Prop<PageProgression>? pageProgression,
        Binding<int>? position,
        Prop<Thickness>? pageMargins,
        Prop<float>? maxColumnWidth,
        Prop<IReadOnlyList<Brush>>? palette,
        Func<ImageSource, Size, Bitmap?>? images,
        Prop<IReadOnlyList<TextHighlight>>? highlights,
        Prop<IReadOnlyList<TextLink>>? links,
        Action<int>? onTurnPast,
        Action<TextRange>? onSelectionChanged,
        Action<int>? onTextClicked,
        Action<TextLink>? onLinkActivated)
    {
        var reader = new FlowDocumentReader();
        mode?.Apply(reader, static (r, v) => r.Mode = v);
        spread?.Apply(reader, static (r, v) => r.Spread = v);
        pageProgression?.Apply(reader, static (r, v) => r.PageProgression = v);
        pageMargins?.Apply(reader, static (r, v) => r.PageMargins = v);
        maxColumnWidth?.Apply(reader, static (r, v) => r.MaxColumnWidth = v);
        palette?.Apply(reader, static (r, v) => r.Palette = v);
        if (images is not null) reader.Images = images;
        highlights?.Apply(reader, static (r, v) => r.Highlights = v);
        links?.Apply(reader, static (r, v) => r.Links = v);
        // The position before the layout, so that a document opens where it is to, not at the start first.
        if (position is { } where && where.Apply(reader, static (r, v) => r.Position = v) is { } write) reader.PositionChanged += write;
        layout.Apply(reader, static (r, v) => r.Layout = v);
        if (onTurnPast is not null) reader.TurnedPast += onTurnPast;
        if (onSelectionChanged is not null) reader.SelectionChanged += onSelectionChanged;
        if (onTextClicked is not null) reader.TextClicked += onTextClicked;
        if (onLinkActivated is not null) reader.LinkActivated += onLinkActivated;
        return reader;
    }

    private static TextBox NewTextBox(
        Binding<string> text,
        string placeholder,
        bool multiline,
        bool password,
        TextInputKind inputKind,
        Prop<bool>? readOnly,
        Prop<bool>? invalid,
        TextWrapping? wrapping,
        Prop<TextBoxStyle>? style,
        FontDescription? font,
        Prop<float>? fontSize,
        bool selectAllOnFocus,
        bool? checksSpelling,
        string? spellingLanguage,
        Action<string>? onTextChanged,
        Action? onSubmit,
        Action? onCancel)
    {
        // What the text may be depends on these: set them first.
        var box = new TextBox
        {
            IsMultiline = multiline,
            IsPassword = password,
            InputKind = inputKind,
            Placeholder = placeholder,
            SelectsAllOnFocus = selectAllOnFocus,
        };
        if (font is not null) box.Font = font;
        if (checksSpelling is { } checks) box.ChecksSpelling = checks;
        if (spellingLanguage is not null) box.SpellingLanguage = spellingLanguage;
        fontSize?.Apply(box, static (b, v) => b.FontSize = v);
        readOnly?.Apply(box, static (b, v) => b.IsReadOnly = v);
        invalid?.Apply(box, static (b, v) => b.IsInvalid = v);
        if (wrapping is { } wrap) box.Wrapping = wrap;
        style?.Apply(box, static (b, v) => b.Style = v);
        // The box setting back what it reported changes nothing, so the caret and the undo history stay.
        if (text.Apply(box, static (b, v) => b.Text = v) is { } write) box.TextChanged += write;
        if (onTextChanged is not null) box.TextChanged += onTextChanged;
        if (onSubmit is not null) box.Submitted += onSubmit;
        if (onCancel is not null) box.Canceled += onCancel;
        return box;
    }

    private static SearchBox NewSearchBox(
        Binding<string> text,
        string? placeholder,
        Prop<float>? fontSize,
        bool selectAllOnFocus,
        Action<string>? onTextChanged,
        Action? onSubmit)
    {
        var box = new SearchBox { SelectsAllOnFocus = selectAllOnFocus };
        if (placeholder is not null) box.Placeholder = placeholder;
        fontSize?.Apply(box, static (b, v) => b.FontSize = v);
        // The box setting back what it reported changes nothing, so the caret and the undo history stay.
        if (text.Apply(box, static (b, v) => b.Text = v) is { } write) box.TextChanged += write;
        if (onTextChanged is not null) box.TextChanged += onTextChanged;
        if (onSubmit is not null) box.Submitted += onSubmit;
        return box;
    }

    private static NumberBox NewNumberBox(
        Binding<double> value, Prop<double>? minimum, Prop<double>? maximum, Prop<double>? step, Prop<int>? decimals, Prop<bool>? readOnly,
        Prop<bool>? invalid, bool selectAllOnFocus, Action<double>? onValueChanged)
    {
        var box = new NumberBox { SelectsAllOnFocus = selectAllOnFocus };
        // What the value may be depends on these: set them first.
        decimals?.Apply(box, static (b, v) => b.Decimals = v);
        minimum?.Apply(box, static (b, v) => b.Minimum = v);
        maximum?.Apply(box, static (b, v) => b.Maximum = v);
        step?.Apply(box, static (b, v) => b.Step = v);
        readOnly?.Apply(box, static (b, v) => b.IsReadOnly = v);
        invalid?.Apply(box, static (b, v) => b.IsInvalid = v);
        if (value.Apply(box, static (b, v) => b.Value = v) is { } write) box.ValueChanged += write;
        if (onValueChanged is not null) box.ValueChanged += onValueChanged;
        return box;
    }

    private static Calendar NewCalendar(
        Binding<DateOnly?> selectedDate, Prop<DateOnly?>? minimum, Prop<DateOnly?>? maximum, DayOfWeek? firstDayOfWeek,
        Action<DateOnly?>? onSelectedDateChanged, Action<DateOnly>? onDateChosen)
    {
        var calendar = new Calendar();
        if (firstDayOfWeek is { } first) calendar.FirstDayOfWeek = first;
        minimum?.Apply(calendar, static (c, v) => c.Minimum = v);
        maximum?.Apply(calendar, static (c, v) => c.Maximum = v);
        if (selectedDate.Apply(calendar, static (c, v) => c.SelectedDate = v) is { } write) calendar.SelectedDateChanged += write;
        if (onSelectedDateChanged is not null) calendar.SelectedDateChanged += onSelectedDateChanged;
        if (onDateChosen is not null) calendar.DateChosen += onDateChosen;
        return calendar;
    }

    private static DatePicker NewDatePicker(
        Binding<DateOnly?> selectedDate, Prop<DateOnly?>? minimum, Prop<DateOnly?>? maximum, DayOfWeek? firstDayOfWeek, string? placeholder,
        Prop<bool>? invalid, Action<DateOnly?>? onSelectedDateChanged)
    {
        var picker = new DatePicker { FirstDayOfWeek = firstDayOfWeek, Placeholder = placeholder };
        minimum?.Apply(picker, static (p, v) => p.Minimum = v);
        maximum?.Apply(picker, static (p, v) => p.Maximum = v);
        invalid?.Apply(picker, static (p, v) => p.IsInvalid = v);
        if (selectedDate.Apply(picker, static (p, v) => p.SelectedDate = v) is { } write) picker.SelectedDateChanged += write;
        if (onSelectedDateChanged is not null) picker.SelectedDateChanged += onSelectedDateChanged;
        return picker;
    }

    private static TimePicker NewTimePicker(
        Binding<TimeOnly?> selectedTime, bool showsSeconds, int minuteIncrement, Prop<bool>? invalid, Action<TimeOnly?>? onSelectedTimeChanged)
    {
        var picker = new TimePicker { ShowsSeconds = showsSeconds, MinuteIncrement = minuteIncrement };
        invalid?.Apply(picker, static (p, v) => p.IsInvalid = v);
        if (selectedTime.Apply(picker, static (p, v) => p.SelectedTime = v) is { } write) picker.SelectedTimeChanged += write;
        if (onSelectedTimeChanged is not null) picker.SelectedTimeChanged += onSelectedTimeChanged;
        return picker;
    }

    private static ToggleButton NewToggleButton(Binding<bool> isChecked, Prop<string>? text, Action<bool>? onCheckedChanged, Prop<ButtonStyle>? style)
    {
        var button = new ToggleButton();
        style?.Apply(button, static (b, v) => b.Style = v);
        if (text is { } t)
        {
            var label = UI.Button.TextContent();
            t.Apply(label, static (l, v) => l.Text = v);
            button.Content = label;
        }
        // The button setting back what it reported changes nothing.
        if (isChecked.Apply(button, static (b, v) => b.IsChecked = v) is { } write) button.CheckedChanged += write;
        if (onCheckedChanged is not null) button.CheckedChanged += onCheckedChanged;
        return button;
    }
}
