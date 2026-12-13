using System.Collections;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A row of commands along the top of a window or a pane: buttons, toggles, menu buttons, combo boxes and separators,
/// with whatever else goes there (a title, a search box, a <see cref="Spacer"/> pushing what follows to the far end).
/// Its children are laid out as a <see cref="Flex"/> row's (<see cref="Items"/>), <see cref="Spacing"/> apart and
/// stretched to the row's height.
/// </summary>
/// <remarks>
/// <para>
/// A press on a button in it leaves focus where it is, as the Mac's toolbar buttons do, so the keyboard stays with the
/// document; Tab still stops at each control (<see cref="Element.FocusOnPress"/>, set on a button, says otherwise).
/// </para>
/// <para>
/// When the row is too narrow for everything, commands are put away from its end, as many as it takes, and a "More"
/// button at the end offers them in a menu instead: a button as an item that presses it, checked while it is checked
/// or in, a menu button or combo box as a submenu of its own menu or choices, a separator as a separator. What
/// isn't a command (a title, a search box) stays and shrinks first, down to the least it can be. A command put away
/// reads <see cref="Element.IsVisible"/> as false, draws nothing, takes no focus and isn't read by assistive
/// technology; it comes back as soon as there is room for it. Which commands are put away depends only on the room
/// and on what each asks for, never on which were put away before, so the row doesn't flicker as it is resized.
/// </para>
/// <para>
/// Every command must have a name, even one that shows only an icon (<see cref="Element.AccessibilityLabel"/>, or
/// else its <see cref="Element.ToolTip"/>, which names what has nothing else to): assistive technology reads it, and
/// the "More" menu lists it by it.
/// <see cref="Window.AuditLayout"/> reports one without (<see cref="LayoutProblemKind.UnnamedCommand"/>). The toolbar
/// reads as a toolbar; give it an accessibility label saying what it acts on.
/// </para>
/// </remarks>
public class Toolbar : Element, IEnumerable<Element>
{
    /// <summary>The space between neighboring children by default.</summary>
    public const float DefaultSpacing = 4;

    private readonly ItemPanel _items;
    private readonly MenuButton _more;
    private readonly Action _onLayoutUpdated;
    // Per child, from the last measure: the length it takes along the row (all it asks for, a command; the least it
    // can be, anything else) and whether it is put away at the room last laid out in.
    private float[] _lengths = [];
    private bool[] _putAway = [];
    private float _moreWidth;
    private Window? _refocusWindow;

    public Toolbar()
    {
        _items = new ItemPanel { Spacing = DefaultSpacing };
        _more = new MenuButton
        {
            Style = ButtonStyle.Borderless,
            ShowsChevron = false,
            Content = new Icon { Source = Icons.More },
            AccessibilityLabel = "More",
            ToolTip = "More",
            Menu = MakeOverflowMenu,
        };
        // Shown only while something is put away; measured all the same, so the toolbar knows the room it takes.
        _more.IsPutAway = true;
        _onLayoutUpdated = OnLayoutUpdated;
        AddChild(_items);
        AddChild(_more);
    }

    /// <summary>The panel holding the toolbar's children: a flex row, so <see cref="Flex.SetGrow"/> and the rest apply.</summary>
    public Flex Items => _items;

    /// <summary>The button at the end offering the commands put away, shown while there are some.</summary>
    public MenuButton MoreButton => _more;

    /// <summary>Adds <paramref name="child"/> after the others: so a toolbar is written as a collection (<c>new Toolbar { a, b }</c>).</summary>
    public void Add(Element child) => _items.Add(child);

    /// <summary>The toolbar's children, in order.</summary>
    public IEnumerator<Element> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The space between neighboring children, and before the "More" button: <see cref="DefaultSpacing"/> unless set.</summary>
    public float Spacing
    {
        get => _items.Spacing;
        set => _items.Spacing = value;
    }

    /// <summary>Whether some commands are put away for want of room, offered by the "More" button.</summary>
    public bool IsOverflowing => _more.IsVisible;

    /// <summary>Whether <paramref name="element"/> is in a toolbar: what a press on it does to focus follows the toolbar's.</summary>
    internal static bool IsWithinToolbar(Element element)
    {
        for (var e = element.Parent; e is not null; e = e.Parent)
        {
            if (e is Toolbar) return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="element"/> is put away by its toolbar for want of room, offered in its "More" menu.</summary>
    internal static bool IsOffered(Element element) => element is { IsPutAway: true, WantsVisible: true, Parent: ItemPanel };

    /// <summary>
    /// Whether <paramref name="element"/> is a command: what a toolbar puts away when there is no room for it, which
    /// must be named (a separator goes with the commands, but has nothing to name).
    /// </summary>
    internal static bool IsCommand(Element element) => element is ButtonBase or ComboBox;

    private static bool PutsAway(Element element) => IsCommand(element) || element is Separator;

    protected override Thickness DefaultPadding => new(6, 4);

    /// <summary>A press on the toolbar, between its controls or on what isn't one (its title), leaves focus where it is.</summary>
    private protected override bool DefaultFocusOnPress => false;

    /// <summary>The whole bar takes presses: one between its controls lands on it, not on what is behind it.</summary>
    protected internal override bool HitTestCore(Point point) => true;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Toolbar;

    protected override Size MeasureOverride(Size available)
    {
        var children = _items.Children;
        var count = children.Length;
        if (_lengths.Length < count)
        {
            var size = Math.Max(4, Math.Max(count, _lengths.Length * 2));
            Array.Resize(ref _lengths, size);
            Array.Resize(ref _putAway, size);
        }
        var cross = available.Height;
        _more.Measure(new Size(float.PositiveInfinity, cross));
        _moreWidth = _more.DesiredSize.Width;
        var height = 0f;
        var natural = 0f;
        var shown = 0;
        for (var i = 0; i < count; i++)
        {
            var child = children[i];
            if (!child.WantsVisible) continue;
            child.Measure(new Size(float.PositiveInfinity, cross));
            var asked = child.DesiredSize.Width;
            natural += asked;
            shown++;
            height = MathF.Max(height, child.DesiredSize.Height);
            if (PutsAway(child) || _items.GetShrink(child) == 0)
            {
                _lengths[i] = asked;
                continue;
            }
            // What isn't a command shrinks before any command is put away, as the row would shrink it: down to the least
            // it can be, words kept whole (as Flex finds it).
            child.MeasureLeast(new Size(0, cross));
            _lengths[i] = MathF.Max(child.MinWidth + child.Margin.Horizontal, MathF.Min(child.WantedSizeWithMargin.Width, asked));
            // Back to the size it wants, which the row arranges it by: measured for the least, it would be left asking
            // for that wherever the row isn't measured again (an answer kept from the measuring before).
            child.Measure(new Size(float.PositiveInfinity, cross));
        }
        if (shown > 1) natural += _items.Spacing * (shown - 1);
        // Measured for the least it can be, everything that can goes in the menu.
        var room = IsMeasuringLeast ? 0 : available.Width;
        if (Decide(room))
        {
            height = MathF.Max(height, _more.DesiredSize.Height);
            return new Size(Required(), height);
        }
        return new Size(natural, height);
    }

    /// <summary>
    /// Finds which commands to put away in <paramref name="room"/> (<see cref="_putAway"/>), from the end, until what
    /// is left fits beside the "More" button; whether any are. Depends on nothing but the room and the lengths.
    /// </summary>
    private bool Decide(float room)
    {
        var children = _items.Children;
        var count = children.Length;
        for (var i = 0; i < count; i++) _putAway[i] = false;
        if (Required() <= room + Epsilon) return false;
        var any = false;
        for (var i = count - 1; i >= 0; i--)
        {
            var child = children[i];
            if (!child.WantsVisible || !PutsAway(child)) continue;
            _putAway[i] = true;
            any = true;
            if (Required() <= room + Epsilon) break;
        }
        if (!any) return false;
        // A separator just before the first command put away would be left dividing what stays from nothing: it goes too.
        var first = 0;
        while (!_putAway[first]) first++;
        for (var i = first - 1; i >= 0; i--)
        {
            var child = children[i];
            if (!child.WantsVisible) continue;
            if (child is Separator) _putAway[i] = true;
            break;
        }
        return true;
    }

    /// <summary>The length the children kept take, with the "More" button if any are put away.</summary>
    private float Required()
    {
        var children = _items.Children;
        var length = 0f;
        var kept = 0;
        var any = false;
        for (var i = 0; i < children.Length; i++)
        {
            if (!children[i].WantsVisible) continue;
            if (_putAway[i])
            {
                any = true;
                continue;
            }
            length += _lengths[i];
            kept++;
        }
        if (any)
        {
            length += _moreWidth;
            kept++;
        }
        if (kept > 1) length += _items.Spacing * (kept - 1);
        return length;
    }

    private const float Epsilon = 1e-3f;

    protected override void ArrangeOverride(Rect content)
    {
        var children = _items.Children;
        var count = children.Length;
        var any = Decide(content.Width);
        // Put away or brought back here, with the room known: measuring may happen for other room first (a row finding
        // what the toolbar asks for with unlimited room).
        var window = Window;
        var focused = window?.FocusedElement;
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var child = children[i];
            var away = _putAway[i] && child.WantsVisible;
            if (child.IsPutAway == away) continue;
            changed = true;
            var hadFocus = away && focused is not null && IsWithin(focused, child);
            child.IsPutAway = away;
            if (hadFocus) RefocusOnMore(window!);
        }
        _more.IsPutAway = !any;
        // What the panel measures changed, though the room it is given may not have.
        if (changed) _items.RemeasureNextTime();
        var reserved = any ? _moreWidth + _items.Spacing : 0;
        var itemsWidth = MathF.Max(0, content.Width - reserved);
        _items.Measure(new Size(itemsWidth, content.Height));
        _items.Arrange(new Rect(content.X, content.Y, itemsWidth, content.Height));
        _more.Arrange(new Rect(content.Right - (any ? _moreWidth : 0), content.Y, any ? _moreWidth : 0, content.Height));
    }

    private static bool IsWithin(Element element, Element ancestor)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (ReferenceEquals(e, ancestor)) return true;
        }
        return false;
    }

    /// <summary>
    /// The command with focus was put away, which took focus from it: once the window is laid out, focus goes to the
    /// "More" button offering it, unless something else took it meanwhile.
    /// </summary>
    private void RefocusOnMore(Window window)
    {
        if (_refocusWindow is not null) return;
        _refocusWindow = window;
        window.LayoutUpdated += _onLayoutUpdated;
    }

    private void OnLayoutUpdated()
    {
        if (_refocusWindow is not { } window) return;
        window.LayoutUpdated -= _onLayoutUpdated;
        _refocusWindow = null;
        if (Window == window && window.FocusedElement is null && _more.IsVisible) _ = _more.Focus();
    }

    protected override void OnDetached()
    {
        if (_refocusWindow is { } window)
        {
            window.LayoutUpdated -= _onLayoutUpdated;
            _refocusWindow = null;
        }
        base.OnDetached();
    }

    /// <summary>The menu the "More" button opens: the commands put away, in order, as menu items.</summary>
    private Menu MakeOverflowMenu()
    {
        var menu = new Menu();
        var separatorDue = false;
        foreach (var child in _items.Children)
        {
            if (!child.IsPutAway || !child.WantsVisible) continue;
            if (child is Separator)
            {
                separatorDue = menu.Entries.ChildCount > 0;
                continue;
            }
            if (OverflowItem(child) is not { } item) continue;
            if (separatorDue) menu.Add(new MenuSeparator());
            separatorDue = false;
            menu.Add(item);
        }
        return menu;
    }

    /// <summary>The menu item standing for <paramref name="command"/>, put away; null for one with nothing to name it.</summary>
    private static MenuItem? OverflowItem(Element command)
    {
        var name = command.ResolveAccessibilityLabel();
        if (string.IsNullOrEmpty(name)) return null;
        var item = new MenuItem(name)
        {
            Icon = IconOf(command),
            IsEnabled = command.IsEffectivelyEnabled,
        };
        switch (command)
        {
            case ComboBox combo:
                item.Submenu = () => ChoicesMenu(combo);
                break;
            case MenuButton { Menu: { } make }:
                item.Submenu = make;
                break;
            case MenuButton:
                item.IsEnabled = false;
                break;
            default:
                item.IsChecked = (command.ResolveAccessibilityStates(focused: false) & AccessibilityStates.Checked) != 0;
                // Pressed as assistive technology presses it: the same as a click, and fine while it is put away.
                item.Click += () =>
                {
                    if (!command.IsDisposed && command.Window is not null) command.PerformAccessibilityAction(AccessibilityActions.Press);
                };
                break;
        }
        return item;
    }

    /// <summary>A combo box's choices as a submenu, the one chosen checked; choosing one chooses it in the combo box.</summary>
    private static Menu ChoicesMenu(ComboBox combo)
    {
        var menu = new Menu();
        var items = combo.Items;
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var choice = new MenuItem(items[i]) { IsChecked = i == combo.SelectedIndex };
            choice.Click += () =>
            {
                if (!combo.IsDisposed && combo.IsEffectivelyEnabled && index < combo.Items.Count) combo.SelectedIndex = index;
            };
            menu.Add(choice);
        }
        return menu;
    }

    /// <summary>The first icon <paramref name="element"/> shows, if any: what its menu item shows before its text.</summary>
    private static VectorIcon? IconOf(Element element)
    {
        if (element is Icon { Source: { } source }) return source;
        foreach (var child in element.Children)
        {
            if (IconOf(child) is { } found) return found;
        }
        return null;
    }

    internal override void AddDetails(ElementDetails details)
    {
        var away = 0;
        foreach (var child in _items.Children)
        {
            if (child.IsPutAway) away++;
        }
        details.Add("PutAway", ElementDetails.Number(away));
    }

    /// <summary>The flex row holding a toolbar's children; known by type, so that a button in it knows it is in a toolbar.</summary>
    private sealed class ItemPanel : Flex
    {
        protected override void OnChildRemoved(int index, Element child)
        {
            // It may go into another panel, which doesn't put things away.
            child.IsPutAway = false;
            base.OnChildRemoved(index, child);
        }
    }
}
