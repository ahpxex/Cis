using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A field holding a time of day (<see cref="SelectedTime"/>) in the culture's form, its parts (the hour, the minutes,
/// the seconds if <see cref="ShowsSeconds"/>, and AM or PM where the culture counts hours to twelve) each changed on
/// its own, as a system's time field is.
/// </summary>
/// <remarks>
/// <para>
/// It is one stop for Tab, on the part last used. With focus, Left and Right move between the parts, Up and Down step
/// the one with focus (round from its last value to its first, leaving the others as they are), and digits type it:
/// once no further digit could follow, focus moves to the next part. A or P (or the first letter of the culture's own
/// words for them) choose AM or PM. A press on a part gives it focus. Every change is the time at once.
/// </para>
/// <para>
/// With no time, the parts show dashes in the theme's secondary foreground; changing one starts from midnight. It is as
/// wide as its widest time, so it doesn't change width as the time changes. It reads as a group (give it an
/// <see cref="Element.AccessibilityLabel"/>) of spin buttons named Hour, Minute, Second and AM/PM, each read by its
/// value and stepped by assistive technology.
/// </para>
/// </remarks>
public class TimePicker : Element
{
    /// <summary>The room on each side of a part, inside the highlight that shows it has focus.</summary>
    public const float PartPadding = 2;

    private static readonly string[] s_numbers = MakeNumbers("D1");
    private static readonly string[] s_padded = MakeNumbers("D2");
    // Two of each digit: the widest of these is as wide as two digits get.
    private static readonly string[] s_doubled = ["00", "11", "22", "33", "44", "55", "66", "77", "88", "99"];

    private readonly CultureInfo _culture = Calendar.GregorianCulture(CultureInfo.CurrentCulture);
    private readonly List<Part> _parts = new();
    private TimeOnly? _time;
    private bool _showsSeconds;
    private int _minuteIncrement = 1;
    private bool _isInvalid;
    private bool _twelveHours;
    private Part? _current;
    // Digits typed into the current part so far, or -1.
    private int _typed = -1;

    public TimePicker()
    {
        Build();
    }

    /// <summary>The time, or null for none. Seconds are kept as given whether they show or not.</summary>
    public TimeOnly? SelectedTime
    {
        get => _time;
        set
        {
            if (_time == value) return;
            _time = value;
            ShowTime();
            SelectedTimeChanged?.Invoke(value);
        }
    }

    /// <summary>Whether it shows the seconds as a part of their own (the culture's long time form); false by default.</summary>
    public bool ShowsSeconds
    {
        get => _showsSeconds;
        set
        {
            if (_showsSeconds == value) return;
            _showsSeconds = value;
            Build();
        }
    }

    /// <summary>How far Up and Down step the minutes, from 1 (the default) to 30: steps land on its multiples.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is less than 1 or more than 30.</exception>
    public int MinuteIncrement
    {
        get => _minuteIncrement;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 30);
            _minuteIncrement = value;
        }
    }

    /// <summary>
    /// Whether the time isn't acceptable (a form found it wrong, or missing): the border, and the focus ring, are drawn
    /// in the theme's <see cref="Theme.Error"/>, as a <see cref="TextBox"/>'s are. Saying why is the app's.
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

    /// <summary>Raised with the new time whenever it changes: by the user, or set.</summary>
    public event Action<TimeOnly?>? SelectedTimeChanged;

    private static string[] MakeNumbers(string format)
    {
        var numbers = new string[60];
        for (var i = 0; i < numbers.Length; i++) numbers[i] = i.ToString(format, CultureInfo.InvariantCulture);
        return numbers;
    }

    /// <summary>Makes the parts and what stands between them from the culture's time form.</summary>
    private void Build()
    {
        var focused = _current?.IsFocused == true;
        while (ChildCount > 0)
        {
            var child = GetChild(ChildCount - 1);
            child.Dispose();
        }
        _parts.Clear();
        _current = null;
        _typed = -1;
        var format = _culture.DateTimeFormat;
        var pattern = _showsSeconds ? format.LongTimePattern : format.ShortTimePattern;
        var hasPeriod = format.AMDesignator.Length > 0 && format.PMDesignator.Length > 0;
        _twelveHours = hasPeriod && pattern.Contains('h', StringComparison.Ordinal) && pattern.Contains('t', StringComparison.Ordinal);
        var literal = new System.Text.StringBuilder();
        var seen = new HashSet<PartKind>();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            PartKind? kind = c switch
            {
                'h' or 'H' => PartKind.Hour,
                'm' => PartKind.Minute,
                's' => PartKind.Second,
                't' => hasPeriod && _twelveHours ? PartKind.Period : null,
                _ => null,
            };
            if (kind is { } k)
            {
                var run = 1;
                while (i + run < pattern.Length && pattern[i + run] == c) run++;
                i += run - 1;
                // Seconds only where asked for; each part once.
                if ((k == PartKind.Second && !_showsSeconds) || !seen.Add(k)) continue;
                AddLiteral(literal);
                var part = new Part(this, k, padded: run > 1 || k is PartKind.Minute or PartKind.Second);
                AddChild(part);
                _parts.Add(part);
                continue;
            }
            // A designator the culture has no words for.
            if (c == 't') continue;
            if (c is '\'' or '"')
            {
                var end = pattern.IndexOf(c, i + 1);
                if (end < 0) end = pattern.Length;
                literal.Append(pattern, i + 1, end - i - 1);
                i = end;
                continue;
            }
            if (c == '\\' && i + 1 < pattern.Length)
            {
                literal.Append(pattern[++i]);
                continue;
            }
            literal.Append(c);
        }
        // What follows the last part (a space before a missing designator) isn't shown.
        literal.Clear();
        if (!seen.Contains(PartKind.Hour) || !seen.Contains(PartKind.Minute)) RebuildPlain();
        _current = _parts[0];
        ShowTime();
        if (focused) _ = _current.Focus();
    }

    /// <summary>A form without an hour or minutes (it can't be the culture's): hours and minutes, as ISO 8601 writes them.</summary>
    private void RebuildPlain()
    {
        while (ChildCount > 0) GetChild(ChildCount - 1).Dispose();
        _parts.Clear();
        _twelveHours = false;
        AddChild(new Part(this, PartKind.Hour, padded: true));
        AddChild(new Separator { Text = ":" });
        AddChild(new Part(this, PartKind.Minute, padded: true));
        if (_showsSeconds)
        {
            AddChild(new Separator { Text = ":" });
            AddChild(new Part(this, PartKind.Second, padded: true));
        }
        for (var i = 0; i < ChildCount; i++)
        {
            if (GetChild(i) is Part part) _parts.Add(part);
        }
    }

    private void AddLiteral(System.Text.StringBuilder literal)
    {
        // Between parts only: what comes before the first one isn't a separator.
        if (literal.Length > 0 && _parts.Count > 0) AddChild(new Separator { Text = literal.ToString() });
        literal.Clear();
    }

    private void ShowTime()
    {
        foreach (var part in _parts) part.Show();
    }

    /// <summary>The part's number in <paramref name="time"/>: 1 to 12 for a twelve-hour hour, 0 or 1 for AM or PM.</summary>
    private int ValueOf(PartKind kind, TimeOnly time) => kind switch
    {
        PartKind.Hour => _twelveHours ? (time.Hour % 12 == 0 ? 12 : time.Hour % 12) : time.Hour,
        PartKind.Minute => time.Minute,
        PartKind.Second => time.Second,
        _ => time.Hour >= 12 ? 1 : 0,
    };

    private (int Least, int Most) RangeOf(PartKind kind) => kind switch
    {
        PartKind.Hour => _twelveHours ? (1, 12) : (0, 23),
        PartKind.Minute or PartKind.Second => (0, 59),
        _ => (0, 1),
    };

    /// <summary><paramref name="time"/> with the part set to <paramref name="value"/>, the others as they are.</summary>
    private TimeOnly With(PartKind kind, int value, TimeOnly time) => kind switch
    {
        PartKind.Hour => new TimeOnly(_twelveHours ? (value % 12) + (time.Hour >= 12 ? 12 : 0) : value, time.Minute, time.Second),
        PartKind.Minute => new TimeOnly(time.Hour, value, time.Second),
        PartKind.Second => new TimeOnly(time.Hour, time.Minute, value),
        _ => new TimeOnly((time.Hour % 12) + (value == 1 ? 12 : 0), time.Minute, time.Second),
    };

    /// <summary>The part's text: its number (two digits where the form pads it), AM or PM, or dashes with no time.</summary>
    private string TextOf(Part part, bool forReading)
    {
        if (_time is not { } time) return forReading ? "" : "--";
        var value = ValueOf(part.Kind, time);
        if (part.Kind == PartKind.Period) return value == 1 ? _culture.DateTimeFormat.PMDesignator : _culture.DateTimeFormat.AMDesignator;
        return forReading || !part.Padded ? s_numbers[value] : s_padded[value];
    }

    /// <summary>Steps the part up or down by one (the minutes by <see cref="MinuteIncrement"/>, to its multiples), round from one end to the other.</summary>
    private void Step(Part part, int direction)
    {
        _typed = -1;
        var time = _time ?? TimeOnly.MinValue;
        var (least, most) = RangeOf(part.Kind);
        var value = ValueOf(part.Kind, time);
        var step = part.Kind == PartKind.Minute ? _minuteIncrement : 1;
        int next;
        if (step > 1)
        {
            var last = most / step * step;
            next = direction > 0 ? (value / step * step) + step : value % step == 0 ? value - step : value / step * step;
            if (next > last) next = least;
            else if (next < least) next = last;
        }
        else
        {
            next = value + direction;
            if (next > most) next = least;
            else if (next < least) next = most;
        }
        SelectedTime = With(part.Kind, next, time);
    }

    /// <summary>A digit typed into the part: with the digits before it, the part's number if it can be; on to the next part once no digit could follow.</summary>
    private void Type(Part part, int digit)
    {
        var (least, most) = RangeOf(part.Kind);
        var value = _typed >= 0 ? (_typed * 10) + digit : -1;
        if (value < least || value > most)
        {
            // A first digit: on its own, or starting again after digits that can't take it.
            value = digit;
            _typed = -1;
        }
        else
        {
            _typed = -1;
            Set(part, value);
            Next(part);
            return;
        }
        if (value * 10 > most)
        {
            if (value >= least) Set(part, value);
            Next(part);
            return;
        }
        if (value >= least) Set(part, value);
        _typed = value;
    }

    private void Set(Part part, int value) => SelectedTime = With(part.Kind, value, _time ?? TimeOnly.MinValue);

    /// <summary>Focus to the part after <paramref name="part"/>, if there is one.</summary>
    private void Next(Part part)
    {
        _typed = -1;
        var index = _parts.IndexOf(part);
        if (index + 1 < _parts.Count) _ = _parts[index + 1].Focus();
    }

    private void OnPartFocused(Part part)
    {
        if (_current != part) _typed = -1;
        _current = part;
        InvalidateVisual();
    }

    private void OnPartLostFocus()
    {
        _typed = -1;
        InvalidateVisual();
    }

    private bool IsFocusInside()
    {
        foreach (var part in _parts)
        {
            if (part.IsFocused) return true;
        }
        return false;
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Window?.FocusedElement is not Part { } part || part.Picker != this) return;
        if (e.Modifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var index = _parts.IndexOf(part);
        switch (e.Key)
        {
            case Key.ArrowUp when e.Modifiers == KeyModifiers.None:
                Step(part, 1);
                break;
            case Key.ArrowDown when e.Modifiers == KeyModifiers.None:
                Step(part, -1);
                break;
            case Key.ArrowLeft when e.Modifiers == KeyModifiers.None && index > 0:
                _ = _parts[index - 1].Focus();
                break;
            case Key.ArrowRight when e.Modifiers == KeyModifiers.None && index + 1 < _parts.Count:
                _ = _parts[index + 1].Focus();
                break;
            case >= Key.Digit0 and <= Key.Digit9 when part.Kind != PartKind.Period:
                Type(part, e.Key - Key.Digit0);
                break;
            case >= Key.Numpad0 and <= Key.Numpad9 when part.Kind != PartKind.Period:
                Type(part, e.Key - Key.Numpad0);
                break;
            case >= Key.A and <= Key.Z when part.Kind == PartKind.Period && PeriodFor(e.Key) is { } period:
                SelectedTime = With(PartKind.Period, period, _time ?? TimeOnly.MinValue);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Which half of the day a letter chooses: A or P, or the first letter of the culture's words for them.</summary>
    private int? PeriodFor(Key key)
    {
        var letter = (char)('a' + (key - Key.A));
        if (letter == 'a' || StartsWith(_culture.DateTimeFormat.AMDesignator, letter)) return 0;
        if (letter == 'p' || StartsWith(_culture.DateTimeFormat.PMDesignator, letter)) return 1;
        return null;

        static bool StartsWith(string word, char letter) => word.Length > 0 && char.ToLowerInvariant(word[0]) == letter;
    }

    protected override Thickness DefaultPadding
    {
        get
        {
            var padding = Theme.ControlPadding;
            // The parts' own room starts the text where a text box's starts.
            return new Thickness(MathF.Max(0, padding.Left - PartPadding), padding.Top, MathF.Max(0, padding.Right - PartPadding), padding.Bottom);
        }
    }

    /// <summary>
    /// As wide as the parts and separators showing the widest of each, so it doesn't change width with the time; the
    /// parts sit at the start as text does, what they don't need after them.
    /// </summary>
    protected override Size MeasureOverride(Size available)
    {
        float width = 0, reserved = 0, height = 0;
        for (var i = 0; i < ChildCount; i++)
        {
            var child = GetChild(i);
            child.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            width += child.DesiredSize.Width;
            reserved += child is Part part ? part.Reserved : child.DesiredSize.Width;
            height = MathF.Max(height, child.DesiredSize.Height);
        }
        return new Size(MathF.Max(width, reserved), height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var x = content.X;
        for (var i = 0; i < ChildCount; i++)
        {
            var child = GetChild(i);
            var width = child.DesiredSize.Width;
            child.Arrange(new Rect(x, content.Y, width, content.Height));
            x += width;
        }
    }

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    /// <summary>The theme's <see cref="Theme.ControlShadow"/> while enabled: a field sits raised on its surface, as a standard button does.</summary>
    protected override BoxShadow? DefaultShadow => IsEffectivelyEnabled ? Theme.ControlShadow : null;

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = new CornerRadius(theme.ControlCornerRadius);
        var enabled = IsEffectivelyEnabled;
        var focused = IsFocusInside();
        // Edged and ringed where typing goes, whatever moved the focus, as a text box is.
        context.FillRectangle(bounds, enabled ? theme.ControlFill : theme.ControlFillDisabled, radius);
        context.DrawBorder(bounds, 1, !enabled ? theme.Border : _isInvalid ? theme.Error : focused ? theme.Accent : theme.ControlBorder, radius);
        if (focused)
        {
            var width = theme.FocusRingWidth;
            var ring = _isInvalid ? theme.Error.WithAlpha(theme.FocusRing.A) : theme.FocusRing;
            context.DrawBorder(bounds.Inflate(width), width, ring, new CornerRadius(radius.TopLeft + width));
        }
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A press beside the parts gives focus to the part last used.</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _current is not { } current) return;
        e.Handled = true;
        _ = current.Focus();
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("SelectedTime", _time is { } time ? ElementDetails.Quote(time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)) : "none");
        details.Add("ShowsSeconds", ElementDetails.Bool(_showsSeconds));
        details.Add("MinuteIncrement", ElementDetails.Number(_minuteIncrement));
        details.Add("Invalid", ElementDetails.Bool(IsInvalid));
    }

    private enum PartKind
    {
        Hour,
        Minute,
        Second,
        Period,
    }

    /// <summary>What stands between two parts (a colon, a space): in the field's text color, not read out.</summary>
    private sealed class Separator : Label
    {
        public Separator()
        {
            MaxLines = 1;
            IsAccessibilityHidden = true;
            VerticalAlignment = Alignment.Center;
        }
    }

    /// <summary>
    /// A part of the time: its number or word, highlighted in the accent color while it has focus; dashes in the
    /// secondary color with no time. As wide as the text it shows, so the parts sit as text does ("9:05", not "9 :05");
    /// the picker keeps room for the widest of each (<see cref="Reserved"/>). It reads as a spin button.
    /// </summary>
    private sealed class Part : Element
    {
        private readonly Label _text = new() { MaxLines = 1, HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };
        // The widest text, and what it was measured for.
        private float _widest;
        private Theme? _widestTheme;
        private Text.FontLibrary? _widestFonts;

        public Part(TimePicker picker, PartKind kind, bool padded)
        {
            Picker = picker;
            Kind = kind;
            Padded = padded;
            Focusable = true;
            AddChild(_text);
        }

        public TimePicker Picker { get; }

        public PartKind Kind { get; }

        public bool Padded { get; }

        public void Show()
        {
            _text.Text = Picker.TextOf(this, forReading: false);
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }

        /// <summary>The part the picker's one Tab stop is on: the one last used.</summary>
        protected internal override bool IsTabStop => Picker._current == this;

        protected internal override void OnGotFocus()
        {
            base.OnGotFocus();
            Picker.OnPartFocused(this);
            InvalidateVisualTree();
        }

        protected internal override void OnLostFocus()
        {
            base.OnLostFocus();
            Picker.OnPartLostFocus();
            InvalidateVisualTree();
        }

        protected internal override Brush? ContentForeground =>
            base.ContentForeground ?? (IsFocused && IsEffectivelyEnabled ? Theme.AccentForeground
                : Picker._time is null ? Theme.SecondaryForeground
                : null);

        protected override Size MeasureOverride(Size available)
        {
            _text.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            return new Size(_text.DesiredSize.Width + (2 * PartPadding), _text.DesiredSize.Height);
        }

        /// <summary>
        /// The room the part takes showing its widest text, which the picker keeps whatever it shows: rounded as measuring
        /// the text and then the part rounds them, so it is just what the part measures showing it.
        /// </summary>
        public float Reserved
        {
            get
            {
                var scale = LayoutScale;
                return MeasuredLength(MeasuredLength(Widest(), scale) + (2 * PartPadding), scale);
            }
        }

        protected override void ArrangeOverride(Rect content) => _text.Arrange(content);

        /// <summary>The width of the widest text the part shows, measured again only when the theme or the fonts change.</summary>
        private float Widest()
        {
            var theme = Theme;
            var fonts = Window?.Fonts;
            if (ReferenceEquals(_widestTheme, theme) && ReferenceEquals(_widestFonts, fonts) && _widest > 0) return _widest;
            var widest = _text.WidthOf("--");
            if (Kind == PartKind.Period)
            {
                widest = MathF.Max(widest, _text.WidthOf(Picker._culture.DateTimeFormat.AMDesignator));
                widest = MathF.Max(widest, _text.WidthOf(Picker._culture.DateTimeFormat.PMDesignator));
            }
            else
            {
                foreach (var digits in s_doubled) widest = MathF.Max(widest, _text.WidthOf(digits));
            }
            _widest = widest;
            _widestTheme = theme;
            _widestFonts = fonts;
            return widest;
        }

        protected override void OnRender(DrawingContext context)
        {
            if (!IsFocused || !IsEffectivelyEnabled) return;
            var theme = Theme;
            context.FillRectangle(new Rect(0, 1, Bounds.Width, Bounds.Height - 2), theme.Accent, new CornerRadius(3));
        }

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.SpinButton;

        protected internal override string? DefaultAccessibilityLabel => Kind switch
        {
            PartKind.Hour => "Hour",
            PartKind.Minute => "Minute",
            PartKind.Second => "Second",
            _ => "AM/PM",
        };

        protected internal override string? AccessibilityValue => Picker._time is null ? null : Picker.TextOf(this, forReading: true);

        protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.Increment | AccessibilityActions.Decrement;

        protected internal override bool OnAccessibilityAction(AccessibilityActions action)
        {
            if (!IsEffectivelyEnabled || action is not (AccessibilityActions.Increment or AccessibilityActions.Decrement)) return false;
            Picker.Step(this, action == AccessibilityActions.Increment ? 1 : -1);
            return true;
        }
    }
}
