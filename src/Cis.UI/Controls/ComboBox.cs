using System.Numerics;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A button showing the choice made among several texts (<see cref="Items"/>), which opens a list of them to choose
/// another from: a pop-up button, a drop-down list.
/// </summary>
/// <remarks>
/// <para>
/// A press, Space, Enter or an arrow key opens the list in a <see cref="Popup"/> below it (above where there is more
/// room), at least as wide as it, with focus on the choice made. There the arrow keys, Home and End move through the
/// choices, Enter, Space or a click chooses one and closes the list, and Escape, a press outside or turning to another
/// window closes it with the choice as it was; focus comes back to the combo box. A press on the combo box while the
/// list is open only closes it.
/// </para>
/// <para>
/// It is as wide as the widest of its texts (and its <see cref="Placeholder"/>), so it doesn't change width as the
/// choice changes. With no choice made it shows the placeholder, in the theme's secondary foreground. It reads as a
/// pop-up button whose value is the choice; give it an <see cref="Element.AccessibilityLabel"/> saying what is chosen.
/// The list reads as a menu of items, the choice made checked.
/// </para>
/// </remarks>
public class ComboBox : Element
{
    /// <summary>The room at the end for the chevron, beside the theme's padding.</summary>
    public const float ChevronRoom = 18;

    private const float ChevronWidth = 8;
    private const float ChevronHeight = 4.5f;
    private static readonly Graphics.Path s_chevron = new PathBuilder()
        .MoveTo(new Point(0, 0)).LineTo(new Point(ChevronWidth / 2, ChevronHeight)).LineTo(new Point(ChevronWidth, 0)).Build();

    private readonly ChoiceText _text = new() { MaxLines = 1, IsAccessibilityHidden = true, IsPlaceholder = true };
    private IReadOnlyList<string> _items = [];
    private int _selectedIndex = -1;
    private string? _placeholder;
    private bool _isInvalid;
    private Popup? _popup;
    private ComboBoxList? _list;
    // The widest text, and what it was measured for: the items (by version), the theme and the fonts.
    private float _widest;
    private int _itemsVersion;
    private int _widestVersion = -1;
    private Theme? _widestTheme;
    private Text.FontLibrary? _widestFonts;

    public ComboBox()
    {
        Focusable = true;
        AddChild(_text);
    }

    /// <summary>The texts to choose from, in order.</summary>
    /// <remarks>
    /// Setting texts that differ closes the list if it is open, and makes no choice if the one made is past the end of
    /// the new texts (<see cref="SelectedIndexChanged"/> is raised). Setting the same texts again changes nothing.
    /// </remarks>
    public IReadOnlyList<string> Items
    {
        get => _items;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_items, value) || _items.SequenceEqual(value)) return;
            _items = value;
            _itemsVersion++;
            CloseDropDown();
            InvalidateMeasure();
            if (_selectedIndex >= value.Count) SelectedIndex = -1;
            else ShowChoice();
        }
    }

    /// <summary>Which of <see cref="Items"/> is chosen; -1 for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is less than -1, or isn't one of the items'.</exception>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, _items.Count);
            if (_selectedIndex == value) return;
            _selectedIndex = value;
            _list?.ShowChosen(value);
            ShowChoice();
            SelectedIndexChanged?.Invoke(value);
        }
    }

    /// <summary>The text chosen, or null for none.</summary>
    public string? SelectedItem => _selectedIndex < 0 ? null : _items[_selectedIndex];

    /// <summary>What it shows while no choice is made (a prompt: "Choose a country"); nothing while null.</summary>
    public string? Placeholder
    {
        get => _placeholder;
        set
        {
            if (_placeholder == value) return;
            _placeholder = value;
            _itemsVersion++;
            InvalidateMeasure();
            ShowChoice();
        }
    }

    /// <summary>
    /// Whether the choice isn't acceptable (a form found it wrong, or missing): the border, and the focus ring, are
    /// drawn in the theme's <see cref="Theme.Error"/>, as a <see cref="TextBox"/>'s are. Saying why is the app's.
    /// </summary>
    public bool IsInvalid
    {
        get => _isInvalid;
        set
        {
            if (_isInvalid == value) return;
            _isInvalid = value;
            InvalidateVisual();
        }
    }

    /// <summary>Raised with the new index whenever the choice changes: chosen in the list, or set.</summary>
    public event Action<int>? SelectedIndexChanged;

    /// <summary>Whether the list of choices is open.</summary>
    public bool IsDropDownOpen => _popup is { IsOpen: true };

    /// <summary>
    /// Opens the list of choices, with focus on the choice made (or the first), as a press does; nothing while it is
    /// open, has no items, is disabled, or isn't in an open window.
    /// </summary>
    public void OpenDropDown()
    {
        if (IsDropDownOpen || _items.Count == 0 || !IsEffectivelyEnabled || Window is not { IsOpen: true } window) return;
        // Focus is on the combo box first, so that it comes back here when the list closes.
        _ = Focus();
        // Taking focus ran the app's handlers, which may have opened the list, emptied it, disabled the combo box or
        // taken it out of the window.
        if (IsDropDownOpen || _items.Count == 0 || !IsEffectivelyEnabled || Window != window || !window.IsOpen) return;
        var list = new ComboBoxList(this, _items, _selectedIndex);
        var popup = window.ShowPopup(list, this, PopupPlacement.Below, takesFocus: true, lightDismiss: true, matchAnchorWidth: true);
        _popup = popup;
        _list = list;
        popup.Closed += _ => OnDropDownClosed(popup, list);
        list.FocusFirst();
        InvalidateVisual();
    }

    /// <summary>Closes the list of choices, if it is open, leaving the choice as it is.</summary>
    public void CloseDropDown() => _popup?.Close();

    /// <summary>The user chose <paramref name="index"/> in the list: it is the choice, and the list closes.</summary>
    internal void Choose(int index)
    {
        SelectedIndex = index;
        CloseDropDown();
    }

    /// <summary>
    /// A list closed: the one open now unless the combo box opened another since (the tree closing a popup tells it
    /// later, see <see cref="Popup.Closed"/>). Its elements go either way.
    /// </summary>
    private void OnDropDownClosed(Popup popup, ComboBoxList list)
    {
        if (ReferenceEquals(_popup, popup))
        {
            _popup = null;
            _list = null;
            InvalidateVisual();
        }
        list.Dispose();
    }

    /// <summary>Shows the choice (or the placeholder) and tells assistive technology.</summary>
    private void ShowChoice()
    {
        _text.Text = SelectedItem ?? _placeholder ?? "";
        _text.IsPlaceholder = _selectedIndex < 0;
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
    }

    protected override void OnDisposed()
    {
        CloseDropDown();
        base.OnDisposed();
    }

    protected override Thickness DefaultPadding
    {
        get
        {
            var padding = Theme.ControlPadding;
            return new Thickness(padding.Left, padding.Top, padding.Right + ChevronRoom, padding.Bottom);
        }
    }

    /// <summary>As wide as the widest of its texts, as tall as its text.</summary>
    protected override Size MeasureOverride(Size available)
    {
        var size = base.MeasureOverride(available);
        return new Size(MathF.Max(size.Width, Widest()), size.Height);
    }

    /// <summary>The width of the widest of the items and the placeholder, measured again only when they, the theme or the fonts change.</summary>
    private float Widest()
    {
        var theme = Theme;
        var fonts = Window?.Fonts;
        if (_widestVersion == _itemsVersion && ReferenceEquals(_widestTheme, theme) && ReferenceEquals(_widestFonts, fonts)) return _widest;
        var widest = _placeholder is { } placeholder ? _text.WidthOf(placeholder) : 0;
        foreach (var item in _items) widest = MathF.Max(widest, _text.WidthOf(item));
        _widest = widest;
        _widestVersion = _itemsVersion;
        _widestTheme = theme;
        _widestFonts = fonts;
        return widest;
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = new CornerRadius(theme.ControlCornerRadius);
        var enabled = IsEffectivelyEnabled;
        var fill = !enabled ? theme.ControlFillDisabled : IsDropDownOpen ? theme.ControlFillPressed : IsPointerOver ? theme.ControlFillHover : theme.ControlFill;
        context.FillRectangle(bounds, fill, radius);
        context.DrawBorder(bounds, 1, _isInvalid ? theme.Error : theme.Border, radius);
        // The chevron, centered in the room at the end.
        var x = bounds.Width - theme.ControlPadding.Right - ((ChevronRoom + ChevronWidth) / 2);
        var y = MathF.Round((bounds.Height - ChevronHeight) / 2);
        using (context.PushTransform(Matrix3x2.CreateTranslation(x, y)))
        {
            context.StrokePath(s_chevron, new StrokeStyle(1.5f, LineCap.Round, LineJoin.Round), enabled ? theme.SecondaryForeground : theme.DisabledForeground);
        }
        if (IsFocusVisible)
        {
            var width = theme.FocusRingWidth;
            var ring = _isInvalid ? theme.Error.WithAlpha(theme.FocusRing.A) : theme.FocusRing;
            context.DrawBorder(bounds.Inflate(width), width, ring, new CornerRadius(radius.TopLeft + width));
        }
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A press opens the list at once, as a pop-up button does; while it is open, a press here only closes it (see <see cref="Popup"/>).</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
        e.Handled = true;
        OpenDropDown();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        var opens = e.Modifiers switch
        {
            KeyModifiers.None => e.Key is Key.Space or Key.Enter or Key.ArrowDown or Key.ArrowUp && !e.IsRepeat,
            KeyModifiers.Alt => e.Key is Key.ArrowDown or Key.ArrowUp,
            _ => false,
        };
        if (!opens) return;
        e.Handled = true;
        OpenDropDown();
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.PopUpButton;

    protected internal override string? AccessibilityValue => SelectedItem;

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        OpenDropDown();
        return true;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Items", ElementDetails.Number(_items.Count));
        details.Add("SelectedIndex", ElementDetails.Number(_selectedIndex));
        if (SelectedItem is { } chosen) details.Add("SelectedItem", ElementDetails.Quote(chosen));
        if (_placeholder is { } placeholder) details.Add("Placeholder", ElementDetails.Quote(placeholder));
        details.Add("IsDropDownOpen", IsDropDownOpen ? "true" : "false");
        details.Add("Invalid", ElementDetails.Bool(IsInvalid));
    }

    /// <summary>
    /// The choice shown, or the placeholder in the secondary foreground. The placeholder's color is the text's, not the
    /// combo box's, so that the list it opens (which takes its foreground from the combo box) isn't drawn in it.
    /// </summary>
    private sealed class ChoiceText : Label
    {
        public bool IsPlaceholder
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                InvalidateVisual();
            }
        }

        protected internal override Brush? ContentForeground => base.ContentForeground ?? (IsPlaceholder ? Theme.SecondaryForeground : null);
    }
}

/// <summary>
/// The list a <see cref="ComboBox"/> opens: its items in a scrolling column on the theme's surface, read as a menu. The
/// root of the popup, made each time the list opens and disposed when it closes.
/// </summary>
internal sealed class ComboBoxList : Element
{
    /// <summary>The tallest the list grows before it scrolls.</summary>
    public const float MaxListHeight = 320;

    private readonly ComboBox _owner;
    private readonly ComboBoxItem[] _rows;
    private int _chosen;

    public ComboBoxList(ComboBox owner, IReadOnlyList<string> items, int chosen)
    {
        _owner = owner;
        _chosen = chosen;
        AccessibilityRole = Platform.AccessibilityRole.Menu;
        // Pressing between the items (or on the scroll bar) leaves focus on the item it is on.
        FocusOnPress = false;
        Padding = new Thickness(4);
        MaxHeight = MaxListHeight;
        Margin = new Thickness(0, 4, 0, 4);
        Shadow = new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 4, 14);
        var column = new StackPanel();
        _rows = new ComboBoxItem[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            _rows[i] = new ComboBoxItem(this, i, items[i]) { IsChosen = i == chosen };
            column.Add(_rows[i]);
        }
        AddChild(new ScrollView(column));
    }

    /// <summary>The item Tab stops at: the one with focus, else the chosen one (or the first).</summary>
    internal int TabStop
    {
        get
        {
            if (Window?.FocusedElement is ComboBoxItem { List: var list, Index: var index } && list == this) return index;
            return Math.Max(0, _chosen);
        }
    }

    /// <summary>Focuses the chosen item, or the first, and scrolls to it.</summary>
    public void FocusFirst() => FocusRow(Math.Max(0, _chosen));

    public void FocusRow(int index)
    {
        if (index < 0 || index >= _rows.Length) return;
        var row = _rows[index];
        _ = row.Focus();
        row.BringIntoView();
    }

    /// <summary>The choice changed while the list is open: the check moves to it.</summary>
    public void ShowChosen(int index)
    {
        _chosen = index;
        for (var i = 0; i < _rows.Length; i++) _rows[i].IsChosen = i == index;
    }

    public int Count => _rows.Length;

    public void Choose(int index) => _owner.Choose(index);

    /// <summary>Rounder than a control, so the shadow it casts rounds with the surface it draws.</summary>
    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius + 2);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = CornerRadius;
        context.FillRectangle(bounds, theme.Surface, radius);
        context.DrawBorder(bounds, 1, theme.Border, radius);
    }

    protected internal override bool HitTestCore(Point point) => true;
}

/// <summary>One of the choices in a <see cref="ComboBoxList"/>: highlighted while it has focus (which the pointer moving onto it gives it), checked while it is the choice made.</summary>
internal sealed class ComboBoxItem : ButtonBase
{
    private const float CheckRoom = 22;
    private static readonly Graphics.Path s_check = new PathBuilder().MoveTo(new Point(0, 3.5f)).LineTo(new Point(3, 6.5f)).LineTo(new Point(8, 0)).Build();

    private bool _isChosen;

    public ComboBoxItem(ComboBoxList list, int index, string text)
    {
        List = list;
        Index = index;
        Content = new Label(text) { MaxLines = 1 };
        PointerEnter += OnPointerEntered;
    }

    public ComboBoxList List { get; }

    public int Index { get; }

    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            if (_isChosen == value) return;
            _isChosen = value;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }
    }

    /// <summary>The pointer moving onto an item moves the highlight (focus) to it, as in a menu.</summary>
    private void OnPointerEntered()
    {
        if (!IsFocused) _ = Focus();
    }

    protected override Thickness DefaultPadding => new(CheckRoom, 4, 12, 4);

    /// <summary>The items are one stop for Tab: the one with focus.</summary>
    protected internal override bool IsTabStop => List.TabStop == Index;

    protected internal override Brush? ContentForeground => base.ContentForeground ?? (IsFocused ? Theme.AccentForeground : null);

    protected override void OnClick()
    {
        base.OnClick();
        List.Choose(Index);
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        int to;
        switch (e.Key)
        {
            case Key.ArrowDown: to = Math.Min(Index + 1, List.Count - 1); break;
            case Key.ArrowUp: to = Math.Max(Index - 1, 0); break;
            case Key.Home: to = 0; break;
            case Key.End: to = List.Count - 1; break;
            default: return;
        }
        e.Handled = true;
        List.FocusRow(to);
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var highlighted = IsFocused;
        if (highlighted) context.FillRectangle(bounds, theme.Accent, new CornerRadius(theme.ControlCornerRadius - 2));
        if (!_isChosen) return;
        var y = MathF.Round((bounds.Height - 6.5f) / 2);
        using (context.PushTransform(Matrix3x2.CreateTranslation(8, y)))
        {
            context.StrokePath(s_check, new StrokeStyle(1.75f, LineCap.Round, LineJoin.Round), highlighted ? theme.AccentForeground : InheritedForeground);
        }
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.MenuItem;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChosen ? AccessibilityStates.Checked : AccessibilityStates.None;
}
