using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A scrolling list of items to pick from, as a file list or a mailbox's messages are: a <see cref="VirtualList{T}"/>
/// whose rows show the items selected filled with the theme's selection, one or many (<see cref="AllowsMultipleSelection"/>).
/// </summary>
/// <remarks>
/// <para>
/// The selection is of items, not of indices: an item inserted, removed or moved elsewhere leaves the items selected
/// as they were, and an item removed leaves the selection (<see cref="SelectionChanged"/> is raised once the items have told of it). Items are told
/// apart by their keys (<c>itemKey</c>), or by the items themselves without them.
/// </para>
/// <para>
/// It is one stop for Tab; its rows aren't focusable, as they are recycled. One item is the current one, where the
/// keyboard is (its row ringed while focus shows): the Up and Down arrows, Page Up and Page Down, Home and End move it
/// and select it alone, with Shift (selecting many) select the run from the anchor to it, with the shortcut modifier
/// move it alone; Space selects it (with the shortcut modifier, adds or removes it), and the shortcut modifier with A
/// selects every item. A press selects the item under it as the keys do (Shift and the shortcut modifier too), and a
/// double click or Enter activates it (<see cref="ItemActivated"/>). The list scrolls to show the current item when
/// the keys move it.
/// </para>
/// <para>
/// It reads as a list whose items are selected or not; assistive technology can select one by pressing it.
/// </para>
/// </remarks>
public class ListBox<T> : VirtualList<T>
{
    private readonly Func<IReadOnlySignal<T>, Element>? _createContent;
    private readonly List<T> _selected = [];
    private readonly HashSet<T>? _selectedItems;
    private readonly HashSet<object?>? _selectedKeys;
    // Bumped whenever the selection or the current item changes: the rows read it.
    private readonly Signal<int> _version = new(0);
    // Bumped when items going changed the selection, as the list told of it; SelectionChanged is raised once it has
    // (up to _told), as a follower mustn't run the app's handlers while the list is being changed.
    private readonly Signal<int> _wentWithItems = new(0);
    private int _told;
    private bool _multiple;
    private T _current = default!;
    private bool _hasCurrent;
    private T _anchor = default!;
    private bool _hasAnchor;
    // Kept between uses, for finding the items still there after some went.
    private HashSet<object?>? _present;
    private List<T>? _kept;
    // The item to scroll to at the next layout (ScrollItemIntoView).
    private T _toShow = default!;
    private bool _showsItem;

    /// <param name="items">The items, followed until the list is disposed.</param>
    /// <param name="createContent">Makes what a row shows for the item the signal holds.</param>
    /// <param name="itemKey">
    /// What stands for an item (an id it holds), compared with <see cref="object.Equals(object?, object?)"/>: the
    /// selection and the current item are kept by it. The item itself without one.
    /// </param>
    public ListBox(ReactiveList<T> items, Func<IReadOnlySignal<T>, Element> createContent, Func<T, object?>? itemKey = null)
        : this(items, itemKey)
    {
        ArgumentNullException.ThrowIfNull(createContent);
        _createContent = createContent;
    }

    /// <summary>For a list that makes what its rows show itself (<see cref="MakeContent"/>).</summary>
    private protected ListBox(ReactiveList<T> items, Func<T, object?>? itemKey)
        : base(items, itemKey)
    {
        if (itemKey is null) _selectedItems = new HashSet<T>(EqualityComparer<T>.Default);
        else _selectedKeys = [];
        Focusable = true;
        var following = items.Follow(OnItemsChanged);
        using (Enter()) Reactive.Reactive.OnCleanup(following.Dispose);
        Bind(() => _wentWithItems.Value, went =>
        {
            if (went == _told) return;
            _told = went;
            SelectionChanged?.Invoke();
        }, "telling of the selection items going changed");
    }

    /// <summary>
    /// Whether any number of items can be selected at once, rather than one at most: a press or the arrow keys select
    /// one alone, Shift with them selects the run from where the selection started, and the shortcut modifier (Command,
    /// or Control) with a press adds or removes one. Turned off, the current item's selection is kept alone.
    /// </summary>
    public bool AllowsMultipleSelection
    {
        get => _multiple;
        set
        {
            if (_multiple == value) return;
            _multiple = value;
            if (!value && _selected.Count > 1)
            {
                var keep = _hasCurrent && IsSelected(_current) ? _current : _selected[^1];
                SetSelection([keep]);
            }
        }
    }

    /// <summary>The items selected, in the order they were selected.</summary>
    public IReadOnlyList<T> SelectedItems => _selected;

    /// <summary>Whether there is a current item (see <see cref="CurrentItem"/>).</summary>
    public bool HasCurrentItem => _hasCurrent;

    /// <summary>The item the keyboard is at: the one chosen last; default while there is none (<see cref="HasCurrentItem"/>).</summary>
    public T CurrentItem => _current;

    /// <summary>Raised when the items selected change, or the current item does: by the user, by the app, or by items going.</summary>
    public event Action? SelectionChanged;

    /// <summary>Raised with an item when the user activates it: a double click, or Enter on the current item.</summary>
    public event Action<T>? ItemActivated;

    internal IReadOnlySignal<int> Version => _version;

    /// <summary>Whether <paramref name="item"/> is selected.</summary>
    public bool IsSelected(T item) => _selectedKeys is { } keys ? keys.Contains(KeyOf(item)) : _selectedItems!.Contains(item);

    internal bool IsCurrent(T item) => _hasCurrent && Same(_current, item);

    /// <summary>The index of the current item among the items; -1 while there is none.</summary>
    internal int CurrentIndex => _hasCurrent ? IndexOfItem(_current) : -1;

    /// <summary>Whether the item at <paramref name="index"/> is selected; false past the items.</summary>
    internal bool IsSelectedAt(int index)
    {
        var items = Items.Peek();
        return index >= 0 && index < items.Count && IsSelected(items[index]);
    }

    private bool Same(T a, T b) => HasItemKeys ? Equals(KeyOf(a), KeyOf(b)) : EqualityComparer<T>.Default.Equals(a, b);

    /// <summary>Selects <paramref name="item"/> alone and makes it the current item (and the anchor); one that isn't among the items clears the selection.</summary>
    public void Select(T item)
    {
        if (IndexOfItem(item) < 0)
        {
            ClearSelection();
            return;
        }
        SetAnchor(item);
        Change([item], item);
    }

    /// <summary>
    /// Selects the items given that are among the items (only the last of them, selecting one at a time); the current
    /// item becomes the last of them, or none.
    /// </summary>
    public void SetSelection(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var chosen = new List<T>();
        foreach (var item in items)
        {
            if (IndexOfItem(item) >= 0 && !chosen.Exists(c => Same(c, item))) chosen.Add(item);
        }
        if (!_multiple && chosen.Count > 1) chosen.RemoveRange(0, chosen.Count - 1);
        if (chosen.Count == 0)
        {
            ClearSelection();
            return;
        }
        SetAnchor(chosen[^1]);
        Change(chosen, chosen[^1]);
    }

    /// <summary>Selects nothing, and leaves no current item.</summary>
    public void ClearSelection()
    {
        _hasAnchor = false;
        _anchor = default!;
        Change([], default, hasCurrent: false);
    }

    private void SetAnchor(T item)
    {
        _anchor = item;
        _hasAnchor = true;
    }

    /// <summary>
    /// Puts <paramref name="selected"/> in the selection and <paramref name="current"/> as the current item, telling of
    /// it if anything changed: at once, or once the items have told of a change (<paramref name="tellLater"/>).
    /// </summary>
    private void Change(List<T> selected, T? current, bool hasCurrent = true, bool tellLater = false)
    {
        var same = hasCurrent == _hasCurrent && (!hasCurrent || Same(current!, _current)) && selected.Count == _selected.Count;
        if (same)
        {
            foreach (var item in selected)
            {
                if (!IsSelected(item))
                {
                    same = false;
                    break;
                }
            }
        }
        if (same) return;
        _selected.Clear();
        _selectedItems?.Clear();
        _selectedKeys?.Clear();
        foreach (var item in selected)
        {
            _selected.Add(item);
            if (_selectedKeys is { } keys) keys.Add(KeyOf(item));
            else _selectedItems!.Add(item);
        }
        _current = hasCurrent ? current! : default!;
        _hasCurrent = hasCurrent;
        _version.Value++;
        if (tellLater) _wentWithItems.Value++;
        else SelectionChanged?.Invoke();
    }

    /// <summary>
    /// Scrolls as little as needed to show <paramref name="item"/> when the rows are next arranged, so that it can be
    /// asked for before the list has been laid out (or right after its items changed); nothing for an item that isn't
    /// among the items then. A later call takes its place.
    /// </summary>
    public void ScrollItemIntoView(T item)
    {
        _toShow = item;
        _showsItem = true;
        InvalidateArrange();
    }

    private protected override int IndexToShow()
    {
        if (!_showsItem) return -1;
        var index = IndexOfItem(_toShow);
        _toShow = default!;
        _showsItem = false;
        return index;
    }

    /// <summary>The index of <paramref name="item"/> among the items, by its key; -1 if it isn't one of them.</summary>
    private int IndexOfItem(T item)
    {
        var items = Items.Peek();
        if (!HasItemKeys) return items.IndexOf(item);
        var key = KeyOf(item);
        for (var i = 0; i < items.Count; i++)
        {
            if (Equals(KeyOf(items[i]), key)) return i;
        }
        return -1;
    }

    /// <summary>After items went, or others took their place: the items selected that are gone leave the selection.</summary>
    private void OnItemsChanged(ListChange change)
    {
        if (change.Kind is ListChangeKind.Inserted or ListChangeKind.Moved) return;
        if (_selected.Count == 0 && !_hasCurrent && !_hasAnchor) return;
        var present = _present ??= [];
        present.Clear();
        foreach (var item in Items.Peek()) present.Add(KeyOf(item));
        var kept = _kept ??= [];
        kept.Clear();
        foreach (var item in _selected)
        {
            if (present.Contains(KeyOf(item))) kept.Add(item);
        }
        if (_hasAnchor && !present.Contains(KeyOf(_anchor)))
        {
            _hasAnchor = false;
            _anchor = default!;
        }
        var currentStays = _hasCurrent && present.Contains(KeyOf(_current));
        if (kept.Count == _selected.Count && currentStays == _hasCurrent) return;
        // Told of once the items are: the app's handlers may change them, or dispose the list.
        Change([.. kept], currentStays ? _current : default, currentStays, tellLater: true);
    }

    // ---- rows --------------------------------------------------------------------------------------------------

    /// <summary>Below the current item's row, while it is made.</summary>
    internal override Rect? ContextMenuFocusArea => _hasCurrent && IndexOfItem(_current) is >= 0 and var index ? AreaOfItem(index) : null;

    /// <summary>The current item's row, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => CurrentIndex is >= 0 and var index ? RowOfItem(index) : null;

    private protected override Element MakeRow(IReadOnlySignal<T> item, IReadOnlySignal<int> index) => new ListBoxRow<T>(this, item, index, MakeContent(item));

    /// <summary>Makes what a row shows for the item the signal holds: the function given, unless a list makes it itself.</summary>
    private protected virtual Element MakeContent(IReadOnlySignal<T> item) => _createContent!(item);

    /// <summary>The padding around what a row shows.</summary>
    internal virtual Thickness RowPadding => new(8, 4);

    /// <summary>A row was pressed: the item selected as the modifiers say, or activated on a double click.</summary>
    internal void OnRowPressed(T item, KeyModifiers modifiers, int clicks)
    {
        var shortcut = Window?.KeyBindings.ShortcutModifier() ?? KeyModifiers.Meta;
        if (_multiple && (modifiers & KeyModifiers.Shift) != 0) SelectRun(item);
        else if (_multiple && (modifiers & shortcut) != 0) Toggle(item);
        else if (clicks < 2 || !IsSelected(item) || _selected.Count != 1) Select(item);
        if (clicks == 2 && (modifiers & (KeyModifiers.Shift | shortcut)) == 0) ItemActivated?.Invoke(item);
    }

    /// <summary>
    /// A context menu is about to show for a row (pressed with the secondary button, or asked for by assistive
    /// technology): its item is selected alone unless it is selected already, so that the menu acts on it (and on the
    /// rest of a selection it is in), as in a file browser.
    /// </summary>
    internal void SelectForContextMenu(T item)
    {
        if (!IsSelected(item)) Select(item);
    }

    /// <summary>Assistive technology pressed a row: its item is selected alone.</summary>
    internal void OnRowPressedByAssistiveTechnology(T item) => Select(item);

    /// <summary>Adds <paramref name="item"/> to the selection or takes it out, making it the current item and the anchor.</summary>
    private void Toggle(T item)
    {
        var selected = new List<T>(_selected);
        var index = selected.FindIndex(s => Same(s, item));
        if (index >= 0) selected.RemoveAt(index);
        else selected.Add(item);
        SetAnchor(item);
        Change(selected, item);
    }

    /// <summary>Selects the items from the anchor to <paramref name="item"/>, which becomes the current one; the anchor stays.</summary>
    private void SelectRun(T item)
    {
        var to = IndexOfItem(item);
        if (to < 0) return;
        var from = _hasAnchor ? IndexOfItem(_anchor) : -1;
        if (from < 0)
        {
            Select(item);
            return;
        }
        var items = Items.Peek();
        var run = new List<T>(Math.Abs(to - from) + 1);
        var step = to >= from ? 1 : -1;
        for (var i = from; i != to + step; i += step) run.Add(items[i]);
        Change(run, item);
    }

    // ---- input -------------------------------------------------------------------------------------------------

    /// <summary>The Edit menu's Select All selects every item where several can be selected, as the shortcut does.</summary>
    protected internal override void OnEditCommand(EditCommandEventArgs e)
    {
        base.OnEditCommand(e);
        if (e.Handled || e.Command != EditCommand.SelectAll || !_multiple) return;
        e.Handled = true;
        if (e.Performs) SelectAllItems();
    }

    /// <summary>Selects every item, keeping the current one (the first, with none) and the anchor a range grows from.</summary>
    private void SelectAllItems()
    {
        var items = Items.Peek();
        if (items.Count == 0) return;
        var current = _hasCurrent ? _current : items[0];
        if (!_hasAnchor) SetAnchor(current);
        Change([.. items], current);
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        var items = Items.Peek();
        var count = items.Count;
        var shortcut = e.KeyBindings.ShortcutModifier();
        var multiple = _multiple;
        var shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        var command = (e.Modifiers & shortcut) != 0;
        if ((e.Modifiers & ~(KeyModifiers.Shift | shortcut)) != 0) return;

        if (e.Key == Key.A && command && !shift)
        {
            if (!multiple) return;
            e.Handled = true;
            SelectAllItems();
            return;
        }

        var at = _hasCurrent ? IndexOfItem(_current) : -1;
        var page = Math.Max(1, (int)(ViewportSize.Height / Math.Max(1, LaidRowHeight)) - 1);
        int? to = e.Key switch
        {
            Key.ArrowDown => at < 0 ? 0 : at + 1,
            Key.ArrowUp => at < 0 ? count - 1 : at - 1,
            Key.PageDown => at < 0 ? 0 : at + page,
            Key.PageUp => at < 0 ? 0 : at - page,
            Key.Home => 0,
            Key.End => count - 1,
            _ => null,
        };
        if (to is { } target)
        {
            e.Handled = true;
            if (count == 0) return;
            target = Math.Clamp(target, 0, count - 1);
            var item = items[target];
            if (multiple && shift && !command) SelectRun(item);
            else if (multiple && command && !shift) Change([.. _selected], item);
            else if (!shift && !command) Select(item);
            else return;
            ScrollToIndex(target);
            return;
        }

        switch (e.Key)
        {
            case Key.Space when !shift && _hasCurrent:
                e.Handled = true;
                if (multiple && command) Toggle(_current);
                else if (!command) Select(_current);
                return;
            case Key.Enter when e.Modifiers == KeyModifiers.None && _hasCurrent && !e.IsRepeat:
                e.Handled = true;
                ItemActivated?.Invoke(_current);
                return;
        }
    }

    // The rows draw their selection by whether the list has focus.
    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        _version.Value++;
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        _version.Value++;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Multiple", ElementDetails.Bool(_multiple));
        details.Add("Selected", ElementDetails.Number(_selected.Count));
        base.AddDetails(details);
    }
}

/// <summary>
/// A row of a <see cref="ListBox{T}"/>: what the app made for its item, padded, filled with the theme's selection
/// while its item is selected (the inactive selection while the list hasn't focus; the fills of items selected one
/// after another join), ringed while it is the current item and the list's focus shows. It reads as an item of the list, selected or not.
/// </summary>
internal sealed class ListBoxRow<T> : Element
{
    private readonly ListBox<T> _list;
    private readonly IReadOnlySignal<T> _item;
    private bool _selected;
    private bool _current;
    // Whether the items above and below are selected too: the fills join, square where they meet.
    private bool _joinsAbove;
    private bool _joinsBelow;

    public ListBoxRow(ListBox<T> list, IReadOnlySignal<T> item, IReadOnlySignal<int> index, Element content)
    {
        _list = list;
        _item = item;
        AddChild(content);
        Bind(() =>
        {
            _ = list.Version.Value;
            var shown = item.Value;
            var selected = list.IsSelected(shown);
            // The index is read so that moving to another place (or another coming between) is followed.
            var at = index.Value;
            return (selected, list.IsCurrent(shown), selected && list.IsSelectedAt(at - 1), selected && list.IsSelectedAt(at + 1));
        }, Show, "whether its item is selected, and current");
    }

    private void Show((bool Selected, bool Current, bool JoinsAbove, bool JoinsBelow) now)
    {
        var selectionChanged = now.Selected != _selected;
        if (selectionChanged)
        {
            _selected = now.Selected;
            IsAccessibilitySelected = now.Selected;
        }
        _current = now.Current;
        _joinsAbove = now.JoinsAbove;
        _joinsBelow = now.JoinsBelow;
        // What the app made in it takes the selection foreground, where the theme has one.
        if (selectionChanged && Theme.SelectionForeground is not null) InvalidateVisualTree();
        else InvalidateVisual();
    }

    /// <summary>What the row shows.</summary>
    public Element Content => Children[0];

    /// <summary>The theme's <see cref="Theme.SelectionForeground"/> over the selection while selected, where the theme has one.</summary>
    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (_selected && Theme.SelectionForeground is { } selected ? selected : null);

    /// <summary>The selection foreground for secondary text in it too, which the secondary color wouldn't read in over the selection.</summary>
    internal override Brush? SecondaryContentForeground => _selected && Theme.SelectionForeground is { } selected ? selected : null;

    protected override Thickness DefaultPadding => _list.RowPadding;

    protected override CornerRadius DefaultCornerRadius => new(5);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = CornerRadius;
        if (_selected)
        {
            var fill = new CornerRadius(_joinsAbove ? 0 : radius.TopLeft, _joinsAbove ? 0 : radius.TopRight,
                _joinsBelow ? 0 : radius.BottomRight, _joinsBelow ? 0 : radius.BottomLeft);
            context.FillRectangle(bounds, _list.IsFocused ? theme.Selection : theme.InactiveSelection, fill);
        }
        if (_current && _list.IsFocusVisible) context.DrawFocusRingWithin(theme, bounds, radius, onSelection: _selected);
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
        e.Handled = true;
        _list.OnRowPressed(_item.Peek(), e.Modifiers, e.ClickCount);
    }

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    internal override void OnContextMenuRequested() => _list.SelectForContextMenu(_item.Peek());

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        _list.OnRowPressedByAssistiveTechnology(_item.Peek());
        return true;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Selected", ElementDetails.Bool(_selected));
        details.Add("Current", ElementDetails.Bool(_current));
    }
}
