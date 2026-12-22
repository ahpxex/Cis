using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A few choices side by side in one rounded track, of which one is chosen, as a view switcher or a settings choice
/// shows them: the chosen one sits on a raised pill that slides to the next choice made.
/// </summary>
/// <remarks>
/// <para>
/// The segments are equally wide, as wide as the widest of them asks; given less, they share what there is and their
/// texts end in an ellipsis. Each shows its text (<see cref="Items"/>), with an icon before it if
/// <see cref="Icons"/> gives one; <see cref="IconsOnly"/> shows the icons alone, the texts still naming them.
/// </para>
/// <para>
/// It is one stop for Tab, as a set of radio buttons is: the left and right (or up and down) arrow keys choose the
/// previous or next choice, Home and End the first and last. A press on a segment chooses it once released over it,
/// as a button's does. It reads as a radio group (give it an <see cref="Element.AccessibilityLabel"/> saying what is
/// chosen) of radio buttons, the chosen one checked; pressing one from assistive technology chooses it.
/// </para>
/// </remarks>
public class SegmentedControl : Element
{
    /// <summary>The space between the track's edge and the segments.</summary>
    public const float Inset = 2;

    /// <summary>How long the pill takes to slide from one choice to another.</summary>
    public static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(180);

    private IReadOnlyList<string> _items = [];
    private IReadOnlyList<VectorIcon?>? _icons;
    private bool _iconsOnly;
    private int _selectedIndex = -1;
    // Where the pill is, as a fractional segment index: sliding while the window shows it, else at the choice.
    private Animation<float>? _pill;
    private float _segmentWidth;

    public SegmentedControl()
    {
        Focusable = true;
    }

    /// <summary>The choices' texts, in order: shown in the segments, and naming them to assistive technology.</summary>
    /// <remarks>
    /// Setting texts that differ makes no choice if the one made is past the end of the new texts
    /// (<see cref="SelectedIndexChanged"/> is raised). Setting the same texts again changes nothing.
    /// </remarks>
    public IReadOnlyList<string> Items
    {
        get => _items;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_items, value) || _items.SequenceEqual(value)) return;
            _items = value;
            UpdateSegments();
            if (_selectedIndex >= value.Count) SelectedIndex = -1;
        }
    }

    /// <summary>
    /// The icon each choice shows before its text, by index (a null, or an index past the end, shows none); null (the
    /// default) for none. Setting the same icons again changes nothing.
    /// </summary>
    public IReadOnlyList<VectorIcon?>? Icons
    {
        get => _icons;
        set
        {
            if (ReferenceEquals(_icons, value) || (_icons is not null && value is not null && _icons.SequenceEqual(value))) return;
            _icons = value;
            UpdateSegments();
        }
    }

    /// <summary>Whether the segments show their icons alone: the texts still name them to assistive technology.</summary>
    public bool IconsOnly
    {
        get => _iconsOnly;
        set
        {
            if (_iconsOnly == value) return;
            _iconsOnly = value;
            UpdateSegments();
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
            var was = _selectedIndex;
            _selectedIndex = value;
            if (_pill is { } pill && value >= 0)
            {
                pill.Target = value;
                // From no choice, the pill appears where the choice is rather than sliding in from elsewhere.
                if (was < 0) pill.Finish();
            }
            if (was >= 0 && was < ChildCount) ((Segment)GetChild(was)).ChosenChanged();
            if (value >= 0) ((Segment)GetChild(value)).ChosenChanged();
            InvalidateVisual();
            SelectedIndexChanged?.Invoke(value);
        }
    }

    /// <summary>The text chosen, or null for none.</summary>
    public string? SelectedItem => _selectedIndex < 0 ? null : _items[_selectedIndex];

    /// <summary>Raised with the new index whenever the choice changes: chosen by the user, or set.</summary>
    public event Action<int>? SelectedIndexChanged;

    /// <summary>One segment per item, the ones there kept and shown afresh, the ones past the end removed.</summary>
    private void UpdateSegments()
    {
        var count = _items.Count;
        while (ChildCount > count)
        {
            var last = GetChild(ChildCount - 1);
            RemoveChildAt(ChildCount - 1);
            last.Dispose();
        }
        for (var i = 0; i < count; i++)
        {
            if (i == ChildCount) AddChild(new Segment(this, i));
            var icon = _icons is { } icons && i < icons.Count ? icons[i] : null;
            ((Segment)GetChild(i)).Show(_items[i], icon, _iconsOnly && icon is not null);
        }
        InvalidateMeasure();
    }

    /// <summary>Chooses segment <paramref name="index"/>: what pressing it does.</summary>
    internal void Choose(int index) => SelectedIndex = index;

    protected override void OnAttached()
    {
        base.OnAttached();
        if (Window is { } window)
        {
            _pill ??= new Animation<float>(window, Math.Max(0, _selectedIndex), SlideTime, Easing.EaseInOut,
                static (from, to, t) => Interpolate.Number(from, to, t), "a segmented control's pill")
            { IsMotion = true };
        }
    }

    protected override void OnDetached()
    {
        _pill?.Dispose();
        _pill = null;
        base.OnDetached();
    }

    protected override Thickness DefaultPadding => new(Inset);

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    /// <summary>
    /// As many equal segments as there are items, each as wide as the widest asks within its share, rounded up to a
    /// whole point: <see cref="ArrangeOverride"/> puts the segments' edges on whole points, which gives each segment a
    /// whole number of points when that is what the segments share, and could otherwise give the widest less than it
    /// asked for, cutting its text short.
    /// </summary>
    protected override Size MeasureOverride(Size available)
    {
        var count = ChildCount;
        if (count == 0) return Size.Zero;
        var share = new Size(float.IsFinite(available.Width) ? MathF.Max(0, available.Width / count) : float.PositiveInfinity, available.Height);
        var width = 0f;
        var height = 0f;
        foreach (var child in Children)
        {
            child.Measure(share);
            width = MathF.Max(width, child.DesiredSize.Width);
            height = MathF.Max(height, child.DesiredSize.Height);
        }
        // Never more than the room there is: given less, the segments share it, their text ending in an ellipsis.
        return new Size(MathF.Min(MathF.Ceiling(width) * count, available.Width), height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var count = ChildCount;
        if (count == 0) return;
        _segmentWidth = content.Width / count;
        for (var i = 0; i < count; i++)
        {
            // From rounded edges, so the segments tile the track without gaps.
            var left = MathF.Round(content.X + (i * _segmentWidth));
            var right = i == count - 1 ? content.Right : MathF.Round(content.X + ((i + 1) * _segmentWidth));
            GetChild(i).Arrange(new Rect(left, content.Y, right - left, content.Height));
        }
    }

    /// <summary>The fill under a pill, and the pill's, for the theme: the pill stands out as raised in both schemes.</summary>
    private static (Color Track, Color Pill) Fills(Theme theme) => theme.ColorScheme == ColorScheme.Dark
        ? (theme.Foreground.WithAlpha(0.06f), Color.Lerp(theme.ControlFill, theme.Foreground, 0.14f))
        : (theme.Foreground.WithAlpha(0.07f), theme.ControlFill);

    /// <summary>
    /// The track, the dividers between segments the pill isn't beside (fading as it comes), the pill with a soft
    /// shadow, and the focus ring around the whole.
    /// </summary>
    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = CornerRadius;
        var enabled = IsEffectivelyEnabled;
        var (track, pillFill) = Fills(theme);
        context.FillRectangle(bounds, enabled ? track : theme.Disabled(track), radius);
        var count = ChildCount;
        var padding = Padding;
        var inner = new Rect(padding.Left, padding.Top, MathF.Max(0, bounds.Width - padding.Left - padding.Right), MathF.Max(0, bounds.Height - padding.Top - padding.Bottom));
        // Read in drawing, so the control draws again as the pill slides.
        var at = _selectedIndex < 0 ? float.NaN : _pill?.Value.Value ?? _selectedIndex;
        if (count > 1)
        {
            var divider = theme.Border;
            for (var i = 1; i < count; i++)
            {
                // Hidden while the pill covers either segment beside it; fading in as it leaves.
                var away = float.IsNaN(at) ? 1 : Math.Clamp(MathF.Abs(at - (i - 0.5f)) - 0.5f, 0, 1);
                if (away <= 0) continue;
                var x = MathF.Round(inner.X + (i * _segmentWidth)) - 0.5f;
                var inset = MathF.Round(inner.Height * 0.25f);
                context.DrawLine(new Point(x, inner.Y + inset), new Point(x, inner.Bottom - inset), 1, divider.WithAlpha(divider.A * away));
            }
        }
        if (!float.IsNaN(at) && count > 0)
        {
            var pill = new Rect(inner.X + (at * _segmentWidth), inner.Y, _segmentWidth, inner.Height);
            var pillRadius = new CornerRadius(MathF.Max(0, radius.TopLeft - Inset));
            if (enabled) context.DrawBoxShadow(pill, pillRadius, new BoxShadow(new Color(0, 0, 0, 0.14f), 0, 1, 2.5f), outsideOnly: true);
            context.FillRectangle(pill, enabled ? pillFill : theme.ControlFill, pillRadius);
            // Edged as a control is where the theme has more contrast: a high contrast theme's pill and track are one color.
            if (theme.HasIncreasedContrast) context.DrawBorder(pill, 1, enabled ? theme.ControlBorder : theme.Border, pillRadius);
            else context.DrawBorder(pill, 0.5f, new Color(0, 0, 0, theme.ColorScheme == ColorScheme.Dark ? 0.2f : 0.06f), pillRadius);
        }
        if (IsFocusVisible) context.DrawFocusRing(theme, bounds, radius);
    }

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None || _items.Count == 0) return;
        var last = _items.Count - 1;
        int? next = e.Key switch
        {
            Key.ArrowRight or Key.ArrowDown => _selectedIndex < 0 ? 0 : Math.Min(last, _selectedIndex + 1),
            Key.ArrowLeft or Key.ArrowUp => _selectedIndex < 0 ? last : Math.Max(0, _selectedIndex - 1),
            Key.Home => 0,
            Key.End => last,
            _ => null,
        };
        if (next is not { } index) return;
        e.Handled = true;
        SelectedIndex = index;
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.RadioGroup;

    /// <summary>The chosen segment, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => _selectedIndex < 0 ? null : Children[_selectedIndex];

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Items", ElementDetails.Number(_items.Count));
        details.Add("SelectedIndex", ElementDetails.Number(_selectedIndex));
        if (SelectedItem is { } chosen) details.Add("SelectedItem", ElementDetails.Quote(chosen));
        details.Add("IconsOnly", ElementDetails.Bool(_iconsOnly));
    }

    /// <summary>
    /// One choice: its icon and text centered, a light fill under the pointer or while pressed (unless it is the one
    /// chosen, which the pill shows). It reads as a radio button named by its text.
    /// </summary>
    private sealed class Segment : ButtonBase
    {
        private readonly SegmentedControl _owner;
        private readonly int _index;
        // A row whose label shrinks, to an ellipsis, when the segment is given less than it asks.
        private readonly Flex _row = new() { Spacing = 6, AlignItems = Alignment.Center, HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };
        private readonly Icon _icon = new() { IsVisible = false };
        private readonly Label _text = new() { MaxLines = 1 };

        public Segment(SegmentedControl owner, int index)
        {
            _owner = owner;
            _index = index;
            // The control has the keyboard; a press here moves focus to it.
            Focusable = false;
            _row.Add(_icon);
            _row.Add(_text);
            Content = _row;
        }

        private bool IsChosen => _owner._selectedIndex == _index;

        public void Show(string text, VectorIcon? icon, bool iconOnly)
        {
            _text.Text = text;
            _text.IsVisible = !iconOnly;
            _icon.Source = icon;
            _icon.IsVisible = icon is not null;
            // Without its text shown, the text names it.
            AccessibilityLabel = iconOnly ? text : null;
        }

        public void ChosenChanged()
        {
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }

        protected override Thickness DefaultPadding => new(10, 4);

        /// <summary>The theme's <see cref="Theme.ButtonFontWeight"/>, as a button's words are: each segment is pressed to choose it.</summary>
        protected internal override float ContentFontWeight => Theme.ButtonFontWeight;

        protected override void OnClick()
        {
            _owner.Choose(_index);
            base.OnClick();
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.RadioButton;

        protected internal override AccessibilityStates DefaultAccessibilityStates => IsChosen ? AccessibilityStates.Checked : AccessibilityStates.None;

        protected override CornerRadius DefaultCornerRadius => new(MathF.Max(0, Theme.ControlCornerRadius - Inset));

        protected override void OnRender(DrawingContext context)
        {
            if (IsChosen || !IsEffectivelyEnabled) return;
            var foreground = Theme.Foreground;
            var alpha = IsPressed ? 0.1f : IsPointerOver ? 0.05f : 0;
            if (alpha > 0) context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), foreground.WithAlpha(alpha), CornerRadius);
        }

        internal override void AddDetails(ElementDetails details)
        {
            details.Add("Index", ElementDetails.Number(_index));
            details.Add("Chosen", ElementDetails.Bool(IsChosen));
        }
    }
}
