using System.Numerics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A hierarchy shown as an outline: a scrolling column of rows, each indented by how deep its item lies, with a
/// triangle beside the items that have children to show or hide. It shows what the app gives it, row by row: the
/// app keeps the hierarchy and which items are expanded, and gives the tree the items showing, in order, as a list
/// (<see cref="VirtualList.Count"/>, <see cref="Level"/> and <see cref="Expanded"/> by index), so it can keep them
/// across changes of its own data (an inspector fetching its tree again). As a virtual list, the tree makes only the
/// rows in view, and recycles them as it scrolls.
/// </summary>
/// <remarks>
/// <para>
/// The tree is one stop for Tab; its rows aren't focusable, as they are recycled. With focus, the Up and Down arrows
/// move the selection, Right expands the item selected (or goes into it, if it is expanded) and Left collapses it (or
/// goes to the item it is under), Home and End go to the first and last items. A press selects the row under it, a
/// press on a triangle or a double click expands or collapses its item: the tree asks the app
/// (<see cref="ExpandRequested"/>), which changes its items and the tree follows.
/// </para>
/// <para>
/// Assistive technology reads it as a tree of items, each its level and expanded or collapsed; give the items keys
/// (<see cref="VirtualList.ItemKey"/>), so that a row showing another item at the same index (one expanded above it)
/// reads as a new item.
/// </para>
/// <para>
/// When the selection moves to another item (by the user, or by the app: an item found elsewhere), the tree scrolls as
/// little as needed to show it, once its items are laid out; the same item at another index (items expanded above
/// it) doesn't scroll. Items are told apart by their keys, or by their indices without keys.
/// </para>
/// </remarks>
public class TreeView : VirtualList
{
    /// <summary>How far each level is indented, in logical units.</summary>
    public const float Indent = 16;

    /// <summary>The width of the room for the triangle at the start of each row, in logical units.</summary>
    public const float DisclosureWidth = 18;

    private readonly Func<IReadOnlySignal<int>, Element> _createContent;
    private readonly Signal<int> _selected = new(-1);
    private Func<int, int>? _level;
    private Func<int, bool?>? _expanded;
    // Bumped when the functions above are replaced, so that the rows read them again.
    private readonly Signal<int> _functions = new(0);
    // The item selected when the rows were last arranged, by its key (or its index without keys): the selection moved
    // to another item when it differs, and the tree scrolls to show it.
    private object? _arrangedKey;
    private int _arrangedIndex = -1;
    private TreeViewRow? _hoveredRow;
    private int _hovered = -1;

    /// <param name="createContent">
    /// Makes what a row shows (beside its indent and triangle) for the item whose index the signal holds.
    /// </param>
    public TreeView(Func<IReadOnlySignal<int>, Element> createContent)
    {
        ArgumentNullException.ThrowIfNull(createContent);
        _createContent = createContent;
        Focusable = true;
        RowHeight = 24;
    }

    /// <summary>
    /// How deep the item at an index lies: 0 at the top. Reactive values it reads are followed. Without one, every
    /// item is at the top. As a row's template, it may be asked about an index past the items while they change (a row
    /// still showing one of more items than are left, before the tree lays out again): answer 0 there.
    /// </summary>
    public Func<int, int>? Level
    {
        get => _level;
        set
        {
            if (ReferenceEquals(_level, value)) return;
            _level = value;
            _functions.Value++;
        }
    }

    /// <summary>
    /// Whether the item at an index shows its children (true), hides them (false), or has none (null). Reactive values
    /// it reads are followed. Without one, no item has children. It may be asked about an index past the items while
    /// they change, as <see cref="Level"/> is: answer null there.
    /// </summary>
    public Func<int, bool?>? Expanded
    {
        get => _expanded;
        set
        {
            if (ReferenceEquals(_expanded, value)) return;
            _expanded = value;
            _functions.Value++;
        }
    }

    /// <summary>
    /// The index of the item selected, or -1 for none. Set to another item, the tree scrolls to show it when it lays out
    /// its rows (see the remarks).
    /// </summary>
    public int SelectedIndex
    {
        get => _selected.Peek();
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
            if (_selected.Peek() == value) return;
            _selected.Value = value;
            InvalidateContentArrange();
            SelectedIndexChanged?.Invoke(value);
        }
    }

    /// <summary>The index of the item whose row the pointer is over, or -1 for none.</summary>
    public int HoveredIndex => _hovered;

    /// <summary>
    /// Raised with the new index whenever <see cref="HoveredIndex"/> changes: the pointer moved to another row or off
    /// the rows, or the row under it shows another item (the tree scrolled, or its items changed).
    /// </summary>
    public event Action<int>? HoveredIndexChanged;

    /// <summary>Raised with the new index whenever <see cref="SelectedIndex"/> changes, by the user or by the app.</summary>
    public event Action<int>? SelectedIndexChanged;

    /// <summary>
    /// Raised when the user asks to expand (true) or collapse (false) the item at an index: the app shows or hides its
    /// children, and the tree follows its items.
    /// </summary>
    public event Action<int, bool>? ExpandRequested;

    internal IReadOnlySignal<int> Selection => _selected;

    internal int LevelOf(int index)
    {
        _ = _functions.Value;
        // How many items there are is followed too: a row asked while the items change, before the tree knows how many
        // there are now, answers again when it does.
        return index >= 0 && index < TrackedCount && _level is { } level ? Math.Max(0, level(index)) : 0;
    }

    internal bool? ExpandedOf(int index)
    {
        _ = _functions.Value;
        return index >= 0 && index < TrackedCount && _expanded is { } expanded ? expanded(index) : null;
    }

    private protected override Element CreateRow(IReadOnlySignal<int> index) => new TreeViewRow(this, index, _createContent(index));

    private protected override AccessibilityRole ItemRole => Platform.AccessibilityRole.TreeItem;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Tree;

    /// <summary>Asks the app to expand or collapse the item at <paramref name="index"/>, if it has children and isn't so already.</summary>
    internal bool RequestExpand(int index, bool expand)
    {
        if (ExpandedOf(index) is not { } expanded || expanded == expand) return false;
        ExpandRequested?.Invoke(index, expand);
        return true;
    }

    private protected override int IndexToShow()
    {
        var selected = _selected.Peek();
        if (selected < 0 || selected >= Count)
        {
            _arrangedIndex = -1;
            _arrangedKey = null;
            return -1;
        }
        // Layout runs outside any computation, so what the key reads isn't tracked by anything here.
        var key = ItemKey is { } keyOf ? keyOf(selected) : null;
        var same = _arrangedIndex >= 0 && (ItemKey is null ? _arrangedIndex == selected : Equals(_arrangedKey, key));
        _arrangedIndex = selected;
        _arrangedKey = key;
        return same ? -1 : selected;
    }

    /// <summary>A row's hover changed: the pointer is over it showing the item at <paramref name="index"/>, or (-1) not.</summary>
    internal void OnRowHover(TreeViewRow row, int index)
    {
        if (index >= 0) _hoveredRow = row;
        else if (_hoveredRow == row) _hoveredRow = null;
        else return;
        if (_hovered == index) return;
        _hovered = index;
        HoveredIndexChanged?.Invoke(index);
    }

    /// <summary>Selects the item at <paramref name="index"/> as the user does, and shows it.</summary>
    internal void SelectByUser(int index)
    {
        if (Count == 0) return;
        index = Math.Clamp(index, 0, Count - 1);
        SelectedIndex = index;
        ScrollToIndex(index);
    }

    // ---- input ------------------------------------------------------------------------------------------------

    /// <summary>Below the selected item's row, while it is made.</summary>
    internal override Rect? ContextMenuFocusArea => SelectedIndex >= 0 ? AreaOfItem(SelectedIndex) : null;

    /// <summary>The selected item's row, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => SelectedIndex >= 0 ? RowOfItem(SelectedIndex) : null;

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None || Count == 0) return;
        var selected = SelectedIndex;
        var inRange = selected >= 0 && selected < Count;
        switch (e.Key)
        {
            case Key.ArrowDown:
                SelectByUser(inRange ? selected + 1 : 0);
                break;
            case Key.ArrowUp:
                SelectByUser(inRange ? selected - 1 : Count - 1);
                break;
            case Key.Home:
                SelectByUser(0);
                break;
            case Key.End:
                SelectByUser(Count - 1);
                break;
            case Key.ArrowRight when inRange:
                // Expanded, into its first child; else it expands.
                if (ExpandedOf(selected) == true)
                {
                    if (selected + 1 < Count && LevelOf(selected + 1) > LevelOf(selected)) SelectByUser(selected + 1);
                }
                else
                {
                    RequestExpand(selected, true);
                }
                break;
            case Key.ArrowLeft when inRange:
                // Expanded, it collapses; else to the item it is under.
                if (ExpandedOf(selected) == true)
                {
                    RequestExpand(selected, false);
                }
                else if (ParentOf(selected) is var parent && parent >= 0)
                {
                    SelectByUser(parent);
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>The index of the item the one at <paramref name="index"/> is under, or -1 at the top.</summary>
    private int ParentOf(int index)
    {
        var level = LevelOf(index);
        for (var i = index - 1; i >= 0 && level > 0; i--)
        {
            if (LevelOf(i) < level) return i;
        }
        return -1;
    }

    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        RedrawRows();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        RedrawRows();
    }

    /// <summary>The selected row draws its selection by whether the tree has focus.</summary>
    private void RedrawRows()
    {
        for (var i = 0; i < RowCount; i++) RowAt(i).InvalidateVisual();
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("SelectedIndex", ElementDetails.Number(SelectedIndex));
        base.AddDetails(details);
    }
}

/// <summary>
/// A row of a <see cref="TreeView"/>: the indent of its item's level, the triangle of an item with children, and what
/// the app made for it. It reads as an item of the tree.
/// </summary>
/// <remarks>
/// A row whose item lies deeper than the tree is wide keeps what it holds within itself: the content starts no further
/// than the row's end (with no room left, it is nothing there), and the row clips what it draws, so the triangle and
/// the content of a deep row never spill over the tree's edge.
/// </remarks>
public sealed class TreeViewRow : Element
{
    // A chevron pointing right, and one pointing down, centered in a box of 10.
    private static readonly Graphics.Path s_collapsed = new PathBuilder().MoveTo(new Point(3.5f, 1.5f)).LineTo(new Point(7, 5)).LineTo(new Point(3.5f, 8.5f)).Build();
    private static readonly Graphics.Path s_expanded = new PathBuilder().MoveTo(new Point(1.5f, 3.5f)).LineTo(new Point(5, 7)).LineTo(new Point(8.5f, 3.5f)).Build();

    private readonly TreeView _tree;
    private readonly IReadOnlySignal<int> _index;
    private readonly Element _content;
    private int _level;
    private bool? _expanded;
    private bool _selected;

    internal TreeViewRow(TreeView tree, IReadOnlySignal<int> index, Element content)
    {
        _tree = tree;
        _index = index;
        _content = content;
        ClipToBounds = true;
        AddChild(content);
        Bind(() => (tree.LevelOf(index.Value), tree.ExpandedOf(index.Value)), Show, "the level and whether its item is expanded");
        Bind(() => tree.Selection.Value == index.Value, selected =>
        {
            _selected = selected;
            IsAccessibilitySelected = selected;
            // What the app made in it takes the selection foreground, where the theme has one.
            if (Theme.SelectionForeground is not null) InvalidateVisualTree();
            else InvalidateVisual();
        }, "whether its item is selected");
        Bind(() => IsPointerOver ? index.Value : -1, hovered => tree.OnRowHover(this, hovered), "which item the pointer is over");
    }

    /// <summary>What the app made for the row.</summary>
    public Element Content => _content;

    /// <summary>The theme's <see cref="Theme.SelectionForeground"/> over the selection while selected, where the theme has one.</summary>
    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (_selected && Theme.SelectionForeground is { } selected ? selected : null);

    /// <summary>The selection foreground for secondary text in it too, which the secondary color wouldn't read in over the selection.</summary>
    internal override Brush? SecondaryContentForeground => _selected && Theme.SelectionForeground is { } selected ? selected : null;

    /// <summary>How deep the row's item lies.</summary>
    public int ItemLevel => _level;

    /// <summary>Whether the row's item shows its children (true), hides them (false), or has none (null).</summary>
    public bool? IsExpanded => _expanded;

    private void Show((int Level, bool? Expanded) now)
    {
        var levelChanged = now.Level != _level;
        var expandedChanged = now.Expanded != _expanded;
        if (!levelChanged && !expandedChanged) return;
        _level = now.Level;
        _expanded = now.Expanded;
        if (levelChanged) InvalidateMeasure();
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.States);
    }

    /// <summary>Where the content starts: past the indent and the triangle.</summary>
    private float ContentStart => (_level * TreeView.Indent) + TreeView.DisclosureWidth;

    protected override Size MeasureOverride(Size available)
    {
        var start = ContentStart;
        _content.Measure(new Size(MathF.Max(0, available.Width - start), available.Height));
        var size = _content.DesiredSize;
        return new Size(size.Width + start, size.Height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        // Centered in the row's height, as the triangle is, at the height it asks for; past the indent, but no further
        // than the row's end.
        var start = MathF.Min(ContentStart, content.Width);
        var height = MathF.Min(_content.DesiredSize.Height, content.Height);
        var top = MathF.Round(content.Y + ((content.Height - height) / 2));
        _content.Arrange(new Rect(content.X + start, top, content.Width - start, height));
    }

    /// <summary>The triangle's square, where a press expands or collapses the item.</summary>
    private Rect Disclosure()
    {
        var bounds = ContentBounds;
        return new Rect(bounds.X + (_level * TreeView.Indent), bounds.Y, TreeView.DisclosureWidth, bounds.Height);
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = ContentBounds;
        if (_selected)
        {
            var focused = _tree.IsFocused;
            context.FillRectangle(bounds, focused ? theme.Selection : theme.InactiveSelection, new CornerRadius(4));
            if (_tree.IsFocusVisible) context.DrawFocusRingWithin(theme, bounds, 4, onSelection: true);
        }
        if (_expanded is { } expanded)
        {
            var box = Disclosure();
            using (context.PushTransform(Matrix3x2.CreateTranslation(MathF.Round(box.X + ((box.Width - 10) / 2)), MathF.Round(box.Y + ((box.Height - 10) / 2)))))
            {
                context.StrokePath(expanded ? s_expanded : s_collapsed, new StrokeStyle(1.5f, LineCap.Round, LineJoin.Round),
                    !IsEffectivelyEnabled ? theme.DisabledForeground : _selected && theme.SelectionForeground is { } over ? over : theme.SecondaryForeground);
            }
        }
    }

    // ---- input ------------------------------------------------------------------------------------------------

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
        var index = _index.Peek();
        var onTriangle = _expanded is not null && Disclosure().Contains(e.GetPosition(this));
        if (onTriangle || e.ClickCount == 2)
        {
            if (_expanded is { } expanded) _tree.RequestExpand(index, !expanded);
            if (onTriangle)
            {
                e.Handled = true;
                return;
            }
        }
        _tree.SelectByUser(index);
        e.Handled = true;
    }

    /// <summary>A context menu is about to show for the row: it is selected, so the menu acts on its item.</summary>
    internal override void OnContextMenuRequested()
    {
        var index = _index.Peek();
        if (_tree.SelectedIndex != index) _tree.SelectByUser(index);
    }

    // ---- accessibility ----------------------------------------------------------------------------------------

    protected internal override int AccessibilityLevel => _level;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _expanded switch
    {
        true => AccessibilityStates.Expandable | AccessibilityStates.Expanded,
        false => AccessibilityStates.Expandable,
        null => AccessibilityStates.None,
    };

    protected internal override AccessibilityActions DefaultAccessibilityActions => _expanded switch
    {
        true => AccessibilityActions.Collapse,
        false => AccessibilityActions.Expand,
        null => AccessibilityActions.None,
    };

    protected internal override bool OnAccessibilityAction(AccessibilityActions action) => action switch
    {
        AccessibilityActions.Expand => _tree.RequestExpand(_index.Peek(), true),
        AccessibilityActions.Collapse => _tree.RequestExpand(_index.Peek(), false),
        _ => false,
    };

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Level", ElementDetails.Number(ItemLevel));
        details.Add("Expanded", _expanded is { } expanded ? ElementDetails.Bool(expanded) : "no children");
    }
}
