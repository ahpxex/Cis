using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The app's menu bar as a window draws it, where it belongs in the windows (<see cref="IPlatform.MenuBarInWindows"/>,
/// Windows): a row of the menus' titles, each opening its menu (<see cref="WindowMenus"/>) below it. Part of the window's
/// chrome (<see cref="WindowChrome"/>), where the window draws it itself (<see cref="Window.MenuBarVisibility"/>): in the
/// title bar's strip, before the window's buttons, where the title bar is overlaid; else a row of its own along the top,
/// above the content (<see cref="BandHeight"/>). Or where the app placed it in the content (<see cref="AppMenuBar"/>).
/// </summary>
/// <remarks>
/// <para>
/// It follows the app's menu bar (<see cref="MenuBarModel"/>): menus coming, going and moving, and each one's title,
/// and whether it is enabled and shown. Titles that don't fit are put away from the end, and a "More" title opens a menu
/// of them.
/// </para>
/// <para>
/// It behaves as Windows' menu bars do. A press on a title opens its menu, and a press on it again closes it; while one
/// is open, the pointer moving onto another title (or a press on it) opens that one instead, and Left and Right in the
/// menu step to the menus beside it. Alt pressed and let go alone, or F10, moves the keyboard to the bar without taking
/// focus from what has it: Left and Right step along the titles, Down, Up, Enter or Space open the one at hand, a title's
/// access key opens its menu, and Escape, Alt or F10 leave. Alt and a title's access key open its menu from anywhere.
/// The access keys (each title's first letter or digit no title before it has) are underlined while Alt is held or the
/// keyboard is at the bar. Escape in an open menu goes back to the bar at its title.
/// </para>
/// <para>
/// Focus stays with what had it while a menu is open: the menu keeps its focus (<see cref="Popup.FocusKeeper"/>), so
/// the element isn't told it lost focus, and what an item does runs with focus back there. While a modal shown in the
/// window that isn't one of the bar's menus is open (a dialog), the bar is disabled and inert: it isn't hit or read.
/// It reads as a menu bar of menu items, the one whose menu is open expanded.
/// </para>
/// </remarks>
internal sealed class MenuBarStrip : Element
{
    /// <summary>The space before the first title.</summary>
    private const float LeadingSpace = 4;

    /// <summary>The space above and below the titles, inside the row.</summary>
    private const float TitleInset = 3;

    private readonly Window _window;
    private readonly MenuBarModel _model;
    private readonly List<MenuBarTitle> _titles = new();
    private readonly MenuBarTitle _more;
    private bool _hasOwnRow;
    // The title whose menu is open, the menu and the popup it shows in.
    private MenuBarTitle? _open;
    private Menu? _openMenu;
    private Popup? _openPopup;
    // Whether the menu open was opened from the keyboard: it shows the access keys.
    private bool _openedByKeyboard;
    // Closing one menu to open another, which ends nothing.
    private bool _switching;
    // The title the keyboard is at while it is at the bar with no menu open; null otherwise.
    private MenuBarTitle? _selected;
    // Whether Alt went down with nothing else since: let go, it moves the keyboard to the bar.
    private bool _altAlone;
    private bool _cues;
    // Whether the user has access keys underlined always (Windows' "Underline access keys"): then they are, held or not.
    private bool _alwaysCues;

    public MenuBarStrip(Window window, MenuBarModel model)
    {
        _window = window;
        _model = model;
        _more = new MenuBarTitle(this, item: null) { AccessibilityLabel = "More" };
        _more.Text = "\u2026";
        _more.IsPutAway = true;
        AddChild(_more);
        Bind(() => Titled(_model.Menus), Follow);
        Bind(() => window.InputSettings.UnderlinesAccessKeys, always =>
        {
            _alwaysCues = always;
            ApplyCues();
        });
    }

    /// <summary>
    /// How tall the bar's own row is in <paramref name="theme"/>, where it isn't in the title bar: a line of the theme's
    /// text, at the size it shows at for the user's <paramref name="textScale"/>, with room above and below, as a
    /// control's height is.
    /// </summary>
    public static float BandHeight(Theme theme, float textScale) => BandHeightFor(TextScaling.Apply(theme.FontSize, textScale));

    /// <summary>The height of the bar's own row as the bar is now, its text at the size it shows at.</summary>
    private float OwnBandHeight => BandHeightFor(ScaleFontSize(Theme.FontSize));

    /// <summary>The height of a row holding a line of text of <paramref name="textSize"/>.</summary>
    private static float BandHeightFor(float textSize) => (2 * textSize) + 4;

    /// <summary>
    /// Whether it is a row of its own along the top of the window, under the title bar (the window's background, a line
    /// under it), rather than laid out in the title bar's strip or where the content placed it (<see cref="AppMenuBar"/>),
    /// with no background of its own.
    /// </summary>
    public bool HasOwnRow
    {
        get => _hasOwnRow;
        set
        {
            if (_hasOwnRow == value) return;
            _hasOwnRow = value;
            InvalidateVisual();
        }
    }

    /// <summary>The app's menu bar it draws.</summary>
    internal MenuBarModel Model => _model;

    /// <summary>The titles of the app's menus, in order, shown or not; the "More" title is apart.</summary>
    internal IReadOnlyList<MenuBarTitle> Titles => _titles;

    /// <summary>The title whose menu is open, if any.</summary>
    internal MenuBarTitle? OpenTitle => _open;

    /// <summary>The menu open from the bar, if any.</summary>
    internal Menu? OpenMenu => _openMenu;

    /// <summary>The title the keyboard is at, while it is at the bar with no menu open.</summary>
    internal MenuBarTitle? SelectedTitle => _selected;

    /// <summary>
    /// Whether the access keys are underlined: Alt is held, or the keyboard is at the bar, or the user has them underlined
    /// always (<see cref="InputSettings.UnderlinesAccessKeys"/>).
    /// </summary>
    internal bool ShowsAccessKeys => _cues || _alwaysCues;

    /// <summary>Whether the bar is in use: a menu of it is open, or the keyboard is at it.</summary>
    internal bool IsActive => _open is not null || _selected is not null;

    /// <summary>The items of <paramref name="menu"/> the bar shows a title for, in order; tracked, so the bar follows the menus coming, going and moving.</summary>
    private static MenuBarModel.Item[] Titled(MenuBarModel.Menu menu)
    {
        var items = menu.Items;
        var count = items.Count;
        var titled = new List<MenuBarModel.Item>(count);
        for (var i = 0; i < count; i++)
        {
            if (WindowMenus.HasTitle(items[i])) titled.Add(items[i]);
        }
        return [.. titled];
    }

    /// <summary>Makes the titles <paramref name="items"/>'s, keeping those of the items that stay.</summary>
    private void Follow(MenuBarModel.Item[] items)
    {
        var next = new List<MenuBarTitle>(items.Length);
        foreach (var item in items)
        {
            var title = _titles.Find(t => ReferenceEquals(t.Item, item));
            next.Add(title ?? new MenuBarTitle(this, item));
        }
        foreach (var gone in _titles)
        {
            if (next.Contains(gone)) continue;
            if (gone == _open) _openPopup?.Close();
            if (gone == _selected) EndKeyboard();
            RemoveChild(gone);
            gone.Dispose();
        }
        // In order, before "More": those out of place come out and go back in theirs.
        for (var i = 0; i < next.Count; i++)
        {
            var title = next[i];
            if (title.Parent == this && IndexOfChild(title) == i) continue;
            if (title.Parent == this) RemoveChild(title);
            InsertChild(i, title);
        }
        _titles.Clear();
        _titles.AddRange(next);
        AssignAccessKeys();
        InvalidateMeasure();
    }

    /// <summary>
    /// Gives each shown title its access key: its first letter or digit (A to Z, 0 to 9) no title before it has; none
    /// where all its letters are taken, or it has none of them.
    /// </summary>
    internal void AssignAccessKeys()
    {
        Span<bool> taken = stackalloc bool[36];
        foreach (var title in _titles)
        {
            title.SetAccessKey(-1);
            if (!title.WantsVisible) continue;
            var text = title.Text;
            for (var i = 0; i < text.Length; i++)
            {
                if (KeySlot(char.ToUpperInvariant(text[i])) is not { } slot || taken[slot]) continue;
                taken[slot] = true;
                title.SetAccessKey(i);
                break;
            }
        }
    }

    /// <summary>Where <paramref name="c"/> (upper case) is among the access keys: A to Z, then 0 to 9; null for another character.</summary>
    private static int? KeySlot(char c) => c is >= 'A' and <= 'Z' ? c - 'A' : c is >= '0' and <= '9' ? 26 + (c - '0') : null;

    /// <summary>The access key <paramref name="key"/> is (upper case), if it is a letter or a digit.</summary>
    private static char? AccessKeyOf(Key key) => key switch
    {
        >= Key.A and <= Key.Z => (char)('A' + (key - Key.A)),
        >= Key.Digit0 and <= Key.Digit9 => (char)('0' + (key - Key.Digit0)),
        _ => null,
    };

    /// <summary>The shown title whose access key <paramref name="key"/> is, if any.</summary>
    private MenuBarTitle? TitleFor(Key key)
    {
        if (AccessKeyOf(key) is not { } letter) return null;
        foreach (var title in _titles)
        {
            if (title.WantsVisible && title.IsEffectivelyEnabled && title.AccessKey == letter) return title;
        }
        return null;
    }

    private void ShowCues(bool show)
    {
        if (_cues == show) return;
        _cues = show;
        ApplyCues();
    }

    private void ApplyCues()
    {
        var shows = ShowsAccessKeys;
        foreach (var title in _titles) title.ShowAccessKey(shows);
    }

    // ---- Menus ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Opens <paramref name="title"/>'s menu, closing another open (focus going back first, so the new one keeps the
    /// same element's focus); with its first item highlighted where the keyboard opened it. A command's title does what
    /// it does instead. A title put away for want of room opens the "More" menu.
    /// </summary>
    internal void Open(MenuBarTitle title, bool keyboard)
    {
        if (title.IsPutAway && title != _more) title = _more;
        if (title.Window != _window || !title.IsVisible || !title.IsEffectivelyEnabled || IsInert) return;
        if (_openPopup is { } current)
        {
            _switching = true;
            try
            {
                current.Close();
                // Back where it was, now: the new menu keeps that element's focus, which then never left it.
                _window.SettleModalFocus();
            }
            finally
            {
                _switching = false;
            }
        }
        _selected = null;
        if (title.Item is { Kind: NativeMenuItemKind.Command } command)
        {
            EndKeyboard();
            command.Chosen?.Invoke();
            return;
        }
        var menu = title == _more ? BuildMore() : WindowMenus.Build(_model, title.Item!, _window);
        if (menu is null) return;
        menu.CrossStep = step => Step(title, step, open: true);
        // Told before it opens: opening it moves focus, whose handlers may close it at once.
        menu.Closed += reason => OnMenuClosed(menu, title, reason);
        _open = title;
        _openMenu = menu;
        _openedByKeyboard = keyboard;
        if (keyboard) ShowCues(true);
        var keeper = _window.FocusHolder ?? _window.FocusedElement;
        var popup = menu.OpenKeepingFocus(title, keeper, highlightFirst: keyboard);
        if (!ReferenceEquals(_openMenu, menu)) return;
        _openPopup = popup;
        title.OnOpenChanged();
    }

    /// <summary>The "More" menu: a submenu for each title put away for want of room, or the command it is.</summary>
    private Menu BuildMore()
    {
        var menu = new Menu();
        foreach (var title in _titles)
        {
            if (!title.IsPutAway || !title.WantsVisible || title.Item is not { } item) continue;
            var entry = new MenuItem(title.Text) { IsEnabled = title.IsEnabled };
            if (item.Kind == NativeMenuItemKind.Command) entry.Click += () => item.Chosen?.Invoke();
            else entry.Submenu = () => WindowMenus.Build(_model, item, _window) ?? new Menu();
            menu.Add(entry);
        }
        return menu;
    }

    private void OnMenuClosed(Menu menu, MenuBarTitle title, PopupCloseReason reason)
    {
        if (ReferenceEquals(_openMenu, menu))
        {
            _open = null;
            _openMenu = null;
            _openPopup = null;
            if (!title.IsDisposed) title.OnOpenChanged();
            // Escape goes back to the bar, at the title, as on Windows; anything else ends the bar's use.
            if (!_switching)
            {
                if (reason == PopupCloseReason.Escape && title.Window == _window && title.IsVisible && !IsInert) Select(title);
                else EndKeyboard();
            }
        }
        // Not while what closed it may still be running in it (a key it handles).
        _window.Dispatcher.Post(menu.Dispose);
    }

    /// <summary>Closes the menu open from the bar, if any, and ends the keyboard being at the bar.</summary>
    internal void Deactivate()
    {
        _openPopup?.Close();
        EndKeyboard();
    }

    /// <summary>The titles the keyboard steps along: shown and enabled, "More" last where it is shown.</summary>
    private List<MenuBarTitle> Stops()
    {
        var stops = new List<MenuBarTitle>(_titles.Count + 1);
        foreach (var title in _titles)
        {
            if (title.IsVisible && title.IsEffectivelyEnabled) stops.Add(title);
        }
        if (_more.IsVisible) stops.Add(_more);
        return stops;
    }

    /// <summary>Steps from <paramref name="from"/> to the title beside it, going around: opening its menu, or only moving the keyboard to it.</summary>
    private void Step(MenuBarTitle from, int step, bool open)
    {
        var stops = Stops();
        if (stops.Count == 0) return;
        var index = stops.IndexOf(from);
        var next = stops[index < 0 ? 0 : ((index + step) % stops.Count + stops.Count) % stops.Count];
        if (open) Open(next, keyboard: true);
        else Select(next);
    }

    private void Select(MenuBarTitle? title)
    {
        if (_selected == title) return;
        var old = _selected;
        _selected = title;
        old?.InvalidateVisual();
        title?.InvalidateVisual();
        if (title is not null) ShowCues(true);
    }

    private void EndKeyboard()
    {
        Select(null);
        _altAlone = false;
        if (_open is null || !_openedByKeyboard) ShowCues(false);
    }

    // ---- Input ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// A press on <paramref name="hit"/> while one of the bar's menus is open: on another title, opens its menu at once
    /// rather than only closing the one open, as Windows' menu bars do. Whether it did, and the press goes no further.
    /// </summary>
    internal bool SwitchOnPress(Element? hit)
    {
        if (_open is null || hit is not MenuBarTitle title || title.Parent != this || title == _open) return false;
        Open(title, keyboard: false);
        return true;
    }

    internal void OnTitleHovered(MenuBarTitle title)
    {
        // While a menu is open, the pointer moving onto another title opens its menu instead.
        if (_open is not null && title != _open) Open(title, keyboard: false);
    }

    /// <summary>A press anywhere in the window: the keyboard leaves the bar, and Alt let go now isn't alone.</summary>
    internal void OnPointerPressed()
    {
        _altAlone = false;
        if (_selected is not null) EndKeyboard();
    }

    /// <summary>The window lost the keyboard: the bar's use ends (an open menu closes as the window turns away).</summary>
    internal void OnWindowDeactivated()
    {
        EndKeyboard();
        ShowCues(false);
    }

    /// <summary>
    /// A key, before the focused element has it: Alt let go alone moves the keyboard to the bar (or away); while the
    /// keyboard is at it, the keys move along it and open its menus. Whether the bar took the key.
    /// </summary>
    internal bool OnKeyBeforeElements(in KeyEvent e)
    {
        var alt = e.Key is Key.AltLeft or Key.AltRight;
        if (e.Kind == KeyEventKind.Up)
        {
            if (!alt) return false;
            var tap = _altAlone;
            _altAlone = false;
            if (!IsActive) ShowCues(false);
            if (!tap || IsInert) return false;
            if (IsActive) Deactivate();
            else if (Stops() is [var first, ..]) Select(first);
            return true;
        }
        if (alt)
        {
            if (!e.IsRepeat) _altAlone = (e.Modifiers & ~KeyModifiers.Alt) == 0;
            if (!IsInert) ShowCues(true);
            return false;
        }
        _altAlone = false;
        if (_selected is not { } selected) return false;
        if (e.Modifiers is not (KeyModifiers.None or KeyModifiers.Alt))
        {
            Deactivate();
            return false;
        }
        switch (e.Key)
        {
            case Key.ArrowLeft:
                Step(selected, -1, open: false);
                return true;
            case Key.ArrowRight:
                Step(selected, 1, open: false);
                return true;
            case Key.Home:
                if (Stops() is [var first, ..]) Select(first);
                return true;
            case Key.End:
                if (Stops() is [.., var last]) Select(last);
                return true;
            case Key.ArrowDown or Key.ArrowUp or Key.Enter or Key.Space:
                Open(selected, keyboard: true);
                return true;
            case Key.Escape or Key.F10:
                Deactivate();
                return true;
            case Key.ShiftLeft or Key.ShiftRight or Key.ControlLeft or Key.ControlRight:
                return false;
        }
        if (AccessKeyOf(e.Key) is not null)
        {
            // A letter no title has does nothing, as on Windows; it isn't typed into what has focus either.
            if (TitleFor(e.Key) is { } title) Open(title, keyboard: true);
            return true;
        }
        // Any other key leaves the bar and goes on.
        Deactivate();
        return false;
    }

    /// <summary>A key the elements left: Alt and an access key opens that title's menu, and F10 moves the keyboard to the bar. Whether the bar took it.</summary>
    internal bool OnKeyAfterElements(in KeyEvent e)
    {
        if (e.Kind != KeyEventKind.Down || IsInert) return false;
        if (e.Modifiers == KeyModifiers.Alt && TitleFor(e.Key) is { } title)
        {
            Open(title, keyboard: true);
            return true;
        }
        if (e.Modifiers == KeyModifiers.None && e.Key == Key.F10 && !e.IsRepeat)
        {
            if (IsActive) Deactivate();
            else if (Stops() is [var first, ..]) Select(first);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The modals shown in the window changed: while one that isn't the bar's own menu is in charge (a dialog), the bar
    /// is disabled and inert.
    /// </summary>
    internal void UpdateBlocked()
    {
        var modal = _window.ActiveModal;
        var blocked = modal is not null && !Window.IsLogicallyWithin(modal, this);
        if (blocked == IsInert) return;
        if (blocked) Deactivate();
        IsInert = blocked;
        IsEnabled = !blocked;
    }

    protected override void OnDisposed()
    {
        _openPopup?.Close();
        base.OnDisposed();
    }

    // ---- Layout and drawing --------------------------------------------------------------------------------------

    private float TitleHeight(float height) => MathF.Max(0, MathF.Min(height, OwnBandHeight) - (2 * TitleInset));

    protected override Size MeasureOverride(Size available)
    {
        var height = float.IsFinite(available.Height) ? available.Height : OwnBandHeight;
        var titleHeight = TitleHeight(height);
        var width = LeadingSpace;
        for (var i = 0; i < Children.Length; i++)
        {
            var child = Children[i];
            child.Measure(new Size(float.PositiveInfinity, titleHeight));
            if (child.WantsVisible && child != _more) width += child.DesiredSize.Width;
        }
        return new Size(float.IsFinite(available.Width) ? MathF.Min(width, available.Width) : width, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        // As many titles as fit, from the first; the rest put away, "More" after those shown.
        var room = content.Width - LeadingSpace;
        var all = 0f;
        foreach (var title in _titles)
        {
            if (title.WantsVisible) all += title.DesiredSize.Width;
        }
        var overflows = all > room + 1e-3f;
        var used = overflows ? _more.DesiredSize.Width : 0;
        var fitting = true;
        foreach (var title in _titles)
        {
            if (!title.WantsVisible)
            {
                title.IsPutAway = false;
                continue;
            }
            fitting = fitting && (!overflows || used + title.DesiredSize.Width <= room + 1e-3f);
            if (fitting) used += title.DesiredSize.Width;
            var away = !fitting;
            if (title.IsPutAway == away) continue;
            // In use as it goes (the window narrowed): the bar's use ends, once the layout is done.
            if (away && (title == _open || title == _selected)) _window.Dispatcher.Post(Deactivate);
            title.IsPutAway = away;
        }
        _more.IsPutAway = !overflows;
        var titleHeight = TitleHeight(content.Height);
        var y = content.Y + MathF.Round((content.Height - titleHeight) / 2);
        var x = content.X + LeadingSpace;
        for (var i = 0; i < Children.Length; i++)
        {
            var child = Children[i];
            if (!child.IsVisible) continue;
            var width = child.DesiredSize.Width;
            child.Arrange(new Rect(x, y, width, titleHeight));
            x += width;
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        if (!_hasOwnRow) return;
        // A row of its own: the window's background, a line under it.
        var theme = Theme;
        var line = 1 / LayoutScale;
        context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), theme.Background);
        context.FillRectangle(new Rect(0, Bounds.Height - line, Bounds.Width, line), theme.Border);
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.MenuBar;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Titles", ElementDetails.Number(_titles.Count));
        details.Add("OwnRow", ElementDetails.Bool(_hasOwnRow));
        if (_open is not null) details.Add("Open", ElementDetails.Quote(_open.Text));
        if (_selected is not null) details.Add("Selected", ElementDetails.Quote(_selected.Text));
    }
}

/// <summary>
/// The title of one of the menus in a window's menu bar (<see cref="MenuBarStrip"/>): its text, its access key
/// underlined while the bar shows them; a quiet fill under the pointer or while the keyboard is at it, a deeper one while
/// its menu is open. It never takes focus.
/// </summary>
internal sealed class MenuBarTitle : ButtonBase
{
    private readonly MenuBarStrip _strip;
    private readonly Label _label = new() { MaxLines = 1, VerticalAlignment = Alignment.Center, HorizontalAlignment = Alignment.Center };
    private int _accessKeyIndex = -1;

    public MenuBarTitle(MenuBarStrip strip, MenuBarModel.Item? item)
    {
        _strip = strip;
        Item = item;
        Focusable = false;
        FocusOnPress = false;
        Cursor = PointerCursor.Arrow;
        Content = _label;
        PointerEnter += () => _strip.OnTitleHovered(this);
        if (item is null) return;
        Bind(() => WindowMenus.TitleOf(item), text =>
        {
            Text = text;
            _strip.AssignAccessKeys();
        });
        Bind(() => item.IsVisible, shown =>
        {
            IsVisible = shown;
            _strip.AssignAccessKeys();
            _strip.InvalidateMeasure();
        });
        Bind(() => item.IsEnabled, enabled => IsEnabled = enabled);
    }

    /// <summary>The app's menu it opens; null for the "More" title.</summary>
    public MenuBarModel.Item? Item { get; }

    public string Text
    {
        get => _label.Text;
        set
        {
            if (_label.Text == value) return;
            _label.Text = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>Its access key, upper case; null for none.</summary>
    public char? AccessKey => _accessKeyIndex >= 0 && _accessKeyIndex < Text.Length ? char.ToUpperInvariant(Text[_accessKeyIndex]) : null;

    internal void SetAccessKey(int index)
    {
        _accessKeyIndex = index;
        _label.AccessKeyIndex = _strip.ShowsAccessKeys ? index : -1;
    }

    internal void ShowAccessKey(bool show) => _label.AccessKeyIndex = show ? _accessKeyIndex : -1;

    /// <summary>Where in the title its access key is underlined, or -1 where it isn't.</summary>
    internal int UnderlinedAccessKey => _label.AccessKeyIndex;

    private bool IsOpen => _strip.OpenTitle == this;

    internal void OnOpenChanged()
    {
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.States);
    }

    /// <summary>A press opens its menu at once, as a menu bar's does; while it is open, a press here only closes it (see <see cref="Popup"/>).</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        if (e.ChangedButton == PointerButtons.Primary && !e.Handled && IsEffectivelyEnabled)
        {
            e.Handled = true;
            _strip.Open(this, keyboard: false);
            return;
        }
        base.OnPointerDown(e);
    }

    protected override void OnClick() => _strip.Open(this, keyboard: true);

    protected override Thickness DefaultPadding => new(8, 0, 8, 0);

    protected override CornerRadius DefaultCornerRadius => new(MathF.Max(2, Theme.ControlCornerRadius - 3));

    protected override void OnRender(DrawingContext context)
    {
        if (!IsEffectivelyEnabled) return;
        var theme = Theme;
        Brush? fill = IsOpen ? theme.ControlFillPressed : IsPointerOver || _strip.SelectedTitle == this ? theme.ControlFillHover : null;
        if (fill is { } brush) context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), brush, CornerRadius);
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.MenuItem;

    protected internal override string? DefaultAccessibilityLabel => Text;

    protected internal override AccessibilityStates DefaultAccessibilityStates =>
        Item?.Kind == NativeMenuItemKind.Command ? AccessibilityStates.None
            : AccessibilityStates.Expandable | (IsOpen ? AccessibilityStates.Expanded : AccessibilityStates.None);

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Text", ElementDetails.Quote(Text));
        details.Add("AccessKey", AccessKey is { } key ? key.ToString() : "none");
        details.Add("Open", ElementDetails.Bool(IsOpen));
    }
}
