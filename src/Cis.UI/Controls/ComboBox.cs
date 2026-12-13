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
    /// <summary>The room at the end for the chevron, beside the theme's padding: the chevron, and the gap between it and the text.</summary>
    public const float ChevronRoom = 18;

    /// <summary>The tallest the list grows before it scrolls.</summary>
    public const float MaxListHeight = 320;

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
    private Menu? _list;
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
            if (_list is { } list) ShowChosen(list, value);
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
        // A menu of the texts, the choice checked, highlighted as it opens and scrolled to.
        var list = new Menu { MaxHeight = MaxListHeight };
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var item = new MenuItem(_items[i]) { IsChecked = i == _selectedIndex };
            item.Click += () => Choose(index);
            list.Add(item);
        }
        // Told before it opens: opening it moves focus, whose handlers may close it at once.
        list.Closed += _ => OnDropDownClosed(list, window);
        var chosen = _selectedIndex >= 0 ? (MenuItem)list.Entries.GetChild(_selectedIndex) : null;
        var popup = list.Open(this, PopupPlacement.Below, highlightFirst: true, holdsAnchorFocus: true, highlight: chosen, matchAnchorWidth: true);
        if (!popup.IsOpen) return;
        _popup = popup;
        _list = list;
        InvalidateVisual();
    }

    /// <summary>Closes the list of choices, if it is open, leaving the choice as it is.</summary>
    public void CloseDropDown() => _popup?.Close();

    /// <summary>The user chose <paramref name="index"/> in the list (which has closed, focus back here): it is the choice.</summary>
    private void Choose(int index)
    {
        if (index < _items.Count) SelectedIndex = index;
    }

    /// <summary>The choice changed while the list is open: the check moves to it.</summary>
    private static void ShowChosen(Menu list, int index)
    {
        for (var i = 0; i < list.Entries.ChildCount; i++) ((MenuItem)list.Entries.GetChild(i)).IsChecked = i == index;
    }

    /// <summary>
    /// A list closed: the one open now unless the combo box opened another since (the tree closing a popup tells it
    /// later, see <see cref="Popup.Closed"/>). Its elements go either way, once what closed it is done: an item chosen
    /// closes it before it sets the choice.
    /// </summary>
    private void OnDropDownClosed(Menu list, Window window)
    {
        if (ReferenceEquals(_list, list))
        {
            _popup = null;
            _list = null;
            if (!IsDisposed) InvalidateVisual();
        }
        window.Dispatcher.Post(list.Dispose);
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

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    /// <summary>The theme's <see cref="Theme.ControlShadow"/> while enabled: a field sits raised on its surface, as a standard button does.</summary>
    protected override BoxShadow? DefaultShadow => IsEffectivelyEnabled ? Theme.ControlShadow : null;

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = DrawField(context, this, IsDropDownOpen, _isInvalid);
        // The chevron, at the end of its room: the gap is between it and the text, the padding beyond it.
        var x = bounds.Width - theme.ControlPadding.Right - ChevronWidth;
        var y = MathF.Round((bounds.Height - ChevronHeight) / 2);
        using (context.PushTransform(Matrix3x2.CreateTranslation(x, y)))
        {
            context.StrokePath(s_chevron, new StrokeStyle(1.5f, LineCap.Round, LineJoin.Round), IsEffectivelyEnabled ? theme.SecondaryForeground : theme.DisabledForeground);
        }
        DrawFieldFocus(context, this, _isInvalid);
    }

    /// <summary>
    /// Draws a pop-up button's field, as the combo box draws its own: filled as it is disabled, open, under the
    /// pointer or not, and edged in the control border color (the error color while <paramref name="invalid"/>, the
    /// accent while it shows focus, and the lighter border color while disabled).
    /// </summary>
    /// <returns>The field's bounds, in its own coordinates.</returns>
    internal static Rect DrawField(DrawingContext context, Element field, bool open, bool invalid)
    {
        var theme = field.Theme;
        var bounds = new Rect(0, 0, field.Bounds.Width, field.Bounds.Height);
        var radius = new CornerRadius(theme.ControlCornerRadius);
        var enabled = field.IsEffectivelyEnabled;
        context.FillRectangle(bounds, enabled ? theme.ControlFill : theme.ControlFillDisabled, radius);
        if (enabled && (open || field.IsPointerOver)) context.FillRectangle(bounds, open ? theme.ControlFillPressed : theme.ControlFillHover, radius);
        var edge = !enabled ? theme.Border : invalid ? theme.Error : field.IsFocusVisible ? theme.Accent : theme.ControlBorder;
        context.DrawBorder(bounds, 1, edge, radius);
        return bounds;
    }

    /// <summary>Draws a pop-up button's focus ring while it shows focus, in the error color while <paramref name="invalid"/>.</summary>
    internal static void DrawFieldFocus(DrawingContext context, Element field, bool invalid)
    {
        if (!field.IsFocusVisible) return;
        var theme = field.Theme;
        var bounds = new Rect(0, 0, field.Bounds.Width, field.Bounds.Height);
        var width = theme.FocusRingWidth;
        var ring = invalid ? theme.Error.WithAlpha(theme.FocusRing.A) : theme.FocusRing;
        context.DrawBorder(bounds.Inflate(width), width, ring, new CornerRadius(theme.ControlCornerRadius + width));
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
    internal sealed class ChoiceText : Label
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
