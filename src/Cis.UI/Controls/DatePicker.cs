using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A field showing a date (<see cref="SelectedDate"/>) in the culture's short form, which opens a
/// <see cref="Calendar"/> to choose another from: a pop-up button with a calendar icon at its end.
/// </summary>
/// <remarks>
/// <para>
/// A press, Space, Enter or Up or Down opens the calendar in a <see cref="Popover"/> below it (above where there is
/// more room), showing the date's month, with focus in it. There the calendar's keys move through the days, and Enter,
/// Space or a press on a day chooses it and closes the calendar; Escape, a press outside or turning to another window
/// closes it with the date as it was. Focus comes back to the field, and to the app it never left it, as with a
/// <see cref="ComboBox"/>'s list.
/// </para>
/// <para>
/// It is as wide as the longest date and its <see cref="Placeholder"/>, so it doesn't change width as the date changes.
/// With no date it shows the placeholder, in the theme's secondary foreground. It reads as a pop-up button whose value is
/// the whole date; give it an <see cref="Element.AccessibilityLabel"/> saying what the date is for.
/// </para>
/// </remarks>
public class DatePicker : Element
{
    /// <summary>The room at the end for the icon, beside the theme's padding.</summary>
    public const float IconRoom = 22;

    private const float IconSize = 14;

    // A date as long as dates get in the short form: two-digit days and months.
    private static readonly DateOnly s_longest = new(2000, 12, 28);

    private readonly CultureInfo _culture = Calendar.GregorianCulture(CultureInfo.CurrentCulture);
    private readonly ComboBox.ChoiceText _text = new() { MaxLines = 1, IsAccessibilityHidden = true, IsPlaceholder = true };
    private readonly FieldIcon _icon = new(new Icon { Source = Icons.Calendar, Size = IconSize }) { IsAccessibilityHidden = true };
    private DateOnly? _selected;
    private DateOnly? _minimum;
    private DateOnly? _maximum;
    private DayOfWeek? _firstDayOfWeek;
    private string? _placeholder;
    private bool _isInvalid;
    private Popup? _popup;
    private Popover? _popover;
    // The widest text, and what it was measured for.
    private float _widest;
    private string? _widestPlaceholder;
    private Theme? _widestTheme;
    private Text.FontLibrary? _widestFonts;

    public DatePicker()
    {
        Focusable = true;
        AddChild(_text);
        AddChild(_icon);
        ShowDate();
    }

    /// <summary>The date, or null for none. Setting it while the calendar is open shows it there.</summary>
    public DateOnly? SelectedDate
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            if (_popover?.Calendar is { } calendar) calendar.SelectedDate = value;
            ShowDate();
            SelectedDateChanged?.Invoke(value);
        }
    }

    /// <summary>The earliest date the calendar lets the user choose; null (the default) for no bound.</summary>
    public DateOnly? Minimum
    {
        get => _minimum;
        set
        {
            if (_minimum == value) return;
            _minimum = value;
            if (_popover?.Calendar is { } calendar) calendar.Minimum = value;
        }
    }

    /// <summary>The latest date the calendar lets the user choose; null (the default) for no bound.</summary>
    public DateOnly? Maximum
    {
        get => _maximum;
        set
        {
            if (_maximum == value) return;
            _maximum = value;
            if (_popover?.Calendar is { } calendar) calendar.Maximum = value;
        }
    }

    /// <summary>The day the calendar's weeks start on; null (the default) for the culture's.</summary>
    public DayOfWeek? FirstDayOfWeek
    {
        get => _firstDayOfWeek;
        set
        {
            if (_firstDayOfWeek == value) return;
            _firstDayOfWeek = value;
            if (_popover?.Calendar is { } calendar) calendar.FirstDayOfWeek = value ?? _culture.DateTimeFormat.FirstDayOfWeek;
        }
    }

    /// <summary>What it shows while there is no date ("Choose a date"); nothing while null.</summary>
    public string? Placeholder
    {
        get => _placeholder;
        set
        {
            if (_placeholder == value) return;
            _placeholder = value;
            InvalidateMeasure();
            ShowDate();
        }
    }

    /// <summary>
    /// Whether the date isn't acceptable (a form found it wrong, or missing): the border, and the focus ring, are drawn
    /// in the theme's <see cref="Theme.Error"/>, as a <see cref="ComboBox"/>'s are. Saying why is the app's.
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

    /// <summary>Raised with the new date whenever it changes: chosen in the calendar, or set.</summary>
    public event Action<DateOnly?>? SelectedDateChanged;

    /// <summary>Whether the calendar is open.</summary>
    public bool IsDropDownOpen => _popup is { IsOpen: true };

    /// <summary>
    /// Opens the calendar, with focus in it, as a press does; nothing while it is open, is disabled, or isn't in an open
    /// window.
    /// </summary>
    public void OpenDropDown()
    {
        if (IsDropDownOpen || !IsEffectivelyEnabled || Window is not { IsOpen: true } window) return;
        // Focus is on the field first, so that it comes back here when the calendar closes.
        _ = Focus();
        // Taking focus ran the app's handlers, which may have opened it, disabled the field or taken it out of the
        // window.
        if (IsDropDownOpen || !IsEffectivelyEnabled || Window != window || !window.IsOpen) return;
        var calendar = new Calendar { Minimum = _minimum, Maximum = _maximum, SelectedDate = _selected };
        if (_firstDayOfWeek is { } first) calendar.FirstDayOfWeek = first;
        calendar.DateChosen += date => Choose(calendar, date);
        var popover = new Popover(calendar) { Padding = new Thickness(10), AccessibilityLabel = AccessibilityLabel };
        var popup = window.ShowPopup(popover, this, PopupPlacement.Below, takesFocus: true, holdsAnchorFocus: true, gap: Popover.Gap);
        // Told before focus moves in: its handlers may close it at once.
        popup.Closed += _ => OnDropDownClosed(popover, window);
        if (!popup.IsOpen) return;
        _popup = popup;
        _popover = popover;
        InvalidateVisual();
        _ = calendar.Focus();
    }

    /// <summary>Closes the calendar, if it is open, leaving the date as it is.</summary>
    public void CloseDropDown() => _popup?.Close();

    /// <summary>The user picked <paramref name="date"/> in the calendar: it closes, focus back here, then the date is it.</summary>
    private void Choose(Calendar calendar, DateOnly date)
    {
        if (!ReferenceEquals(_popover?.Calendar, calendar) || Window is not { } window) return;
        CloseDropDown();
        // The app's handlers of the new date run with focus back here.
        window.SettleModalFocus();
        SelectedDate = date;
    }

    /// <summary>
    /// A calendar closed: the one open now unless the field opened another since (the tree closing a popup tells it
    /// later, see <see cref="Popup.Closed"/>). Its elements go either way, once what closed it is done.
    /// </summary>
    private void OnDropDownClosed(Popover popover, Window window)
    {
        if (ReferenceEquals(_popover, popover))
        {
            _popup = null;
            _popover = null;
            if (!IsDisposed) InvalidateVisual();
        }
        window.Dispatcher.Post(popover.Dispose);
    }

    /// <summary>Shows the date (or the placeholder) and tells assistive technology.</summary>
    private void ShowDate()
    {
        _text.Text = _selected is { } date ? Format(date) : _placeholder ?? "";
        _text.IsPlaceholder = _selected is null;
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
    }

    private string Format(DateOnly date) => date.ToString(_culture.DateTimeFormat.ShortDatePattern, _culture);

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
            return new Thickness(padding.Left, padding.Top, padding.Right + IconRoom, padding.Bottom);
        }
    }

    /// <summary>As wide as the longest date and the placeholder, as tall as its text.</summary>
    protected override Size MeasureOverride(Size available)
    {
        _text.Measure(available);
        _icon.Measure(new Size(IconSize, IconSize));
        return new Size(MathF.Max(_text.DesiredSize.Width, Widest()), MathF.Max(_text.DesiredSize.Height, IconSize));
    }

    protected override void ArrangeOverride(Rect content)
    {
        _text.Arrange(content);
        // The icon, centered in the room at the end.
        var x = content.Right + Padding.Right - Theme.ControlPadding.Right - ((IconRoom + IconSize) / 2);
        _icon.Arrange(new Rect(MathF.Round(x), content.Y + MathF.Round((content.Height - IconSize) / 2), IconSize, IconSize));
    }

    /// <summary>The width of the longest date and the placeholder, measured again only when the placeholder, the theme or the fonts change.</summary>
    private float Widest()
    {
        var theme = Theme;
        var fonts = Window?.Fonts;
        if (_widestPlaceholder == _placeholder && ReferenceEquals(_widestTheme, theme) && ReferenceEquals(_widestFonts, fonts)) return _widest;
        var widest = _text.WidthOf(Format(s_longest));
        if (_placeholder is { } placeholder) widest = MathF.Max(widest, _text.WidthOf(placeholder));
        _widest = widest;
        _widestPlaceholder = _placeholder;
        _widestTheme = theme;
        _widestFonts = fonts;
        return widest;
    }

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    /// <summary>The theme's <see cref="Theme.ControlShadow"/> while enabled: a field sits raised on its surface, as a standard button does.</summary>
    protected override BoxShadow? DefaultShadow => IsEffectivelyEnabled ? Theme.ControlShadow : null;

    protected override void OnRender(DrawingContext context)
    {
        _ = ComboBox.DrawField(context, this, IsDropDownOpen, _isInvalid);
        ComboBox.DrawFieldFocus(context, this, _isInvalid);
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A press opens the calendar at once; while it is open, a press here only closes it (see <see cref="Popup"/>).</summary>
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

    protected internal override string? AccessibilityValue =>
        _selected is { } date ? date.ToString(_culture.DateTimeFormat.LongDatePattern, _culture) : null;

    protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        if (action != AccessibilityActions.Press) return false;
        OpenDropDown();
        return true;
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("SelectedDate", _selected is { } date ? ElementDetails.Quote(date.ToString("O", CultureInfo.InvariantCulture)) : "none");
        if (_placeholder is { } placeholder) details.Add("Placeholder", ElementDetails.Quote(placeholder));
        details.Add("IsDropDownOpen", IsDropDownOpen ? "true" : "false");
        details.Add("Invalid", ElementDetails.Bool(IsInvalid));
    }

    /// <summary>Holds the calendar icon at the end, in the secondary color (the disabled one while the field is).</summary>
    private sealed class FieldIcon(Icon icon) : Box(icon)
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? (IsEffectivelyEnabled ? Theme.SecondaryForeground : null);
    }

    /// <summary>The popover holding the calendar.</summary>
    private sealed class Popover : UI.Popover
    {
        public Popover(Calendar calendar)
        {
            Calendar = calendar;
            Add(calendar);
        }

        public Calendar Calendar { get; }
    }
}
