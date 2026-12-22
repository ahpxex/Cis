using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// A month of days to choose a date from: the month and year over buttons to the months before and after, the days
/// of the week, and six weeks of days, the chosen one (<see cref="SelectedDate"/>) filled in the accent color and
/// today's in it. Dates outside <see cref="Minimum"/> and <see cref="Maximum"/> can't be chosen (the app may still
/// set one, which then shows chosen). Days, weeks and names are the culture's (<see cref="CultureInfo.CurrentCulture"/>
/// as it is made), the dates Gregorian whatever its calendar.
/// </summary>
/// <remarks>
/// <para>
/// It is one stop for Tab. With focus, as a system calendar does, the arrow keys choose the day before or after, or
/// the same day a week before or after; Page Up and Page Down the same day a month before or after (a year, with
/// Shift); Home and End the first and last day of the week. The month shown follows the date chosen. With no date
/// chosen in the month shown, the keys move from today if it shows, else the month's first day; a ring shows that day
/// while the calendar has focus. Enter or Space, like a press on a day, picks it and tells that the user has
/// (<see cref="DateChosen"/>), which a <see cref="DatePicker"/> closes on.
/// </para>
/// <para>
/// It reads as a group (give it an <see cref="Element.AccessibilityLabel"/>) holding the month's name and a button for
/// each day, named by its whole date, the chosen one selected.
/// </para>
/// </remarks>
public class Calendar : Element
{
    /// <summary>
    /// How wide and tall a day is, in logical units, at the standard text size: it grows with the user's text size as
    /// the day's number does (<see cref="Element.GrowWithText"/>).
    /// </summary>
    public const float DaySize = 32;

    private const int Weeks = 6;
    private const float HeaderGap = 4;

    // DaySize at the user's text size, as last measured.
    private float _daySize = DaySize;

    // The first and last months it can show whole weeks of without leaving the dates there are.
    private static readonly DateOnly s_firstMonth = new(1, 2, 1);
    private static readonly DateOnly s_lastMonth = new(9999, 11, 1);

    private readonly CultureInfo _culture = GregorianCulture(CultureInfo.CurrentCulture);
    private readonly string[] _dayTexts = new string[32];
    private readonly MonthTitle _title = new() { MaxLines = 1, VerticalAlignment = Alignment.Center };
    private readonly MonthButton _previous;
    private readonly MonthButton _next;
    private readonly WeekdayText[] _weekdays = new WeekdayText[7];
    private readonly DayCell[] _days = new DayCell[7 * Weeks];
    private DateOnly _month;
    private DateOnly? _selected;
    private DateOnly? _minimum;
    private DateOnly? _maximum;
    private DayOfWeek _firstDayOfWeek;
    private DateOnly _today;
    private bool _followsToday = true;
    private DispatcherTimer? _midnight;

    public Calendar()
    {
        Focusable = true;
        for (var day = 1; day <= 31; day++) _dayTexts[day] = day.ToString(_culture);
        _firstDayOfWeek = _culture.DateTimeFormat.FirstDayOfWeek;
        _previous = new MonthButton(this, -1, Icons.ChevronLeft, "Previous Month");
        _next = new MonthButton(this, 1, Icons.ChevronRight, "Next Month");
        AddChild(_title);
        AddChild(_previous);
        AddChild(_next);
        for (var i = 0; i < _weekdays.Length; i++)
        {
            _weekdays[i] = new WeekdayText { MaxLines = 1, IsAccessibilityHidden = true, HorizontalAlignment = Alignment.Center };
            AddChild(_weekdays[i]);
        }
        for (var i = 0; i < _days.Length; i++)
        {
            _days[i] = new DayCell(this);
            AddChild(_days[i]);
        }
        _today = Today(TimeProvider.System);
        ShowWeekdays();
        ShowMonth(new DateOnly(_today.Year, _today.Month, 1));
    }

    /// <summary>The date chosen, or null for none. Set, the month it is in shows.</summary>
    public DateOnly? SelectedDate
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            if (value is { } date)
            {
                _followsToday = false;
                ShowMonth(MonthOf(date));
            }
            else
            {
                ShowSelection();
            }
            SelectedDateChanged?.Invoke(value);
        }
    }

    /// <summary>
    /// The first day of the month shown: today's until a date is chosen or a month shown, by the user or the app; set to
    /// any day, its month shows.
    /// </summary>
    public DateOnly DisplayMonth
    {
        get => _month;
        set
        {
            _followsToday = false;
            ShowMonth(MonthOf(value));
        }
    }

    /// <summary>The earliest date that can be chosen; null (the default) for no bound.</summary>
    public DateOnly? Minimum
    {
        get => _minimum;
        set
        {
            if (_minimum == value) return;
            _minimum = value;
            ShowMonth(_month, force: true);
        }
    }

    /// <summary>The latest date that can be chosen; null (the default) for no bound.</summary>
    public DateOnly? Maximum
    {
        get => _maximum;
        set
        {
            if (_maximum == value) return;
            _maximum = value;
            ShowMonth(_month, force: true);
        }
    }

    /// <summary>The day the weeks start on: the culture's by default.</summary>
    public DayOfWeek FirstDayOfWeek
    {
        get => _firstDayOfWeek;
        set
        {
            if (_firstDayOfWeek == value) return;
            _firstDayOfWeek = value;
            ShowWeekdays();
            ShowMonth(_month, force: true);
        }
    }

    /// <summary>Raised with <see cref="SelectedDate"/> whenever it changes, by the user or by the app.</summary>
    public event Action<DateOnly?>? SelectedDateChanged;

    /// <summary>
    /// Raised when the user picks a date: a press on a day, or Enter or Space; after <see cref="SelectedDate"/> is it.
    /// </summary>
    public event Action<DateOnly>? DateChosen;

    /// <summary>Whether <paramref name="date"/> can be chosen: within the bounds.</summary>
    public bool CanChoose(DateOnly date) => !(date < _minimum) && !(date > _maximum);

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>
    /// <paramref name="culture"/>, writing dates in the Gregorian calendar the days are laid out in (and
    /// <see cref="DateOnly"/> counts in), where its own calendar is another (Hijri, Persian, Thai Buddhist): its names
    /// for the Gregorian months and days, which every culture has.
    /// </summary>
    internal static CultureInfo GregorianCulture(CultureInfo culture)
    {
        if (culture.Calendar is GregorianCalendar) return culture;
        foreach (var calendar in culture.OptionalCalendars)
        {
            if (calendar is not GregorianCalendar) continue;
            var gregorian = (CultureInfo)culture.Clone();
            gregorian.DateTimeFormat.Calendar = calendar;
            return CultureInfo.ReadOnly(gregorian);
        }
        return CultureInfo.InvariantCulture;
    }

    /// <summary>
    /// The day the keys move from and Enter picks, ringed while the calendar shows focus: the date chosen if it
    /// shows, else today if it shows, else the month's first day.
    /// </summary>
    private DateOnly KeyDay => _selected is { } chosen && MonthOf(chosen) == _month ? chosen : MonthOf(_today) == _month ? _today : _month;

    /// <summary>Today, by <paramref name="time"/>: the window's clock once it opens, the system's before.</summary>
    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private void ShowWeekdays()
    {
        var names = _culture.DateTimeFormat.ShortestDayNames;
        for (var i = 0; i < 7; i++) _weekdays[i].Text = names[((int)_firstDayOfWeek + i) % 7];
    }

    /// <summary>Shows the month <paramref name="month"/> starts, its weeks from the first day of the week.</summary>
    private void ShowMonth(DateOnly month, bool force = false)
    {
        month = month < s_firstMonth ? s_firstMonth : month > s_lastMonth ? s_lastMonth : month;
        if (month == _month && !force && _days[0].Date != default)
        {
            ShowSelection();
            return;
        }
        var changed = month != _month;
        _month = month;
        if (changed || _title.Text.Length == 0) _title.Text = month.ToString(_culture.DateTimeFormat.YearMonthPattern, _culture);
        var start = month.AddDays(-(((int)month.DayOfWeek - (int)_firstDayOfWeek + 7) % 7));
        for (var i = 0; i < _days.Length; i++)
        {
            var date = start.AddDays(i);
            _days[i].Show(date, _dayTexts[date.Day], date.Month == month.Month, CanChoose(date), date == _today);
        }
        _previous.IsEnabled = month > s_firstMonth && !(month.AddDays(-1) < _minimum);
        _next.IsEnabled = month < s_lastMonth && !(month.AddMonths(1) > _maximum);
        ShowSelection();
        if (changed) NotifyAccessibilityChanged(AccessibilityChanges.Label);
    }

    private void ShowSelection()
    {
        var keyDay = KeyDay;
        foreach (var day in _days)
        {
            day.IsSelected = day.Date == _selected;
            day.IsKeyDay = day.Date == keyDay;
        }
    }

    /// <summary>Chooses <paramref name="date"/> as the user does, if it can be chosen; a pick also tells <see cref="DateChosen"/>.</summary>
    private void Choose(DateOnly date, bool picked)
    {
        if (!CanChoose(date)) return;
        SelectedDate = date;
        if (picked && _selected == date) DateChosen?.Invoke(date);
    }

    /// <summary>Shows the month <paramref name="months"/> from the one shown.</summary>
    private void Page(int months)
    {
        if (months < 0 ? _month > s_firstMonth : _month < s_lastMonth) DisplayMonth = _month.AddMonths(months);
        else _followsToday = false;
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        var shift = e.Modifiers == KeyModifiers.Shift;
        if (e.Modifiers != KeyModifiers.None && !(shift && e.Key is Key.PageUp or Key.PageDown)) return;
        var from = KeyDay;
        DateOnly? to;
        try
        {
            to = e.Key switch
            {
                Key.ArrowLeft => from.AddDays(-1),
                Key.ArrowRight => from.AddDays(1),
                Key.ArrowUp => from.AddDays(-7),
                Key.ArrowDown => from.AddDays(7),
                Key.PageUp => from.AddMonths(shift ? -12 : -1),
                Key.PageDown => from.AddMonths(shift ? 12 : 1),
                Key.Home => from.AddDays(-(((int)from.DayOfWeek - (int)_firstDayOfWeek + 7) % 7)),
                Key.End => from.AddDays(6 - (((int)from.DayOfWeek - (int)_firstDayOfWeek + 7) % 7)),
                _ => null,
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            // Past the first or last date there is.
            e.Handled = true;
            return;
        }
        if (to is { } date)
        {
            e.Handled = true;
            // Kept within the bounds, as far as they let it go.
            if (date < _minimum) date = _minimum.Value;
            if (date > _maximum) date = _maximum.Value;
            Choose(date, picked: false);
            return;
        }
        if (e.Key is Key.Enter or Key.Space && CanChoose(from))
        {
            e.Handled = true;
            Choose(from, picked: true);
        }
    }

    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        InvalidateVisualTree();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        InvalidateVisualTree();
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        // Today by the window's clock, which it knows once it opens, and again each midnight.
        var window = Window!;
        window.WhenOpened(dispatcher =>
        {
            // Attached again before the window opened, it was asked twice.
            if (Window != window || _midnight is not null) return;
            _midnight = dispatcher.CreateTimer(OnMidnight);
            OnMidnight();
        });
    }

    protected override void OnDetached()
    {
        _midnight?.Dispose();
        _midnight = null;
        base.OnDetached();
    }

    /// <summary>Shows today as the window's clock has it, and waits for the next day.</summary>
    private void OnMidnight()
    {
        if (_midnight is not { } timer || Window is not { } window) return;
        var time = window.Dispatcher.Time;
        var now = time.GetLocalNow();
        var today = DateOnly.FromDateTime(now.DateTime);
        if (today != _today)
        {
            _today = today;
            ShowMonth(_followsToday ? MonthOf(today) : _month, force: true);
        }
        var midnight = now.Date.AddDays(1);
        var until = new DateTimeOffset(midnight, time.LocalTimeZone.GetUtcOffset(midnight)) - now;
        timer.Start(until > TimeSpan.FromSeconds(1) ? until : TimeSpan.FromSeconds(1));
    }

    // ---- layout ----------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        _daySize = GrowWithText(DaySize);
        var width = 7 * _daySize;
        _previous.Measure(new Size(_daySize, _daySize));
        _next.Measure(new Size(_daySize, _daySize));
        var buttons = _previous.DesiredSize.Width + _next.DesiredSize.Width;
        _title.Measure(new Size(MathF.Max(0, width - buttons), float.PositiveInfinity));
        var header = MathF.Max(_title.DesiredSize.Height, _previous.DesiredSize.Height);
        var weekday = 0f;
        foreach (var name in _weekdays)
        {
            name.Measure(new Size(_daySize, float.PositiveInfinity));
            weekday = MathF.Max(weekday, name.DesiredSize.Height);
        }
        foreach (var day in _days) day.Measure(new Size(_daySize, _daySize));
        return new Size(width, header + HeaderGap + weekday + (Weeks * _daySize));
    }

    protected override void ArrangeOverride(Rect content)
    {
        var x = content.X + MathF.Max(0, MathF.Round((content.Width - (7 * _daySize)) / 2));
        var y = content.Y;
        var next = _next.DesiredSize;
        var previous = _previous.DesiredSize;
        var header = MathF.Max(_title.DesiredSize.Height, previous.Height);
        _next.Arrange(new Rect(x + (7 * _daySize) - next.Width, y + MathF.Round((header - next.Height) / 2), next.Width, next.Height));
        _previous.Arrange(new Rect(x + (7 * _daySize) - next.Width - previous.Width, y + MathF.Round((header - previous.Height) / 2), previous.Width, previous.Height));
        // The title lines up with the first day's number.
        var titleX = x + 6;
        _title.Arrange(new Rect(titleX, y, MathF.Max(0, x + (7 * _daySize) - next.Width - previous.Width - titleX), header));
        y += header + HeaderGap;
        var weekday = 0f;
        foreach (var name in _weekdays) weekday = MathF.Max(weekday, name.DesiredSize.Height);
        for (var i = 0; i < 7; i++) _weekdays[i].Arrange(new Rect(x + (i * _daySize), y, _daySize, weekday));
        y += weekday;
        for (var i = 0; i < _days.Length; i++) _days[i].Arrange(new Rect(x + (i % 7 * _daySize), y + (i / 7 * _daySize), _daySize, _daySize));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    /// <summary>The day the arrows move from: the one <see cref="KeyDay"/> says.</summary>
    protected internal override Element? AccessibilityFocusedItem => Array.Find(_days, static day => day.IsKeyDay);

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Month", ElementDetails.Quote(_title.Text));
        details.Add("Selected", _selected is { } date ? ElementDetails.Quote(date.ToString("O", CultureInfo.InvariantCulture)) : "none");
    }

    /// <summary>The month's name and year, in semibold.</summary>
    private sealed class MonthTitle : Label
    {
        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }

    /// <summary>A day of the week's name over its column, small and in the secondary color.</summary>
    private sealed class WeekdayText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;

        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;
    }

    /// <summary>A button to the month before or after: not a stop for Tab (Page Up and Page Down do the same), leaving focus where it is.</summary>
    private sealed class MonthButton : Button
    {
        private readonly Calendar _calendar;
        private readonly int _months;

        public MonthButton(Calendar calendar, int months, VectorIcon icon, string label)
            : base(new Icon { Source = icon, Size = 16 })
        {
            _calendar = calendar;
            _months = months;
            Style = ButtonStyle.Borderless;
            FocusOnPress = false;
            AccessibilityLabel = label;
        }

        protected override void OnClick()
        {
            _calendar.Page(_months);
            base.OnClick();
        }

        protected override Thickness DefaultPadding => new(6);

        protected internal override bool IsTabStop => false;

        protected internal override Brush? ContentForeground => Foreground ?? (IsEffectivelyEnabled ? Theme.SecondaryForeground : null);
    }

    /// <summary>
    /// A day: its number, filled in the accent color while chosen, in the accent color if it is today, the secondary
    /// color outside the month and the disabled one outside the bounds. It reads as a button named by its whole date.
    /// </summary>
    private sealed class DayCell : Element
    {
        private readonly Calendar _calendar;
        private readonly Label _number = new() { MaxLines = 1, HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };
        private bool _inMonth;
        private bool _isToday;
        private bool _isSelected;
        private bool _isKeyDay;

        public DayCell(Calendar calendar)
        {
            _calendar = calendar;
            AddChild(_number);
        }

        public DateOnly Date { get; private set; }

        /// <summary>Whether it is the day the keys move from, ringed while the calendar shows focus.</summary>
        public bool IsKeyDay
        {
            get => _isKeyDay;
            set
            {
                if (_isKeyDay == value) return;
                _isKeyDay = value;
                InvalidateVisualTree();
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                IsAccessibilitySelected = value;
                InvalidateVisualTree();
            }
        }

        public void Show(DateOnly date, string number, bool inMonth, bool canChoose, bool isToday)
        {
            var changed = date != Date;
            Date = date;
            _number.Text = number;
            _inMonth = inMonth;
            _isToday = isToday;
            IsEnabled = canChoose;
            InvalidateVisualTree();
            if (changed) NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }

        protected internal override Brush? ContentForeground =>
            base.ContentForeground ?? (_isSelected ? Theme.AccentForeground
                : !IsEffectivelyEnabled ? null
                : _isToday ? Theme.Accent
                : !_inMonth ? Theme.SecondaryForeground
                : null);

        /// <summary>A chosen day that can't be chosen any more fades with its circle.</summary>
        protected internal override Brush? DisabledContentForeground => _isSelected ? Theme.Disabled(Theme.AccentForeground) : null;

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            // The circle leaves room around it for the focus ring, drawn outside it as a field's is.
            var width = theme.FocusRingWidth;
            var circle = new Rect(width + 1, width + 1, Bounds.Width - (2 * (width + 1)), Bounds.Height - (2 * (width + 1)));
            var round = new CornerRadius(circle.Width / 2);
            if (_isSelected) context.FillRectangle(circle, IsEffectivelyEnabled ? theme.Accent : theme.Disabled(theme.Accent), round);
            else if (IsPointerOver && IsEffectivelyEnabled) context.FillRectangle(circle, theme.ControlFillHover, round);
            if (_isKeyDay && _calendar.IsFocusVisible) context.DrawFocusRing(theme, circle, round);
        }

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override bool UsesPresses => true;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary || !IsEffectivelyEnabled) return;
            e.Handled = true;
            _calendar.Choose(Date, picked: true);
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Button;

        protected internal override string? DefaultAccessibilityLabel => Date.ToString(_calendar._culture.DateTimeFormat.LongDatePattern, _calendar._culture);

        protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Press;

        protected internal override bool OnAccessibilityAction(AccessibilityActions action)
        {
            if (action != AccessibilityActions.Press || !IsEffectivelyEnabled) return false;
            _calendar.Choose(Date, picked: true);
            return true;
        }
    }
}
