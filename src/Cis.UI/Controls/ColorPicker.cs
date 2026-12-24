using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Any color, picked by its hue, saturation and brightness: an area whose point sets the saturation (across) and the
/// brightness (down), a slider of hues under it, a slider of opacity where the color may be translucent
/// (<see cref="ShowsAlpha"/>), and the color written in hexadecimal beside a chip of it, which the user may type.
/// </summary>
/// <remarks>
/// <para>
/// Colors are sRGB with straight alpha, as <see cref="Cis.Color"/> is. The picker keeps the hue, saturation and
/// brightness the user set, so that a gray or black color doesn't lose the hue the user dragged to: a color set by the
/// app takes them from the color, keeping the hue (and the saturation, for black) where the color has none.
/// </para>
/// <para>
/// Each part is a stop for Tab. In the area, the arrow keys move the point by a hundredth (Shift, a tenth): Left and
/// Right the saturation, Up and Down the brightness. The sliders step as any slider does (the hue by a degree, the
/// opacity by a percent). The hexadecimal field takes <c>#RGB</c>, <c>#RRGGBB</c>, with opacity <c>#RGBA</c> and
/// <c>#RRGGBBAA</c> (the <c>#</c> may be left out) as Enter is pressed or focus leaves; anything else is put back to
/// the color, as Escape puts it back. Without <see cref="ShowsAlpha"/> the colors the user picks come opaque, and an
/// opacity typed is left out.
/// </para>
/// <para>
/// It reads as a group (named "Color" unless given an <see cref="Element.AccessibilityLabel"/>): the area as a group
/// named "Saturation and brightness" holding a slider for each, whose values are percentages that assistive technology
/// steps and sets; the sliders as sliders named "Hue" (in degrees) and "Opacity" (a percentage); the field as a text
/// field named "Hex".
/// </para>
/// </remarks>
public class ColorPicker : Element
{
    /// <summary>The width the picker asks for where its parent sets no limit.</summary>
    public const float DefaultWidth = 240;

    /// <summary>How tall the saturation and brightness area is.</summary>
    public const float AreaHeight = 150;

    private const float Spacing = 10;
    private const float ChipSize = 28;
    private const float ChipGap = 8;

    private readonly ColorArea _area;
    private readonly HueSlider _hue;
    private readonly AlphaSlider _alpha;
    private readonly ColorChip _chip;
    private readonly TextBox _hex;
    private Color _color = new(0, 0, 0);
    // The hue in degrees (0 to 360), the saturation and the brightness (0 to 1), as the user left them.
    private float _h;
    private float _s;
    private float _v;
    private bool _showsAlpha;
    // While the picker sets its parts itself: what they report then is the picker's own doing.
    private bool _updating;
    // What the field was last set to show, and whether the picker is setting it now.
    private string _shownHex = "";
    private bool _writingHex;

    public ColorPicker()
    {
        _area = new ColorArea(this);
        _hue = new HueSlider(this) { Minimum = 0, Maximum = 360, Step = 1, AccessibilityLabel = "Hue", ValueText = static v => string.Create(CultureInfo.CurrentCulture, $"{v:0} degrees") };
        _alpha = new AlphaSlider(this) { Minimum = 0, Maximum = 100, Step = 1, AccessibilityLabel = "Opacity", ValueText = static v => string.Create(CultureInfo.CurrentCulture, $"{v:0}%"), IsVisible = false };
        _chip = new ColorChip(this) { IsAccessibilityHidden = true };
        _hex = new TextBox { AccessibilityLabel = "Hex", SelectsAllOnFocus = true };
        AddChild(_area);
        AddChild(_hue);
        AddChild(_alpha);
        AddChild(_chip);
        AddChild(_hex);
        _hue.ValueChanged += hue =>
        {
            if (!_updating) Pick((float)hue, _s, _v, _color.A);
        };
        _alpha.ValueChanged += alpha =>
        {
            if (!_updating) Pick(_h, _s, _v, (float)(alpha / 100));
        };
        _hex.Submitted += CommitHex;
        _hex.LostFocus += CommitHex;
        _hex.Canceled += ShowHex;
        // Text set while the field hasn't the keyboard (by assistive technology) is committed as it comes.
        _hex.TextChanged += _ =>
        {
            if (!_writingHex && !_hex.IsFocused) CommitHex();
        };
        ShowParts();
    }

    /// <summary>
    /// The color, sRGB with straight alpha. Set, the picker shows it (keeping the hue, and the saturation, where the
    /// color has none: a gray, black); it is kept as given, translucent too without <see cref="ShowsAlpha"/>.
    /// </summary>
    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value) return;
            var (h, s, v) = ToHsv(value);
            // A gray has no hue, and black no saturation either: the ones the user left stay.
            if (s <= 0 || v <= 0) h = _h;
            if (v <= 0) s = _s;
            (_h, _s, _v) = (h, s, v);
            SetColor(value);
        }
    }

    /// <summary>
    /// Whether the user may pick the color's opacity: an opacity slider shows, and the field writes and takes it. Without
    /// it (the default) the colors the user picks come opaque.
    /// </summary>
    public bool ShowsAlpha
    {
        get => _showsAlpha;
        set
        {
            if (_showsAlpha == value) return;
            _showsAlpha = value;
            _alpha.IsVisible = value;
            InvalidateMeasure();
            ShowParts();
        }
    }

    /// <summary>Raised with the new color whenever <see cref="Color"/> changes, by the user (as they drag) or by the app.</summary>
    public event Action<Color>? ColorChanged;

    /// <summary>The hue the picker shows, in degrees from 0 to 360.</summary>
    public float Hue => _h;

    /// <summary>The saturation the picker shows, from 0 to 1.</summary>
    public float Saturation => _s;

    /// <summary>The brightness (value) the picker shows, from 0 to 1.</summary>
    public float Brightness => _v;

    /// <summary>The color the user picked, at the hue, saturation and brightness given and the opacity <paramref name="alpha"/>.</summary>
    private void Pick(float h, float s, float v, float alpha)
    {
        (_h, _s, _v) = (Math.Clamp(h, 0, 360), Math.Clamp(s, 0, 1), Math.Clamp(v, 0, 1));
        SetColor(FromHsv(_h, _s, _v, _showsAlpha ? Math.Clamp(alpha, 0, 1) : 1));
    }

    private void SetColor(Color color)
    {
        var changed = _color != color;
        _color = color;
        ShowParts();
        if (changed) ColorChanged?.Invoke(color);
    }

    /// <summary>The parts show the hue, saturation, brightness and color held.</summary>
    private void ShowParts()
    {
        _updating = true;
        try
        {
            _hue.Value = _h;
            _alpha.Value = Math.Round(_color.A * 100);
            _area.Changed();
            _hue.InvalidateVisual();
            _alpha.InvalidateVisual();
            _chip.InvalidateVisual();
            // What the user is typing stays until it is committed; the field shows the color otherwise.
            if (!_hex.IsFocused || _hex.Text == _shownHex) ShowHex();
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>The field shows the color, putting back what was typed.</summary>
    private void ShowHex()
    {
        _shownHex = HexOf(_color, _showsAlpha);
        _writingHex = true;
        try
        {
            _hex.Text = _shownHex;
        }
        finally
        {
            _writingHex = false;
        }
    }

    /// <summary>The color typed in the field becomes the color; anything else typed is put back.</summary>
    private void CommitHex()
    {
        var text = _hex.Text.Trim();
        if (text == HexOf(_color, _showsAlpha)) return;
        if (TryParseHex(text, out var color))
        {
            Color = _showsAlpha ? color : color with { A = 1 };
            // The field writes it as the picker does (in capitals, with the #).
            ShowHex();
        }
        else
        {
            ShowHex();
        }
    }

    /// <summary>
    /// The color as the field writes it: <c>#RRGGBB</c>, or <c>#RRGGBBAA</c> with <paramref name="alpha"/>, in capitals.
    /// </summary>
    public static string HexOf(Color color, bool alpha)
    {
        var rgba = color.ToRgba32();
        return alpha
            ? string.Create(CultureInfo.InvariantCulture, $"#{rgba:X8}")
            : string.Create(CultureInfo.InvariantCulture, $"#{rgba >> 8:X6}");
    }

    /// <summary>
    /// Reads <c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>, the <c>#</c> optional, the digits in either
    /// case; false for anything else.
    /// </summary>
    public static bool TryParseHex(string text, out Color color)
    {
        ArgumentNullException.ThrowIfNull(text);
        color = default;
        var digits = text.AsSpan().Trim();
        if (digits.StartsWith("#", StringComparison.Ordinal)) digits = digits[1..];
        if (digits.Length is not (3 or 4 or 6 or 8)) return false;
        foreach (var c in digits)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        return Color.TryParse(string.Concat("#", digits), out color);
    }

    // ---- hue, saturation and value ------------------------------------------------------------------------------

    /// <summary>The color at hue <paramref name="h"/> (degrees), saturation <paramref name="s"/> and value <paramref name="v"/> (0 to 1).</summary>
    internal static Color FromHsv(float h, float s, float v, float alpha = 1)
    {
        var hue = h % 360 / 60;
        if (hue < 0) hue += 6;
        var sector = (int)MathF.Floor(hue);
        var f = hue - sector;
        var p = v * (1 - s);
        var q = v * (1 - (s * f));
        var t = v * (1 - (s * (1 - f)));
        return (sector % 6) switch
        {
            0 => new Color(v, t, p, alpha),
            1 => new Color(q, v, p, alpha),
            2 => new Color(p, v, t, alpha),
            3 => new Color(p, q, v, alpha),
            4 => new Color(t, p, v, alpha),
            _ => new Color(v, p, q, alpha),
        };
    }

    /// <summary>The hue (degrees, 0 for a gray), saturation (0 for black) and value of <paramref name="color"/>.</summary>
    internal static (float H, float S, float V) ToHsv(Color color)
    {
        float r = Math.Clamp(color.R, 0, 1), g = Math.Clamp(color.G, 0, 1), b = Math.Clamp(color.B, 0, 1);
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        var delta = max - min;
        var s = max <= 0 ? 0 : delta / max;
        if (delta <= 0) return (0, s, max);
        float h;
        if (max == r) h = (g - b) / delta;
        else if (max == g) h = 2 + ((b - r) / delta);
        else h = 4 + ((r - g) / delta);
        h *= 60;
        if (h < 0) h += 360;
        return (h, s, max);
    }

    // ---- layout -------------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        var width = float.IsFinite(available.Width) ? available.Width : DefaultWidth;
        var unbounded = new Size(width, float.PositiveInfinity);
        _area.Measure(new Size(width, AreaHeight));
        _hue.Measure(unbounded);
        var height = AreaHeight + Spacing + _hue.DesiredSize.Height;
        if (_alpha.IsVisible)
        {
            _alpha.Measure(unbounded);
            height += Spacing + _alpha.DesiredSize.Height;
        }
        _chip.Measure(new Size(ChipSize, ChipSize));
        _hex.Measure(new Size(MathF.Max(0, width - ChipSize - ChipGap), float.PositiveInfinity));
        height += Spacing + MathF.Max(ChipSize, _hex.DesiredSize.Height);
        return new Size(width, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var y = content.Y;
        _area.Arrange(new Rect(content.X, y, content.Width, AreaHeight));
        y += AreaHeight + Spacing;
        _hue.Arrange(new Rect(content.X, y, content.Width, _hue.DesiredSize.Height));
        y += _hue.DesiredSize.Height + Spacing;
        if (_alpha.IsVisible)
        {
            _alpha.Arrange(new Rect(content.X, y, content.Width, _alpha.DesiredSize.Height));
            y += _alpha.DesiredSize.Height + Spacing;
        }
        var row = MathF.Max(ChipSize, _hex.DesiredSize.Height);
        _chip.Arrange(new Rect(content.X, y + MathF.Round((row - ChipSize) / 2), ChipSize, ChipSize));
        var hexX = content.X + ChipSize + ChipGap;
        _hex.Arrange(new Rect(hexX, y + MathF.Round((row - _hex.DesiredSize.Height) / 2), MathF.Max(0, content.Right - hexX), _hex.DesiredSize.Height));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    protected internal override string? DefaultAccessibilityLabel => "Color";

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Color", HexOf(_color, alpha: true));
        details.Add("Hue", ElementDetails.Number(_h));
        details.Add("Saturation", ElementDetails.Number(_s));
        details.Add("Brightness", ElementDetails.Number(_v));
        details.Add("ShowsAlpha", ElementDetails.Bool(_showsAlpha));
    }

    /// <summary>A checkerboard filling <paramref name="rect"/>, which shows how translucent a color drawn over it is.</summary>
    private static void FillChecker(DrawingContext context, Rect rect, Theme theme)
    {
        const float Square = 6;
        var dark = theme.ColorScheme == ColorScheme.Dark;
        context.FillRectangle(rect, dark ? Color.FromRgb(88, 88, 92) : Colors.White);
        var other = dark ? Color.FromRgb(58, 58, 62) : Color.FromRgb(214, 214, 218);
        var rows = (int)MathF.Ceiling(rect.Height / Square);
        var columns = (int)MathF.Ceiling(rect.Width / Square);
        for (var row = 0; row < rows; row++)
        {
            for (var column = row % 2; column < columns; column += 2)
            {
                var x = rect.X + (column * Square);
                var y = rect.Y + (row * Square);
                context.FillRectangle(new Rect(x, y, MathF.Min(Square, rect.Right - x), MathF.Min(Square, rect.Bottom - y)), other);
            }
        }
    }

    /// <summary>
    /// The area of the hue's colors: white to the pure hue across, then black down. Its point is where the
    /// saturation and brightness put it; a press puts it under the pointer and drags it on.
    /// </summary>
    private sealed class ColorArea : Element
    {
        private const float Corner = 6;
        private const float PointRadius = 7;

        private readonly ColorPicker _picker;
        private readonly AreaAxis _saturation;
        private readonly AreaAxis _brightness;
        private bool _dragging;
        private long _pointerId;
        private float _startS;
        private float _startV;

        public ColorArea(ColorPicker picker)
        {
            _picker = picker;
            Focusable = true;
            _saturation = new AreaAxis(this, "Saturation", horizontal: true);
            _brightness = new AreaAxis(this, "Brightness", horizontal: false);
            AddChild(_saturation);
            AddChild(_brightness);
        }

        public ColorPicker Picker => _picker;

        public void Changed()
        {
            InvalidateVisual();
            _saturation.Changed();
            _brightness.Changed();
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }

        protected override Size MeasureOverride(Size available)
        {
            foreach (var child in Children) child.Measure(available);
            return new Size(float.IsFinite(available.Width) ? available.Width : DefaultWidth, float.IsFinite(available.Height) ? available.Height : AreaHeight);
        }

        protected override void ArrangeOverride(Rect content)
        {
            // Read for where they are: the area itself.
            foreach (var child in Children) child.Arrange(content);
        }

        private Point PointAt => new(Bounds.Width * _picker._s, Bounds.Height * (1 - _picker._v));

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var enabled = IsEffectivelyEnabled;
            var area = new Rect(0, 0, Bounds.Width, Bounds.Height);
            var radius = new CornerRadius(Corner);
            if (!enabled) context.PushOpacity(theme.DisabledOpacity);
            // Rounded fills rather than fills under a rounded clip, which would make the CPU renderer mask every pixel.
            context.FillRectangle(area, Brush.LinearGradient(new Point(area.X, 0), new Point(area.Right, 0), Colors.White, FromHsv(_picker._h, 1, 1)), radius);
            context.FillRectangle(area, Brush.LinearGradient(new Point(0, area.Y), new Point(0, area.Bottom), new Color(0, 0, 0, 0), new Color(0, 0, 0, 1)), radius);
            // A faint edge, so that the white corner shows where it ends on a white page.
            context.DrawBorder(area, 1, theme.Foreground.WithAlpha(0.12f), radius);
            var point = PointAt;
            point = new Point(Math.Clamp(point.X, 0, area.Width), Math.Clamp(point.Y, 0, area.Height));
            context.FillCircle(point, PointRadius, FromHsv(_picker._h, _picker._s, _picker._v));
            context.DrawCircleOutline(point, PointRadius - 1, 2, Colors.White);
            context.DrawCircleOutline(point, PointRadius + 0.5f, 1, new Color(0, 0, 0, 0.3f));
            if (IsFocusVisible) context.DrawFocusRing(theme, point, PointRadius + 1);
            if (!enabled) _ = context.PopOpacity();
        }

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override bool UsesPresses => true;

        /// <summary>A finger drags the point any way, rather than scrolling what the picker is in.</summary>
        private protected override TouchDrags DefaultTouchDrags => TouchDrags.Any;

        protected internal override PointerCursor? CursorAt(Point point) => base.CursorAt(point) ?? PointerCursor.Crosshair;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary || _dragging || !IsEffectivelyEnabled) return;
            e.Capture(this);
            _dragging = true;
            _pointerId = e.PointerId;
            (_startS, _startV) = (_picker._s, _picker._v);
            DragTo(e.GetPosition(this));
            e.Handled = true;
        }

        protected internal override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (!_dragging || e.PointerId != _pointerId) return;
            DragTo(e.GetPosition(this));
            e.Handled = true;
        }

        protected internal override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (!_dragging || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
            DragTo(e.GetPosition(this));
            _dragging = false;
            e.Handled = true;
        }

        protected internal override void OnPointerCancel(PointerEventArgs e)
        {
            base.OnPointerCancel(e);
            if (!_dragging || e.PointerId != _pointerId) return;
            _dragging = false;
            // A drag the system took puts the color back where it started.
            _picker.Pick(_picker._h, _startS, _startV, _picker._color.A);
        }

        protected override void OnDetached()
        {
            _dragging = false;
            base.OnDetached();
        }

        private void DragTo(Point position)
        {
            var width = Bounds.Width;
            var height = Bounds.Height;
            if (width <= 0 || height <= 0) return;
            _picker.Pick(_picker._h, Math.Clamp(position.X / width, 0, 1), 1 - Math.Clamp(position.Y / height, 0, 1), _picker._color.A);
        }

        /// <summary>Moves the saturation or the brightness by <paramref name="change"/>, as the keys and assistive technology do.</summary>
        public void Move(bool saturation, float change)
        {
            if (saturation) _picker.Pick(_picker._h, Round(_picker._s + change), _picker._v, _picker._color.A);
            else _picker.Pick(_picker._h, _picker._s, Round(_picker._v + change), _picker._color.A);
        }

        public void Set(bool saturation, float value)
        {
            if (saturation) _picker.Pick(_picker._h, value, _picker._v, _picker._color.A);
            else _picker.Pick(_picker._h, _picker._s, value, _picker._color.A);
        }

        /// <summary>To the hundredth, so that keys stepping from a dragged point land on whole percents.</summary>
        private static float Round(float value) => Math.Clamp(MathF.Round(value * 100) / 100, 0, 1);

        protected internal override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || (e.Modifiers & ~KeyModifiers.Shift) != KeyModifiers.None) return;
            var step = (e.Modifiers & KeyModifiers.Shift) != 0 ? 0.1f : 0.01f;
            switch (e.Key)
            {
                case Key.ArrowRight:
                    Move(saturation: true, step);
                    break;
                case Key.ArrowLeft:
                    Move(saturation: true, -step);
                    break;
                case Key.ArrowUp:
                    Move(saturation: false, step);
                    break;
                case Key.ArrowDown:
                    Move(saturation: false, -step);
                    break;
                default:
                    return;
            }
            // Handled at an edge too, so that what scrolls around the picker doesn't move instead.
            e.Handled = true;
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

        protected internal override string? DefaultAccessibilityLabel => "Saturation and brightness";

        protected internal override string? AccessibilityValue =>
            string.Create(CultureInfo.CurrentCulture, $"saturation {Percent(_picker._s)}%, brightness {Percent(_picker._v)}%");

        internal static double Percent(float value) => Math.Round(value * 100);

        internal override void AddDetails(ElementDetails details)
        {
            details.Add("Saturation", ElementDetails.Number(_picker._s));
            details.Add("Brightness", ElementDetails.Number(_picker._v));
            details.Add("Dragging", ElementDetails.Bool(_dragging));
        }
    }

    /// <summary>
    /// One of the area's two values, for assistive technology: a slider of percentages it steps and sets. It draws
    /// nothing and takes no pointer; the area has focus and the keys.
    /// </summary>
    private sealed class AreaAxis : Element
    {
        private readonly ColorArea _area;
        private readonly bool _horizontal;

        public AreaAxis(ColorArea area, string name, bool horizontal)
        {
            _area = area;
            _horizontal = horizontal;
            AccessibilityLabel = name;
        }

        private float Value => _horizontal ? _area.Picker._s : _area.Picker._v;

        public void Changed() => NotifyAccessibilityChanged(AccessibilityChanges.Value);

        protected internal override bool HitTestCore(Point point) => false;

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Slider;

        protected internal override string? AccessibilityValue => string.Create(CultureInfo.CurrentCulture, $"{ColorArea.Percent(Value)}%");

        protected internal override AccessibilityRange? AccessibilityRange =>
            new(ColorArea.Percent(Value), 0, 100) { SmallChange = 1, LargeChange = 10 };

        protected internal override AccessibilityActions DefaultAccessibilityActions =>
            AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue;

        protected internal override bool OnAccessibilitySetValue(double value)
        {
            if (!_area.IsEffectivelyEnabled || double.IsNaN(value)) return false;
            _area.Set(_horizontal, (float)Math.Clamp(value / 100, 0, 1));
            return true;
        }

        protected internal override bool OnAccessibilityAction(AccessibilityActions action)
        {
            if (!_area.IsEffectivelyEnabled) return false;
            switch (action)
            {
                case AccessibilityActions.Increment:
                    _area.Move(_horizontal, 0.01f);
                    return true;
                case AccessibilityActions.Decrement:
                    _area.Move(_horizontal, -0.01f);
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>A slider whose track shows what its values do to the color, its thumb filled with the color it sets.</summary>
    private abstract class ChannelSlider : Slider
    {
        private const float TrackHeight = 12;

        protected ChannelSlider(ColorPicker picker) => Picker = picker;

        protected ColorPicker Picker { get; }

        /// <summary>Fills the track, clipped to its rounded ends.</summary>
        protected abstract void PaintTrack(DrawingContext context, Rect track, Theme theme);

        /// <summary>What fills the thumb.</summary>
        protected abstract Color ThumbColor { get; }

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var enabled = IsEffectivelyEnabled;
            var (start, length, centerY) = Track();
            var track = new Rect(start - (ThumbSize / 2), MathF.Round(centerY - (TrackHeight / 2)), length + ThumbSize, TrackHeight);
            var radius = new CornerRadius(TrackHeight / 2);
            if (!enabled) context.PushOpacity(theme.DisabledOpacity);
            using (context.PushClip(track, radius)) PaintTrack(context, track, theme);
            context.DrawBorder(track, 1, theme.Foreground.WithAlpha(0.12f), radius);
            var center = new Point(ThumbCenterX(), MathF.Round(centerY));
            const float Radius = ThumbSize / 2;
            var thumb = new Rect(center.X - Radius, center.Y - Radius, ThumbSize, ThumbSize);
            if (enabled) context.DrawBoxShadow(thumb, new CornerRadius(Radius), new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 1, 3), outsideOnly: true);
            context.FillCircle(center, Radius, Colors.White);
            context.FillCircle(center, Radius - 3, ThumbColor);
            context.DrawCircleOutline(center, Radius - 0.5f, 1, new Color(0, 0, 0, 0.25f));
            if (IsFocusVisible) context.DrawFocusRing(theme, center, Radius);
            if (!enabled) _ = context.PopOpacity();
        }
    }

    /// <summary>The hues around the color wheel, from red back to red; its thumb is the pure hue.</summary>
    private sealed class HueSlider(ColorPicker picker) : ChannelSlider(picker)
    {
        private static readonly Color[] s_stops =
        [
            new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(0, 1, 1), new(0, 0, 1), new(1, 0, 1), new(1, 0, 0),
        ];

        protected override Color ThumbColor => FromHsv(Picker._h, 1, 1);

        protected override void PaintTrack(DrawingContext context, Rect track, Theme theme)
        {
            var segments = s_stops.Length - 1;
            var width = track.Width / segments;
            for (var i = 0; i < segments; i++)
            {
                var x = track.X + (i * width);
                // Each runs a unit into the next, which draws over it, so no seam shows between them.
                var rect = new Rect(x, track.Y, i < segments - 1 ? width + 1 : track.Right - x, track.Height);
                context.FillRectangle(rect, Brush.LinearGradient(new Point(x, 0), new Point(x + width, 0), s_stops[i], s_stops[i + 1]));
            }
        }
    }

    /// <summary>The color from clear to opaque over a checkerboard; its thumb is the color as it shows on white.</summary>
    private sealed class AlphaSlider(ColorPicker picker) : ChannelSlider(picker)
    {
        protected override Color ThumbColor => Colors.White.Over(Picker._color);

        protected override void PaintTrack(DrawingContext context, Rect track, Theme theme)
        {
            FillChecker(context, track, theme);
            var color = Picker._color;
            context.FillRectangle(track, Brush.LinearGradient(new Point(track.X, 0), new Point(track.Right, 0), color with { A = 0 }, color with { A = 1 }));
        }
    }

    /// <summary>The color picked, over a checkerboard where it is translucent.</summary>
    private sealed class ColorChip(ColorPicker picker) : Element
    {
        protected override Size MeasureOverride(Size available) => new(ChipSize, ChipSize);

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
            var radius = new CornerRadius(6);
            var color = picker._color;
            var enabled = IsEffectivelyEnabled;
            if (!enabled) context.PushOpacity(theme.DisabledOpacity);
            using (context.PushClip(rect, radius))
            {
                if (!color.IsOpaque) FillChecker(context, rect, theme);
                context.FillRectangle(rect, color);
            }
            context.DrawBorder(rect, 1, theme.Foreground.WithAlpha(0.15f), radius);
            if (!enabled) _ = context.PopOpacity();
        }
    }
}
