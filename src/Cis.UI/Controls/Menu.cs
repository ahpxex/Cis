using System.Collections;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// A list of commands shown over the window beside what opened it, as a button's menu or a context menu: items
/// (<see cref="MenuItem"/>) and separators (<see cref="MenuSeparator"/>) in a column on the theme's surface, scrolling
/// when the window is too short for them. <see cref="Open"/> shows it in a <see cref="Popup"/>.
/// </summary>
/// <remarks>
/// <para>
/// The item the keyboard is at is highlighted with a quiet fill (the theme's hover fill, its text keeping its color);
/// the pointer moving onto an item moves the
/// highlight to it. Up and Down move it (skipping separators and disabled items), Home and End go to the first and
/// last, a letter to the next item starting with it; Enter or Space chooses the item highlighted, Escape or a press
/// outside closes the menu. Right (or Enter) on an item with a submenu opens the submenu, which the pointer resting on
/// the item opens too, and Left in a submenu closes it.
/// </para>
/// <para>
/// Choosing an item closes the whole menu, submenus and all, and then runs what the item does, so focus is back
/// where it was when that runs. It reads as a menu of menu items, a checked item checked.
/// </para>
/// </remarks>
public class Menu : Element, IEnumerable<Element>
{
    /// <summary>The space between a menu opened from a control and the control.</summary>
    public const float Gap = 4;

    private readonly MenuEntries _entries;
    private DispatcherTimer? _hoverTimer;
    private MenuItem? _hovered;
    private Popup? _submenuPopup;
    private Menu? _submenu;
    private MenuItem? _submenuItem;

    public Menu()
    {
        _entries = new MenuEntries(this);
        Focusable = true;
        // A press between the items leaves the highlight where it is.
        FocusOnPress = false;
        Padding = new Thickness(5);
        AddChild(new ScrollView(_entries));
    }

    protected override BoxShadow? DefaultShadow => Theme.PopupShadow;

    /// <summary>The menu's entries: its items and separators, in order.</summary>
    public Panel Entries => _entries;

    /// <summary>Adds <paramref name="entry"/> after the others.</summary>
    public void Add(Element entry) => _entries.Add(entry);

    /// <summary>Its entries, in order: so a menu is written as a collection (<c>new Menu { new MenuItem("Undo"), ... }</c>).</summary>
    public IEnumerator<Element> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// What keeps a menu the system draws in step with this one, while one does (the menu bar's, the Dock's, a status
    /// item's): told of each entry added, removed or changed.
    /// </summary>
    internal NativeMenuMirror? Mirror { get; set; }

    /// <summary>One of the entries changed what a menu the system draws shows of it.</summary>
    internal void OnEntryChanged(Element entry) => Mirror?.OnEntryChanged(entry);

    /// <summary>The entries' panel, telling the menu's mirror of entries coming and going.</summary>
    private sealed class MenuEntries(Menu menu) : StackPanel
    {
        protected override void OnChildAdded(int index, Element child)
        {
            base.OnChildAdded(index, child);
            menu.Mirror?.OnEntryAdded(index, child);
        }

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            menu.Mirror?.OnEntryRemoved(index);
        }
    }

    /// <summary>The item whose submenu this is, while it is one.</summary>
    public MenuItem? ParentItem { get; private set; }

    /// <summary>The menu this one hangs from, item by item, up to the one that was opened.</summary>
    internal Menu Root => ParentItem?.Menu?.Root ?? this;

    /// <summary>The submenu open from one of the items, if any.</summary>
    public Menu? OpenSubmenu => _submenu;

    /// <summary>Whether it is shown: opened, and not yet closed.</summary>
    public bool IsOpen => HostPopup is { IsOpen: true };

    /// <summary>
    /// Raised each time it has closed after <see cref="Open"/>, with what closed it, as its popup's
    /// <see cref="Popup.Closed"/> is. Subscribe before opening it: what opening it sets off (focus moving, and the app's
    /// handlers for that) may close it before <see cref="Open"/> returns.
    /// </summary>
    public event Action<PopupCloseReason>? Closed;

    /// <summary>
    /// Shows the menu beside <paramref name="anchor"/>, or at a point in it, until an item is chosen or the user
    /// closes it; focus goes into it, and back where it was when it closes.
    /// </summary>
    /// <param name="anchor">What opened it: the button it drops from, or the element pressed for a context menu.</param>
    /// <param name="placement">Which side of the anchor it goes on, where there is room.</param>
    /// <param name="at">A point in the anchor (its coordinates) to open at, as a context menu opens where the pointer pressed; beside the whole anchor without one.</param>
    /// <param name="highlightFirst">Whether the first item is highlighted at once, as when the keyboard opened it; else none is until the pointer or the keys move.</param>
    /// <param name="holdsAnchorFocus">Whether the menu is part of its anchor, which keeps focus to the app while the menu is open (a menu button's).</param>
    /// <param name="highlight">An item of the menu to highlight at once (and scroll to), rather than the first: the choice a combo box's list opens at.</param>
    /// <param name="matchAnchorWidth">Whether it is at least as wide as its anchor, room allowing: a combo box's list.</param>
    /// <returns>The popup it shows in, which may have closed already (see <see cref="Closed"/>).</returns>
    /// <exception cref="InvalidOperationException">The menu is shown already or in a tree, or the anchor isn't in an open window.</exception>
    public Popup Open(Element anchor, PopupPlacement placement = PopupPlacement.Below, Point? at = null, bool highlightFirst = false,
        bool holdsAnchorFocus = false, MenuItem? highlight = null, bool matchAnchorWidth = false)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchor.Window is not { IsOpen: true } window) throw new InvalidOperationException("A menu opens beside an element in an open window.");
        var popup = window.ShowPopup(this, anchor, placement, takesFocus: true, lightDismiss: true, matchAnchorWidth: matchAnchorWidth,
            holdsAnchorFocus: holdsAnchorFocus, anchorRect: at is { } point ? new Rect(point.X, point.Y, 0, 0) : null, gap: at is null ? Gap : 0);
        return Opened(popup, highlightFirst, highlight);
    }

    /// <summary>
    /// Shows the menu below <paramref name="anchor"/>, as <see cref="Open"/> does, with <paramref name="keeper"/> keeping
    /// focus to the app while it is open (<see cref="Popup.FocusKeeper"/>): a menu of a window's menu bar, which leaves
    /// focus where it was, as Windows' menus do. Pressed up against the anchor, as a menu bar's menus hang from its row,
    /// and level with its start or its end (<paramref name="alignment"/>).
    /// </summary>
    internal Popup OpenKeepingFocus(Element anchor, Element? keeper, bool highlightFirst, PopupAlignment alignment = PopupAlignment.Start)
    {
        if (anchor.Window is not { IsOpen: true } window) throw new InvalidOperationException("A menu opens beside an element in an open window.");
        var popup = window.ShowPopup(this, anchor, PopupPlacement.Below, takesFocus: true, lightDismiss: true, alignment: alignment, gap: 1);
        popup.FocusKeeper = keeper;
        return Opened(popup, highlightFirst, highlight: null);
    }

    private Popup Opened(Popup popup, bool highlightFirst, MenuItem? highlight)
    {
        popup.Closed += reason => Closed?.Invoke(reason);
        // Focus moving runs the app's handlers, which may close it again (the window, even).
        if (highlight is not null && highlight.Menu == this && Stops(highlight)) Highlight(highlight);
        else if (highlightFirst || highlight is not null) Highlight(Step(null, 1));
        else _ = Focus();
        return popup;
    }

    /// <summary>
    /// Where the menu is one of a row (a window's menu bar, which opened it): steps to the menu beside it, given 1 for
    /// the next or -1 for the one before. Left in the menu (not in a submenu, where Left closes the submenu) steps back,
    /// and Right on an item that opens no submenu, in it or in a submenu of it, steps on, as Windows' menu bars do.
    /// </summary>
    internal Action<int>? CrossStep { get; set; }

    /// <summary>Closes the menu, if it is shown, with its submenus.</summary>
    public void Close() => HostPopup?.Close();

    /// <summary>The items the keys stop at: shown and enabled.</summary>
    private static bool Stops(Element entry) => entry is MenuItem { IsVisible: true, IsEffectivelyEnabled: true };

    /// <summary>The item highlighted in this menu, if any.</summary>
    internal MenuItem? Highlighted => Window?.FocusedElement is MenuItem item && item.Menu == this ? item : null;

    /// <summary>
    /// The item the keys go to from <paramref name="from"/> going <paramref name="step"/> (1 or -1), without going
    /// around; from none, the first or the last.
    /// </summary>
    private MenuItem? Step(MenuItem? from, int step)
    {
        var count = _entries.ChildCount;
        var index = from is null ? (step > 0 ? -1 : count) : _entries.IndexOfChild(from);
        for (var i = index + step; i >= 0 && i < count; i += step)
        {
            if (Stops(_entries.GetChild(i))) return (MenuItem)_entries.GetChild(i);
        }
        return from;
    }

    /// <summary>The next item after <paramref name="from"/> (going around) whose text starts with <paramref name="letter"/>.</summary>
    private MenuItem? StartingWith(MenuItem? from, char letter)
    {
        var count = _entries.ChildCount;
        if (count == 0) return null;
        var start = from is null ? -1 : _entries.IndexOfChild(from);
        for (var n = 1; n <= count; n++)
        {
            var entry = _entries.GetChild((start + n + count) % count);
            if (Stops(entry) && entry is MenuItem { Text: [var first, ..] } item && char.ToUpperInvariant(first) == letter) return item;
        }
        return null;
    }

    private static void Highlight(MenuItem? item)
    {
        if (item is null) return;
        _ = item.Focus();
        item.BringIntoView();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Kind != KeyEventKind.Down) return;
        var current = Highlighted;
        if (e.Modifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.ArrowDown:
                    Highlight(Step(current, 1));
                    break;
                case Key.ArrowUp:
                    Highlight(Step(current, -1));
                    break;
                case Key.Home:
                    Highlight(Step(null, 1));
                    break;
                case Key.End:
                    Highlight(Step(null, -1));
                    break;
                // Left and Right stay in the menu either way, rather than reaching what is under it (a reader turning a page).
                case Key.ArrowRight:
                    if (current is { HasSubmenu: true }) ShowSubmenu(current, highlightFirst: true);
                    else Root.CrossStep?.Invoke(1);
                    break;
                // Left or Escape in a submenu closes it alone, back to its item.
                case Key.ArrowLeft or Key.Escape when ParentItem is { } parent:
                    _ = parent.Focus();
                    parent.Menu?.CloseSubmenu();
                    break;
                case Key.ArrowLeft:
                    CrossStep?.Invoke(-1);
                    break;
                // Menus aren't Tab stops, item by item: Tab stays where it is.
                case Key.Tab:
                    break;
                case >= Key.A and <= Key.Z:
                    Highlight(StartingWith(current, (char)('A' + (e.Key - Key.A))));
                    break;
                case >= Key.Digit0 and <= Key.Digit9:
                    Highlight(StartingWith(current, (char)('0' + (e.Key - Key.Digit0))));
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
        }
    }

    /// <summary>The pointer came onto <paramref name="item"/>: it is highlighted, and once the pointer rests, its submenu opens or another closes.</summary>
    internal void OnItemHovered(MenuItem item)
    {
        if (Stops(item) && !item.IsFocused) _ = item.Focus();
        if (!item.HasSubmenu && _submenu is null) return;
        _hovered = item;
        if (Window is not { } window) return;
        _hoverTimer ??= window.Dispatcher.CreateTimer(OnHoverRested);
        // As long as the user's setting says (InputSettings.SubmenuDelay).
        _hoverTimer.Start(window.InputSettingsNow.SubmenuDelay);
    }

    private void OnHoverRested()
    {
        if (_hovered is not { } item || item.Menu != this || !item.IsFocused) return;
        if (_submenuItem == item) return;
        if (item.HasSubmenu) ShowSubmenu(item, highlightFirst: false);
        else CloseSubmenu();
    }

    /// <summary>Opens <paramref name="item"/>'s submenu beside it, closing another open; with its first item highlighted if asked.</summary>
    internal void ShowSubmenu(MenuItem item, bool highlightFirst)
    {
        if (_submenuItem == item && _submenu is { } open)
        {
            if (highlightFirst) Highlight(open.Step(null, 1));
            return;
        }
        CloseSubmenu();
        if (Window is not { IsOpen: true } window || item.Menu != this || item.MakeSubmenu() is not { } submenu) return;
        submenu.ParentItem = item;
        // Not dismissed lightly itself: a press on the menu it hangs from reaches the item pressed (and closes it, the
        // item changing), and one outside both closes the menu it hangs from, and it with it. Beside the item, risen by
        // its own top inset so that its first item is level with it.
        var inset = submenu.Chrome.Top;
        var popup = window.ShowPopup(submenu, item, PopupPlacement.End, takesFocus: false, lightDismiss: false, offset: -inset);
        // Part of the menu it hangs from: what keeps focus to the app while that is open keeps it while focus is in here.
        popup.FocusKeeper = HostPopup?.FocusKeeper;
        _submenuPopup = popup;
        _submenu = submenu;
        _submenuItem = item;
        item.IsSubmenuOpen = true;
        popup.Closed += _ =>
        {
            if (ReferenceEquals(_submenuPopup, popup)) Forget();
            // Not while what closed it may still be running in it (a key it handles).
            window.Dispatcher.Post(submenu.Dispose);
        };
        if (highlightFirst) Highlight(submenu.Step(null, 1));
    }

    /// <summary>Closes the submenu open from one of the items, if any.</summary>
    internal void CloseSubmenu() => _submenuPopup?.Close();

    /// <summary>No submenu is open from here any more.</summary>
    private void Forget()
    {
        _submenuItem?.IsSubmenuOpen = false;
        _submenuPopup = null;
        _submenu = null;
        _submenuItem = null;
    }

    protected override void OnDetached()
    {
        _hoverTimer?.Dispose();
        _hoverTimer = null;
        _hovered = null;
        // The window closes the submenu itself, its anchor going with this menu; it is disposed once that is told.
        Forget();
        base.OnDetached();
    }

    /// <summary>Rounder than a control, so the shadow it casts rounds with the surface it draws.</summary>
    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius + 2);

    private protected override float DefaultBorderWidth => 1;

    /// <summary>
    /// The theme's text color, not the one of what it hangs from: a popup takes its anchor's, and a menu button's can be
    /// an accent button, white on blue.
    /// </summary>
    protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.Foreground;

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (Background is null) context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        if (BorderBrush is null || BorderWidth == 0)
        {
            context.DrawBorder(bounds, BorderWidth > 0 ? BorderWidth : DefaultBorderWidth, BorderBrush ?? Theme.Border, CornerRadius);
        }
        base.OnRender(context);
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Menu;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Entries", ElementDetails.Number(_entries.ChildCount));
        details.Add("Submenu", ElementDetails.Bool(_submenu is not null));
    }
}

/// <summary>
/// A command in a <see cref="Menu"/>: its text, with an icon or a check before it and the keys that do the same after
/// it (<see cref="Shortcut"/>), or a chevron for an item that opens a submenu
/// (<see cref="Submenu"/>). Highlighted with the theme's hover fill while the keyboard is at it, or its submenu is open.
/// </summary>
public class MenuItem : ButtonBase
{
    private readonly Flex _row = new() { Spacing = 6, AlignItems = Alignment.Center };
    private readonly Icon _lead = new() { Size = 14 };
    private readonly Box _leadSlot = new() { Width = 16, Height = 16 };
    private readonly Label _text = new() { MaxLines = 1 };
    private Label? _subtitle;
    private readonly Label _shortcut;
    private readonly Icon _chevron = new() { Source = Icons.ChevronRight, Size = 12, IsVisible = false };
    private VectorIcon? _icon;
    private bool _isChecked;
    private KeyGesture? _gesture;
    private Func<Menu>? _submenu;
    private readonly Signal<bool> _submenuOpen = new(false);

    public MenuItem()
    {
        // The keys after the text are quieter than it, highlighted or not.
        _shortcut = new Label { MaxLines = 1, IsVisible = false, Style = LabelStyle.Secondary };
        _leadSlot.Add(_lead);
        _lead.HorizontalAlignment = Alignment.Center;
        _lead.VerticalAlignment = Alignment.Center;
        _row.Add(_leadSlot);
        _row.Add(_text);
        _row.Add(_shortcut);
        _row.Add(_chevron);
        _row.SetGrow(_text, 1);
        _row.SetShrink(_shortcut, 0);
        _row.SetShrink(_leadSlot, 0);
        Content = _row;
        PointerEnter += () => Menu?.OnItemHovered(this);
    }

    public MenuItem(string text)
        : this()
    {
        Text = text;
    }

    /// <summary>The menu the item is in, while it is in one.</summary>
    public Menu? Menu
    {
        get
        {
            for (var e = Parent; e is not null; e = e.Parent)
            {
                if (e is Menu menu) return menu;
            }
            return null;
        }
    }

    /// <summary>What it says, and what assistive technology reads.</summary>
    public string Text
    {
        get => _text.Text;
        set
        {
            if (_text.Text == value) return;
            _text.Text = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>
    /// A second line under the text, in the secondary color, saying more about the item; empty for none, the default.
    /// Assistive technology reads it after the text. A menu the system draws shows it where the system has a place for it
    /// (on macOS, from 14.4 on), so an item must be clear by its text alone.
    /// </summary>
    public string Subtitle
    {
        get => _subtitle?.Text ?? "";
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Subtitle == value) return;
            var subtitle = _subtitle ??= AddSubtitle();
            subtitle.Text = value;
            subtitle.IsVisible = value.Length > 0;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>The line under the text, quieter than it, made with the first subtitle: most items never have one.</summary>
    private Label AddSubtitle()
    {
        var subtitle = new Label { MaxLines = 1, Style = LabelStyle.Secondary };
        var place = _row.Children.IndexOf(_text);
        _row.RemoveAt(place);
        var lines = new StackPanel { _text, subtitle };
        _row.Insert(place, lines);
        _row.SetGrow(lines, 1);
        return subtitle;
    }

    /// <summary>
    /// An icon before the text; none by default. A check (<see cref="IsChecked"/>) shows in its place, but beside it in the
    /// menus macOS draws.
    /// </summary>
    public VectorIcon? Icon
    {
        get => _icon;
        set
        {
            if (Equals(_icon, value)) return;
            _icon = value;
            ShowLead();
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>Whether the item is checked, a setting that is on: a check shows before its text, and it reads as checked.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            ShowLead();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>
    /// The keys that do what the item does, shown after its text as the platform writes them (⌘N, Ctrl+N). In a menu
    /// opened in a window they are only shown: the app handles the keys themselves. In a menu the system draws (the
    /// app's menu bar, <see cref="Application.MenuBar"/>) the system has them choose the item, wherever the app is in
    /// front, once the focused element leaves them.
    /// </summary>
    public KeyGesture? Shortcut
    {
        get => _gesture;
        set
        {
            if (_gesture == value) return;
            _gesture = value;
            ShowShortcut();
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>
    /// Makes the submenu the item opens, each time it opens (disposed when it closes); null for an item that does
    /// something when chosen. An item with one shows a chevron and opens it when chosen, rather than raising
    /// <see cref="ButtonBase.Click"/>.
    /// </summary>
    public Func<Menu>? Submenu
    {
        get => _submenu;
        set
        {
            if (_submenu == value) return;
            _submenu = value;
            _chevron.IsVisible = value is not null;
            Menu?.OnEntryChanged(this);
        }
    }

    /// <summary>Whether choosing the item opens a submenu.</summary>
    public bool HasSubmenu => _submenu is not null;

    internal Menu? MakeSubmenu() => _submenu?.Invoke();

    /// <summary>
    /// The user chose the item in a menu the system draws (its mirror there): raises <see cref="ButtonBase.Click"/>, if
    /// the item can be chosen still (enabled and shown, as the system had it when the user chose it).
    /// </summary>
    internal void ChooseFromSystemMenu()
    {
        if (!IsVisible || !IsEffectivelyEnabled || HasSubmenu) return;
        base.OnClick();
    }

    private protected override void OnEnabledChanged() => Menu?.OnEntryChanged(this);

    private protected override void OnShownChanged() => Menu?.OnEntryChanged(this);

    private protected override void OnToolTipChanged() => Menu?.OnEntryChanged(this);

    /// <summary>Whether the item shows as highlighted: the keyboard is at it, or its submenu is open. Tracked, so what draws from it draws again when it changes.</summary>
    private bool IsHighlighted => IsFocused || _submenuOpen.Value;

    /// <summary>Whether the item's submenu is the one open from its menu: highlighted then, wherever the keyboard is.</summary>
    internal bool IsSubmenuOpen
    {
        get => _submenuOpen.Peek();
        set => _submenuOpen.Value = value;
    }

    private void ShowLead()
    {
        _lead.Source = _isChecked ? Icons.Check : _icon;
        _lead.IsVisible = _lead.Source is not null;
    }

    private void ShowShortcut()
    {
        _shortcut.IsVisible = _gesture is not null;
        _shortcut.Text = _gesture is { } gesture ? gesture.Describe(Window?.KeyBindings ?? KeyBindingStyle.Apple) : "";
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        // Written as the window's platform writes keys.
        ShowShortcut();
    }

    protected override Thickness DefaultPadding => new(6, 3, 8, 3);

    protected override CornerRadius DefaultCornerRadius => new(MathF.Max(2, Theme.ControlCornerRadius - 2));

    protected override void OnClick()
    {
        if (Menu is not { } menu) return;
        if (HasSubmenu)
        {
            menu.ShowSubmenu(this, highlightFirst: true);
            return;
        }
        // The whole menu closes first, so what the item does runs with focus back where it was.
        var window = Window;
        menu.Root.Close();
        window?.SettleModalFocus();
        base.OnClick();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (IsHighlighted && IsEffectivelyEnabled) context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.ControlFillHover, CornerRadius);
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.MenuItem;

    /// <summary>Its text and subtitle, without the keys written after them.</summary>
    protected internal override string? DefaultAccessibilityLabel => Subtitle.Length > 0 ? $"{Text}, {Subtitle}" : Text;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChecked ? AccessibilityStates.Checked : AccessibilityStates.None;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Text", ElementDetails.Quote(Text));
        if (Subtitle.Length > 0) details.Add("Subtitle", ElementDetails.Quote(Subtitle));
        details.Add("Checked", ElementDetails.Bool(_isChecked));
        details.Add("Submenu", ElementDetails.Bool(HasSubmenu));
        if (_gesture is { } gesture) details.Add("Shortcut", ElementDetails.Quote(gesture.Describe(Window?.KeyBindings ?? KeyBindingStyle.Apple)));
    }
}

/// <summary>A line between groups of items in a <see cref="Menu"/>, in the theme's border color.</summary>
public class MenuSeparator : Element
{
    private protected override void OnShownChanged()
    {
        for (var e = Parent; e is not null; e = e.Parent)
        {
            if (e is Menu menu)
            {
                menu.OnEntryChanged(this);
                return;
            }
        }
    }

    protected override Thickness DefaultPadding => new(8, 4);

    protected override Size MeasureOverride(Size available) => new(0, 1);

    protected override void OnRender(DrawingContext context)
    {
        var padding = Padding;
        var y = padding.Top + 0.5f;
        context.DrawLine(new Point(padding.Left, y), new Point(Bounds.Width - padding.Right, y), 1, Theme.Border);
    }
}
