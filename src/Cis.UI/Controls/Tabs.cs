using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A row of tabs (<see cref="TabItem"/>), one of them chosen, along the top of what they choose between: a window's
/// documents, a drawer's panes. Under a <see cref="TabView"/> each tab has a page that shows while it is chosen; alone,
/// the app shows what the chosen tab stands for beside the bar.
/// </summary>
/// <remarks>
/// <para>
/// It is one stop for Tab; its tabs aren't focusable. With focus, Left and Right go to the tab before or after the
/// chosen one (past tabs hidden or disabled), Home and End to the first and last: going to a tab chooses it and brings
/// it into view. A press on a tab chooses it at once. Delete or Backspace closes the chosen tab if it can be closed, as
/// its close button does (and a middle click on a tab): a chosen tab closing hands the choice to the tab after it, or
/// before it at the end, first.
/// </para>
/// <para>
/// Too narrow for its tabs, they shrink, their words ending in an ellipsis, down to their least width
/// (<see cref="TabItem.LeastWidth"/>), and past that the bar scrolls across, keeping the chosen one in view.
/// </para>
/// <para>
/// It reads as a tab group (give it an <see cref="Element.AccessibilityLabel"/>) of tabs, the chosen one selected,
/// each pressed by assistive technology to choose it; a closable tab's close button is in it.
/// </para>
/// </remarks>
public class TabBar : Element
{
    private readonly ScrollView _scroll;
    private readonly ItemsPanel _items;
    private bool _showsSelection = true;
    private bool _showsRule = true;

    public TabBar()
    {
        _items = new ItemsPanel { Spacing = 2, AlignItems = Alignment.Stretch };
        _scroll = new Strip(_items) { HorizontalScroll = true, VerticalScroll = false, ContentShrinks = true };
        AddChild(_scroll);
        Focusable = true;
    }

    /// <summary>The tabs, in a row, and whatever else the app puts among them.</summary>
    public Panel Items => _items;

    /// <summary>The chosen tab: the first selected one, or null.</summary>
    public TabItem? SelectedItem
    {
        get
        {
            foreach (var child in _items.Children)
            {
                if (child is TabItem { IsSelected: true } item) return item;
            }
            return null;
        }
    }

    /// <summary>
    /// Whether the chosen tab shows as chosen (to assistive technology too): false while what the tabs choose between
    /// isn't shown, as a drawer closed to its tabs, where a press on a tab opens it. True by default.
    /// </summary>
    public bool ShowsSelection
    {
        get => _showsSelection;
        set
        {
            if (_showsSelection == value) return;
            _showsSelection = value;
            foreach (var child in _items.Children)
            {
                if (child is TabItem item) item.OnShownSelectionChanged();
            }
        }
    }

    /// <summary>
    /// Whether a line runs under the tabs, across the whole bar, for the chosen one's underline to sit on: false for a
    /// bar along an edge that has a line of its own (a drawer's header), which the underline sits on instead. True by
    /// default.
    /// </summary>
    public bool ShowsRule
    {
        get => _showsRule;
        set
        {
            if (_showsRule == value) return;
            _showsRule = value;
            InvalidateVisual();
        }
    }

    /// <summary>Raised when a tab joins or leaves the bar, or is chosen or not: a <see cref="TabView"/> shows the chosen one's page.</summary>
    internal event Action? TabsChanged;

    internal void OnTabsChanged() => TabsChanged?.Invoke();

    /// <summary>The <see cref="TabView"/> it is in was named anew: it reads out that name.</summary>
    internal void OnViewLabelChanged()
    {
        if (AccessibilityLabel is null) NotifyAccessibilityChanged(AccessibilityChanges.Label);
    }

    /// <summary>Whether a tab can be gone to: shown and enabled.</summary>
    private static bool CanGoTo(TabItem item) => item.IsVisible && item.IsEffectivelyEnabled;

    /// <summary>
    /// Closes <paramref name="item"/> as its close button does: chosen, it first hands the choice to the tab after it
    /// (before it, at the end), then asks the app to close it (<see cref="TabItem.CloseRequested"/>).
    /// </summary>
    internal void Close(TabItem item)
    {
        if (item.IsSelected && Neighbor(item) is { } next) next.Choose();
        item.RaiseCloseRequested();
    }

    private TabItem? Neighbor(TabItem item)
    {
        var children = _items.Children;
        var index = _items.IndexOfChild(item);
        for (var i = index + 1; i < children.Length; i++)
        {
            if (children[i] is TabItem after && CanGoTo(after)) return after;
        }
        for (var i = index - 1; i >= 0; i--)
        {
            if (children[i] is TabItem before && CanGoTo(before)) return before;
        }
        return null;
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        var children = _items.Children;
        var current = SelectedItem is { } selected ? _items.IndexOfChild(selected) : -1;
        TabItem? target = null;
        switch (e.Key)
        {
            case Key.ArrowRight:
                for (var i = current + 1; i < children.Length && target is null; i++)
                {
                    if (children[i] is TabItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.ArrowLeft:
                for (var i = (current < 0 ? children.Length : current) - 1; i >= 0 && target is null; i--)
                {
                    if (children[i] is TabItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.Home:
                for (var i = 0; i < children.Length && target is null; i++)
                {
                    if (children[i] is TabItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.End:
                for (var i = children.Length - 1; i >= 0 && target is null; i--)
                {
                    if (children[i] is TabItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.Delete or Key.Backspace:
                e.Handled = true;
                if (SelectedItem is { IsClosable: true } closing && CanGoTo(closing)) Close(closing);
                return;
            default:
                return;
        }
        e.Handled = true;
        if (target is null) return;
        target.BringIntoView();
        target.Choose();
    }

    // The chosen tab draws the focus ring.
    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        SelectedItem?.InvalidateVisual();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        SelectedItem?.InvalidateVisual();
    }

    protected override Thickness DefaultPadding => new(6, 4, 6, 0);

    /// <summary>A line under the tabs, across the whole bar, that the chosen one's underline sits on (while <see cref="ShowsRule"/>).</summary>
    protected override void OnRender(DrawingContext context)
    {
        if (!_showsRule) return;
        context.FillRectangle(new Rect(0, Bounds.Height - 1, Bounds.Width, 1), Theme.Border);
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.TabGroup;

    /// <summary>The chosen tab, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => SelectedItem;

    /// <summary>In a <see cref="TabView"/>, the view's name.</summary>
    protected internal override string? DefaultAccessibilityLabel => Parent is TabView view ? view.AccessibilityLabel : null;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Selected", SelectedItem is { } item ? ElementDetails.Quote(item.Text) : "none");
        details.Add("Shows selection", ElementDetails.Bool(_showsSelection));
        details.Add("Shows rule", ElementDetails.Bool(_showsRule));
    }

    /// <summary>
    /// The row of tabs: tells the bar of tabs joining and leaving, which belong to it while there. It finds the bar
    /// through the strip it is in rather than holding on to it, so that a reference to <see cref="Items"/> kept after
    /// the bar is disposed keeps nothing else alive.
    /// </summary>
    private sealed class ItemsPanel : Flex
    {
        // The strip's viewport holds it, in the strip, in the bar: the nearest bar it is in.
        private TabBar? Bar
        {
            get
            {
                for (var e = Parent; e is not null; e = e.Parent)
                {
                    if (e is TabBar bar) return bar;
                }
                return null;
            }
        }

        protected override void OnChildAdded(int index, Element child)
        {
            base.OnChildAdded(index, child);
            if (child is not TabItem item || Bar is not { } bar) return;
            if (item.Page is not null && bar.Parent is not UI.TabView) throw new InvalidOperationException(TabItem.PageOutsideView);
            item.Bar = bar;
            SetShrink(item, 1);
            item.OnShownSelectionChanged();
            bar.OnTabsChanged();
        }

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            if (child is not TabItem item) return;
            item.Bar = null;
            item.OnShownSelectionChanged();
            Bar?.OnTabsChanged();
        }
    }

    /// <summary>What scrolls the row across: not a node of its own, so the tabs read as the group's.</summary>
    private sealed class Strip(Element content) : ScrollView(content)
    {
        protected internal override AccessibilityRole? DefaultAccessibilityRole => null;
    }
}

/// <summary>
/// A tab in a <see cref="TabBar"/>: an icon, its words and a count, with a button that closes it while it can be
/// (<see cref="IsClosable"/>), shown on the chosen tab and the one under the pointer. Pressing it chooses it
/// (<see cref="Chosen"/>); the app marks the one chosen <see cref="IsSelected"/>. The chosen one's words are in the
/// foreground and underlined in the accent color, the others' in the secondary color.
/// </summary>
public sealed class TabItem : Element
{
    /// <summary>The least width a tab shrinks to in a bar too narrow for its tabs, before the bar scrolls.</summary>
    public const float LeastWidth = 72;

    private readonly Icon _icon = new() { IsVisible = false, VerticalAlignment = Alignment.Center };
    private readonly TabText _text;
    private readonly CountText _count = new() { IsVisible = false, VerticalAlignment = Alignment.Center, IsAccessibilityHidden = true };
    private readonly CloseTabButton _close;
    private readonly Flex _row = new() { Spacing = 6, AlignItems = Alignment.Center };
    private bool _isSelected;
    private bool _isClosable;
    private int? _countValue;
    private TabPage? _page;

    public TabItem()
    {
        _text = new TabText(this) { MaxLines = 1, VerticalAlignment = Alignment.Center, IsAccessibilityHidden = true };
        _close = new CloseTabButton(this);
        _row.Add(_icon);
        _row.Add(_text);
        _row.SetShrink(_text, 1);
        _row.Add(_count);
        _row.Add(_close);
        AddChild(_row);
        MinWidth = LeastWidth;
        PointerEnter += ShowClose;
        PointerLeave += ShowClose;
    }

    /// <summary>The tab's words: shown, and read out.</summary>
    public string Text
    {
        get => _text.Text;
        set
        {
            if (_text.Text == value) return;
            _text.Text = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
            _close.OnLabelChanged();
        }
    }

    /// <summary>An icon before the words; null (the default) for none.</summary>
    public VectorIcon? Icon
    {
        get => _icon.Source;
        set
        {
            _icon.Source = value;
            _icon.IsVisible = value is not null;
        }
    }

    /// <summary>A count after the words (lines unread, problems), in the secondary color; null (the default) for none.</summary>
    public int? Count
    {
        get => _countValue;
        set
        {
            if (_countValue == value) return;
            _countValue = value;
            _count.Text = value is { } count ? count.ToString(CultureInfo.CurrentCulture) : "";
            _count.IsVisible = value is not null;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>Whether it is the tab chosen.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnShownSelectionChanged();
            ShowClose();
            Bar?.OnTabsChanged();
        }
    }

    /// <summary>Whether it can be closed: its close button shows (on the chosen tab and the one under the pointer), and Delete closes it.</summary>
    public bool IsClosable
    {
        get => _isClosable;
        set
        {
            if (_isClosable == value) return;
            _isClosable = value;
            ShowClose();
        }
    }

    /// <summary>The button that closes it.</summary>
    public Button CloseButton => _close;

    /// <summary>Raised when the user chooses it: a press, the bar's arrow keys, assistive technology.</summary>
    public event Action? Chosen;

    /// <summary>
    /// Raised when the user closes it (its close button, Delete, a middle click): the app takes it out. Chosen, the choice
    /// has gone to its neighbor by then.
    /// </summary>
    public event Action? CloseRequested;

    internal const string PageOutsideView =
        "A tab with a page belongs in a TabView; in a TabBar alone, show what the chosen tab stands for beside the bar.";

    /// <summary>The bar it is in, while it is in one.</summary>
    internal TabBar? Bar { get; set; }

    /// <summary>What builds its page in a <see cref="TabView"/>, the first time it is chosen; set by the <c>TabItem</c> function.</summary>
    internal Content? Page { get; private set; }

    // The theme its page is built in, and the window it is built for: the block's that made the tab.
    private IReadOnlySignal<Theme>? _pageTheme;
    private Window? _pageWindow;
    private ContextValues? _pageValues;

    /// <summary>Gives it a page, built by <paramref name="content"/> in <paramref name="theme"/> for <paramref name="window"/> the first time it is chosen in a <see cref="TabView"/>, with <paramref name="values"/> provided.</summary>
    internal void SetPage(Content content, IReadOnlySignal<Theme> theme, Window? window, ContextValues? values)
    {
        if (Bar is { } bar && bar.Parent is not TabView) throw new InvalidOperationException(PageOutsideView);
        Page = content;
        _pageTheme = theme;
        _pageWindow = window;
        _pageValues = values;
        // Placed before it was given its page, chosen: the view shows it now.
        Bar?.OnTabsChanged();
    }

    internal void Choose() => Chosen?.Invoke();

    internal void RaiseCloseRequested() => CloseRequested?.Invoke();

    /// <summary>
    /// Its page, built the first time it is asked for (owned by the tab, so it goes with it): null without one.
    /// </summary>
    internal TabPage? EnsurePage()
    {
        if (_page is null && Page is { } content && _pageTheme is { } theme && !IsDisposed) BuildPage(content, theme);
        return _page;
    }

    // Apart from EnsurePage, so that asking for a page built already doesn't make the lambdas' closure.
    private void BuildPage(Content content, IReadOnlySignal<Theme> theme) =>
        // Made and built under the tab as owner, and untracked: a binding or an effect may be what chose it.
        Reactive.Reactive.Untracked(() => Run(() =>
        {
            var page = new TabPage(this);
            _page = page;
            Builder.Fill(new Region(new PanelHost(page), theme, _pageWindow ?? Window, _pageValues), content);
        }));

    /// <summary>Whether it shows as chosen: chosen, in a bar that shows which.</summary>
    private bool ShowsSelected => _isSelected && Bar is not { ShowsSelection: false };

    internal void OnShownSelectionChanged()
    {
        IsAccessibilitySelected = ShowsSelected;
        InvalidateVisualTree();
    }

    private void ShowClose() => _close.IsVisible = _isClosable && (_isSelected || IsPointerOver);

    protected override Thickness DefaultPadding => new(10, 6, 6, 8);

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius, Theme.ControlCornerRadius, 0, 0);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (IsPointerOver && IsEffectivelyEnabled && !ShowsSelected) context.FillRectangle(bounds, theme.Foreground.WithAlpha(0.05f), CornerRadius);
        if (ShowsSelected) context.FillRectangle(new Rect(4, Bounds.Height - 2, Math.Max(0, Bounds.Width - 8), 2), theme.Accent, new CornerRadius(1));
        // Inside the tab: the bar scrolls, and cuts what runs past it.
        if (_isSelected && Bar is { IsFocusVisible: true }) context.DrawFocusRingWithin(theme, bounds.Deflate(new Thickness(1)), CornerRadius);
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A press chooses it at once, as tabs do; a middle click closes it, as a browser's tabs do.</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled) return;
        if (e.ChangedButton == PointerButtons.Primary)
        {
            e.Handled = true;
            Choose();
            BringIntoView();
        }
        else if (e.ChangedButton == PointerButtons.Middle && _isClosable && Bar is { } bar)
        {
            e.Handled = true;
            bar.Close(this);
        }
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Tab;

    /// <summary>Its words, and its count after them.</summary>
    protected internal override string? DefaultAccessibilityLabel => _countValue is { } count ? $"{_text.Text}, {count}" : _text.Text;

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        Choose();
        return true;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Text", ElementDetails.Quote(_text.Text));
        if (_countValue is { } count) details.Add("Count", ElementDetails.Number(count));
        details.Add("Selected", ElementDetails.Bool(_isSelected));
        details.Add("Closable", ElementDetails.Bool(_isClosable));
    }

    /// <summary>The words: in the foreground while it shows as chosen, the secondary color otherwise.</summary>
    private sealed class TabText(TabItem tab) : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? (tab.ShowsSelected ? null : Theme.SecondaryForeground);
    }

    /// <summary>The count: in the secondary color, a little smaller.</summary>
    private sealed class CountText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;

        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;
    }

    /// <summary>
    /// The button that closes the tab: small and borderless, read as "Close" and the tab's words, not a stop for Tab
    /// and leaving focus where it is when pressed, as a search box's clear button.
    /// </summary>
    private sealed class CloseTabButton : Button
    {
        private readonly TabItem _tab;

        public CloseTabButton(TabItem tab)
            : base(new Icon { Source = Icons.Close, Size = 12 })
        {
            _tab = tab;
            Style = ButtonStyle.Borderless;
            IsVisible = false;
            FocusOnPress = false;
            VerticalAlignment = Alignment.Center;
        }

        public void OnLabelChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);

        protected override void OnClick()
        {
            if (_tab.Bar is { } bar) bar.Close(_tab);
            base.OnClick();
        }

        protected override Thickness DefaultPadding => new(2);

        protected internal override bool IsTabStop => false;

        protected internal override string? DefaultAccessibilityLabel => $"Close {_tab._text.Text}";
    }
}

/// <summary>A tab's page in a <see cref="TabView"/>: what its block built, stretched over the room the view gives it.</summary>
internal sealed class TabPage(TabItem tab) : Panel
{
    public TabItem Tab => tab;
}

/// <summary>
/// Tabs (<see cref="TabItem"/>) over pages, the chosen tab's page showing under its <see cref="TabBar"/>: a settings
/// window's panes, an editor's documents. A tab's page is built the first time it is chosen and kept while another
/// shows, so it is as it was left when chosen again (its scroll, what was typed); it goes with its tab.
/// </summary>
/// <remarks>The bar reads as a tab group and is where the keyboard is among the tabs (see <see cref="TabBar"/>); the page shown reads after it.</remarks>
public class TabView : Element
{
    private readonly TabBar _bar = new();
    private readonly Pages _pages = new();
    private Element? _shown;

    public TabView()
    {
        AddChild(_bar);
        AddChild(_pages);
        _bar.TabsChanged += ShowChosen;
    }

    /// <summary>The bar of tabs.</summary>
    public TabBar Bar => _bar;

    // The bar reads out the view's label.
    private protected override void OnAccessibilityLabelChanged() => _bar.OnViewLabelChanged();

    /// <summary>The page shown: the chosen tab's, or null.</summary>
    public Element? ShownPage => _shown;

    /// <summary>Shows the chosen tab's page, building it the first time; the pages of tabs gone leave.</summary>
    private void ShowChosen()
    {
        if (IsDisposed) return;
        // Pages of tabs no longer in the bar go (a tab put back brings its page with it).
        for (var i = _pages.ChildCount - 1; i >= 0; i--)
        {
            if (_pages.GetChild(i) is TabPage page && !ReferenceEquals(page.Tab.Bar, _bar)) _pages.Remove(page);
        }
        // A page the app disposed stays gone: the tab shows none.
        var next = _bar.SelectedItem?.EnsurePage() is { IsDisposed: false } chosen ? chosen : null;
        if (next is { Parent: null }) _pages.Add(next);
        for (var i = 0; i < _pages.ChildCount; i++)
        {
            var built = _pages.GetChild(i);
            built.IsVisible = ReferenceEquals(built, next);
        }
        _shown = next;
    }

    protected override Size MeasureOverride(Size available)
    {
        _bar.Measure(new Size(available.Width, float.PositiveInfinity));
        var bar = _bar.DesiredSize;
        _pages.Measure(new Size(available.Width, MathF.Max(0, available.Height - bar.Height)));
        var pages = _pages.DesiredSize;
        return new Size(MathF.Max(bar.Width, pages.Width), bar.Height + pages.Height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var height = MathF.Min(_bar.DesiredSize.Height, content.Height);
        _bar.Arrange(new Rect(content.X, content.Y, content.Width, height));
        _pages.Arrange(new Rect(content.X, content.Y + height, content.Width, MathF.Max(0, content.Height - height)));
    }

    internal override void AddDetails(ElementDetails details) =>
        details.Add("Shown", _bar.SelectedItem is { } item ? ElementDetails.Quote(item.Text) : "none");

    /// <summary>The pages built, one shown, each over all of the room.</summary>
    private sealed class Pages : Panel;
}
