using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// A sidebar's list of places to go, as a mail app's mailboxes or a settings window's sections are: rows
/// (<see cref="NavigationItem"/>) of an icon, a name and a count at the end, under headings
/// (<see cref="NavigationHeader"/>), one of them the place shown.
/// </summary>
/// <remarks>
/// <para>
/// It is one stop for Tab; its items aren't focusable. With focus, the Up and Down arrows go to the item before or
/// after the one shown (past headings, and items hidden or disabled), and Home and End to the first and last: going
/// to an item chooses it, as in the platforms' sidebars, and brings it into view. A press on an item chooses it at
/// once. The item shown is filled with the theme's selection while the list has focus (and its focus ring shows on
/// it from the keyboard), and with the inactive selection otherwise.
/// </para>
/// <para>
/// It reads as a list (give it an <see cref="Element.AccessibilityLabel"/>) of items, the one shown selected, each
/// pressed from assistive technology to choose it; the headings read as text among them.
/// </para>
/// </remarks>
public sealed class NavigationList : StackPanel
{
    private int _items;

    public NavigationList()
    {
        Focusable = true;
        Spacing = 1;
    }

    /// <summary>The item shown: the first selected one, or null.</summary>
    public NavigationItem? SelectedItem
    {
        get
        {
            foreach (var child in Children)
            {
                if (child is NavigationItem { IsSelected: true } item) return item;
            }
            return null;
        }
    }

    protected override void OnChildAdded(int index, Element child)
    {
        base.OnChildAdded(index, child);
        if (child is NavigationItem) Reindex();
    }

    protected override void OnChildRemoved(int index, Element child)
    {
        base.OnChildRemoved(index, child);
        if (child is NavigationItem item)
        {
            item.ListItemIndex = null;
            Reindex();
        }
    }

    /// <summary>Numbers the items in order, as a list's items are: an item at another index is another node to assistive technology.</summary>
    private void Reindex()
    {
        var count = 0;
        foreach (var child in Children)
        {
            if (child is not NavigationItem item) continue;
            if (item.ListItemIndex is Signal<int> index)
            {
                if (index.Peek() != count)
                {
                    if (item.IsVisible) Window?.OnAccessibilityItemChanged(item);
                    index.Value = count;
                }
            }
            else
            {
                item.ListItemIndex = new Signal<int>(count);
                // From a plain element to an item of the list.
                Window?.OnAccessibilityExposureChanged(item);
            }
            count++;
        }
        _items = count;
    }

    /// <summary>Whether an item can be gone to: shown and enabled.</summary>
    private static bool CanGoTo(NavigationItem item) => item.IsVisible && item.IsEffectivelyEnabled;

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        var children = Children;
        var current = SelectedItem is { } selected ? IndexOfChild(selected) : -1;
        NavigationItem? target = null;
        switch (e.Key)
        {
            case Key.ArrowDown:
                for (var i = current + 1; i < children.Length && target is null; i++)
                {
                    if (children[i] is NavigationItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.ArrowUp:
                for (var i = (current < 0 ? children.Length : current) - 1; i >= 0 && target is null; i--)
                {
                    if (children[i] is NavigationItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.Home:
                for (var i = 0; i < children.Length && target is null; i++)
                {
                    if (children[i] is NavigationItem item && CanGoTo(item)) target = item;
                }
                break;
            case Key.End:
                for (var i = children.Length - 1; i >= 0 && target is null; i--)
                {
                    if (children[i] is NavigationItem item && CanGoTo(item)) target = item;
                }
                break;
            default:
                return;
        }
        e.Handled = true;
        if (target is null) return;
        target.BringIntoView();
        target.Choose();
    }

    // The item shown draws its selection by whether the list has focus.
    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        RedrawItems();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        RedrawItems();
    }

    private void RedrawItems()
    {
        foreach (var child in Children)
        {
            if (child is NavigationItem { IsSelected: true }) child.InvalidateVisual();
        }
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.List;

    protected internal override int AccessibilityItemCount => _items;

    /// <summary>The item shown, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => SelectedItem;

    internal override void AddDetails(ElementDetails details)
    {
        base.AddDetails(details);
        details.Add("Items", ElementDetails.Number(_items));
    }
}

/// <summary>
/// A place in a <see cref="NavigationList"/>: an icon in the secondary color, the text's own once chosen (or what
/// <see cref="Leading"/> holds instead: a colored tile), its name, and a count at the end. Pressing it chooses it (<see cref="Chosen"/>); the app
/// shows the place and marks it <see cref="IsSelected"/>.
/// </summary>
public sealed class NavigationItem : Element
{
    private readonly Icon _icon = new() { VerticalAlignment = Alignment.Center };
    private readonly IconBox _iconBox = new() { IsVisible = false, VerticalAlignment = Alignment.Center };
    private readonly LeadingSlot _leading = new() { IsVisible = false, AlignItems = Alignment.Center, VerticalAlignment = Alignment.Center };
    private readonly Label _text = new() { MaxLines = 1, VerticalAlignment = Alignment.Center };
    private readonly CountText _count = new() { IsVisible = false, VerticalAlignment = Alignment.Center, IsAccessibilityHidden = true };
    private readonly Flex _row = new() { Spacing = 8, AlignItems = Alignment.Center };
    private bool _isSelected;
    private int? _countValue;

    public NavigationItem()
    {
        _iconBox.Add(_icon);
        _row.Add(_iconBox);
        _row.Add(_leading);
        _row.Add(_text);
        _row.SetShrink(_text, 1);
        _row.SetGrow(_text, 1);
        _row.Add(_count);
        AddChild(_row);
    }

    /// <summary>The place's name: shown, and read out.</summary>
    public string Text
    {
        get => _text.Text;
        set
        {
            if (_text.Text == value) return;
            _text.Text = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>The icon before the name, in the accent color; null (the default) for none.</summary>
    public VectorIcon? Icon
    {
        get => _icon.Source;
        set
        {
            _icon.Source = value;
            _iconBox.IsVisible = value is not null;
        }
    }

    /// <summary>
    /// What shows before the name in place of an icon (a colored tile, a disc in the list's color): it shows while it
    /// has children.
    /// </summary>
    public Panel Leading => _leading;

    /// <summary>The count at the end (unread messages, items left), in the secondary color; null (the default) for none.</summary>
    public int? Count
    {
        get => _countValue;
        set
        {
            if (_countValue == value) return;
            _countValue = value;
            _count.Text = value is { } count ? count.ToString(System.Globalization.CultureInfo.CurrentCulture) : "";
            _count.IsVisible = value is not null;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>Whether it is the place shown.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            IsAccessibilitySelected = value;
            // Its icon's color follows, and its text's where the theme has a selection foreground.
            InvalidateVisualTree();
        }
    }

    /// <summary>The theme's <see cref="Theme.SelectionForeground"/> over its fill while it is the place shown, where the theme has one.</summary>
    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (_isSelected && Theme.SelectionForeground is { } selected ? selected : null);

    /// <summary>The selection foreground for its count too, which the secondary color wouldn't read in over the fill.</summary>
    internal override Brush? SecondaryContentForeground => _isSelected && Theme.SelectionForeground is { } selected ? selected : null;

    /// <summary>Raised when the user chooses it: a press, the list's arrow keys, assistive technology.</summary>
    public event Action? Chosen;

    internal void Choose() => Chosen?.Invoke();

    private NavigationList? List => Parent as NavigationList;

    /// <summary>Whether it draws as shown in a list that has focus.</summary>
    private bool IsActive => _isSelected && List is { IsFocused: true };

    protected override Thickness DefaultPadding => new(8, 5);

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = CornerRadius;
        if (_isSelected)
        {
            // A tint rather than the accent, so the item reads as the place shown; the list's focus ring says where the keys go.
            context.FillRectangle(bounds, IsActive ? theme.SelectedFill.MultiplyAlpha(1.25f) : theme.SelectedFill, radius);
            if (List is { IsFocusVisible: true }) context.DrawFocusRingWithin(theme, bounds, radius, onSelection: true);
        }
        else if (IsPointerOver && IsEffectivelyEnabled)
        {
            context.FillRectangle(bounds, theme.Foreground.WithAlpha(0.05f), radius);
        }
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A press chooses it at once, as a sidebar's rows do.</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
        e.Handled = true;
        Choose();
    }

    /// <summary>Its name, and its count after it.</summary>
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
    }

    /// <summary>What shows in place of the icon: shown while it holds something.</summary>
    private sealed class LeadingSlot : Flex
    {
        protected override void OnChildAdded(int index, Element child)
        {
            base.OnChildAdded(index, child);
            IsVisible = true;
        }

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            IsVisible = ChildCount > 0;
        }
    }

    /// <summary>
    /// Holds the icon: in the secondary color, in the text's own while the item is chosen, unless the item is given its
    /// own foreground.
    /// </summary>
    private sealed class IconBox : Box
    {
        protected internal override Brush? ContentForeground =>
            base.ContentForeground ?? (Parent?.Parent is NavigationItem { IsSelected: true } ? null : Theme.SecondaryForeground);
    }

    /// <summary>The count: in the secondary color, a little smaller.</summary>
    private sealed class CountText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? InheritedSecondaryForeground;

        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;
    }
}

/// <summary>A heading over some of a <see cref="NavigationList"/>'s items: small, bold, in the secondary color.</summary>
public sealed class NavigationHeader : Label
{
    public NavigationHeader()
    {
        MaxLines = 1;
    }

    public NavigationHeader(string text)
        : this()
    {
        Text = text;
    }

    protected override Thickness DefaultPadding => new(8, 10, 8, 3);

    protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;

    private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 3;

    private protected override float DefaultFontWeight(FontDescription font) => 600;
}
