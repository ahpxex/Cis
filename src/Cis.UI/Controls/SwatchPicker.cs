using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A few colors to choose from, as discs side by side, of which one is chosen: a list's color, an accent, a
/// highlight's. The chosen disc is ringed in its own color.
/// </summary>
/// <remarks>
/// <para>
/// The discs are <see cref="SwatchSize"/> across with <see cref="Spacing"/> between them, in as many lines as the width
/// given needs. Each is named (<see cref="Names"/>) for assistive technology, as a color shows nothing to read.
/// </para>
/// <para>
/// It is one stop for Tab, as a set of radio buttons is: the left and right arrow keys choose the previous or next
/// color, the up and down ones the color above or below (the previous or next, in one line), Home and End the first
/// and last. A press on a disc chooses it once released over it, as a button's does. It reads as a radio
/// group (give it an <see cref="Element.AccessibilityLabel"/> saying what the color is for) of radio buttons, the
/// chosen one checked; pressing one from assistive technology chooses it.
/// </para>
/// </remarks>
public class SwatchPicker : Element
{
    private IReadOnlyList<Color> _colors = [];
    private IReadOnlyList<string> _names = [];
    private int _selectedIndex = -1;
    private float _swatchSize = 22;
    private float _spacing = 6;
    private int _columns = 1;

    public SwatchPicker()
    {
        Focusable = true;
    }

    /// <summary>The colors to choose from, in order. Setting the same colors again changes nothing.</summary>
    /// <remarks>
    /// Setting fewer colors makes no choice if the one made is past the end of them (<see cref="SelectedIndexChanged"/>
    /// is raised).
    /// </remarks>
    public IReadOnlyList<Color> Colors
    {
        get => _colors;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_colors, value) || _colors.SequenceEqual(value)) return;
            var countChanged = value.Count != _colors.Count;
            _colors = value;
            UpdateSwatches();
            if (countChanged) InvalidateMeasure();
            if (_selectedIndex >= value.Count) SelectedIndex = -1;
        }
    }

    /// <summary>
    /// What each color is called, by index, naming its disc to assistive technology; a color without a name is read by
    /// its number. Setting the same names again changes nothing.
    /// </summary>
    public IReadOnlyList<string> Names
    {
        get => _names;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_names, value) || _names.SequenceEqual(value)) return;
            _names = value;
            UpdateSwatches();
        }
    }

    /// <summary>Which of <see cref="Colors"/> is chosen; -1 for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is less than -1, or isn't one of the colors'.</exception>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, _colors.Count);
            if (_selectedIndex == value) return;
            var was = _selectedIndex;
            _selectedIndex = value;
            if (was >= 0 && was < ChildCount) ((Swatch)GetChild(was)).ChosenChanged();
            if (value >= 0) ((Swatch)GetChild(value)).ChosenChanged();
            // The focus ring goes around the chosen disc.
            InvalidateVisual();
            SelectedIndexChanged?.Invoke(value);
        }
    }

    /// <summary>Raised with the new index whenever the choice changes: chosen by the user, or set.</summary>
    public event Action<int>? SelectedIndexChanged;

    /// <summary>How wide each disc is, ring included, in logical units; 22 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The size isn't positive and finite.</exception>
    public float SwatchSize
    {
        get => _swatchSize;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A swatch size is positive and finite.");
            if (_swatchSize == value) return;
            _swatchSize = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The space between discs, and between lines of them; 6 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The spacing is negative or not finite.</exception>
    public float Spacing
    {
        get => _spacing;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A spacing is zero or more, and finite.");
            if (_spacing == value) return;
            _spacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>One disc per color, the ones there kept and shown afresh, the ones past the end removed.</summary>
    private void UpdateSwatches()
    {
        var count = _colors.Count;
        while (ChildCount > count)
        {
            var last = GetChild(ChildCount - 1);
            RemoveChildAt(ChildCount - 1);
            last.Dispose();
        }
        for (var i = 0; i < count; i++)
        {
            if (i == ChildCount) AddChild(new Swatch(this, i));
            ((Swatch)GetChild(i)).Show(_colors[i], i < _names.Count ? _names[i] : null);
        }
    }

    /// <summary>Chooses disc <paramref name="index"/>: what pressing it does.</summary>
    internal void Choose(int index) => SelectedIndex = index;

    /// <summary>How many discs fit on a line of <paramref name="width"/>: at least one.</summary>
    private int ColumnsIn(float width) =>
        float.IsFinite(width) ? Math.Max(1, (int)MathF.Floor((width + _spacing) / (_swatchSize + _spacing))) : int.MaxValue;

    /// <summary>The discs in a line, or in as many lines as the width needs.</summary>
    protected override Size MeasureOverride(Size available)
    {
        var count = ChildCount;
        if (count == 0) return Size.Zero;
        var size = new Size(_swatchSize, _swatchSize);
        foreach (var child in Children) child.Measure(size);
        var columns = Math.Min(count, ColumnsIn(available.Width));
        var lines = (count + columns - 1) / columns;
        return new Size((columns * _swatchSize) + ((columns - 1) * _spacing), (lines * _swatchSize) + ((lines - 1) * _spacing));
    }

    protected override void ArrangeOverride(Rect content)
    {
        _columns = Math.Min(Math.Max(1, ChildCount), ColumnsIn(content.Width));
        var step = _swatchSize + _spacing;
        for (var i = 0; i < ChildCount; i++)
        {
            GetChild(i).Arrange(new Rect(content.X + (i % _columns * step), content.Y + (i / _columns * step), _swatchSize, _swatchSize));
        }
    }

    /// <summary>The focus ring, around the chosen disc (the first while none is).</summary>
    protected override void OnRender(DrawingContext context)
    {
        if (!IsFocusVisible || ChildCount == 0) return;
        var swatch = GetChild(Math.Max(0, _selectedIndex)).Bounds;
        // A point clear of the disc's own ring, so the two read apart.
        context.DrawFocusRing(Theme, swatch.Center, (swatch.Width / 2) + 1);
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None || _colors.Count == 0) return;
        var last = _colors.Count - 1;
        // In one line, up and down step as left and right do; in several, they go to the disc above or below.
        var line = _columns < _colors.Count ? _columns : 1;
        int? next = e.Key switch
        {
            _ when _selectedIndex < 0 && e.Key is Key.ArrowRight or Key.ArrowDown => 0,
            _ when _selectedIndex < 0 && e.Key is Key.ArrowLeft or Key.ArrowUp => last,
            Key.ArrowRight => Math.Min(last, _selectedIndex + 1),
            Key.ArrowLeft => Math.Max(0, _selectedIndex - 1),
            Key.ArrowDown => _selectedIndex + line <= last ? _selectedIndex + line : _selectedIndex,
            Key.ArrowUp => _selectedIndex - line >= 0 ? _selectedIndex - line : _selectedIndex,
            Key.Home => 0,
            Key.End => last,
            _ => null,
        };
        if (next is not { } index) return;
        e.Handled = true;
        SelectedIndex = index;
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.RadioGroup;

    /// <summary>The chosen swatch, which the arrows move from.</summary>
    protected internal override Element? AccessibilityFocusedItem => _selectedIndex < 0 ? null : Children[_selectedIndex];

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Colors", ElementDetails.Number(_colors.Count));
        details.Add("SelectedIndex", ElementDetails.Number(_selectedIndex));
        details.Add("SwatchSize", ElementDetails.Number(_swatchSize));
    }

    /// <summary>
    /// One color: a disc, ringed in its color while chosen, the ring showing faintly under the pointer or while pressed.
    /// It reads as a radio button named by the color's name.
    /// </summary>
    private sealed class Swatch : ButtonBase
    {
        // The ring's width, and the gap between it and the disc.
        private const float Ring = 2;
        private const float Gap = 2;

        private readonly SwatchPicker _owner;
        private readonly int _index;
        private Color _color;

        public Swatch(SwatchPicker owner, int index)
        {
            _owner = owner;
            _index = index;
            // The picker has the keyboard; a press here moves focus to it.
            Focusable = false;
        }

        private bool IsChosen => _owner._selectedIndex == _index;

        public void Show(Color color, string? name)
        {
            if (_color != color)
            {
                _color = color;
                InvalidateVisual();
            }
            AccessibilityLabel = name ?? $"Color {_index + 1}";
        }

        public void ChosenChanged()
        {
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }

        protected override Thickness DefaultPadding => default;

        protected override void OnClick()
        {
            _owner.Choose(_index);
            base.OnClick();
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.RadioButton;

        protected internal override AccessibilityStates DefaultAccessibilityStates => IsChosen ? AccessibilityStates.Checked : AccessibilityStates.None;

        protected internal override bool HitTestCore(Point point) => true;

        /// <summary>
        /// The disc, inside where the ring goes so it keeps its size as it is chosen, with a faint edge so a color close
        /// to the background still shows where it ends; the ring around it.
        /// </summary>
        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var enabled = IsEffectivelyEnabled;
            var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
            var outer = MathF.Min(Bounds.Width, Bounds.Height) / 2;
            var disc = MathF.Max(1, outer - Ring - Gap);
            var color = enabled ? _color : _color.WithAlpha(_color.A * 0.4f);
            context.FillCircle(center, disc, color);
            context.DrawCircleOutline(center, disc - 0.25f, 0.5f, theme.Foreground.WithAlpha(enabled ? 0.15f : 0.06f));
            var ring = IsChosen ? 1f : !enabled ? 0 : IsPressed ? 0.5f : IsPointerOver ? 0.3f : 0;
            if (ring > 0)
            {
                var ringColor = RingColor(theme);
                if (!enabled) ringColor = ringColor.WithAlpha(ringColor.A * 0.4f);
                context.DrawCircleOutline(center, outer - (Ring / 2), Ring, ringColor.WithAlpha(ringColor.A * ring));
            }
        }

        /// <summary>
        /// The color itself, unless it is about as light as what is behind (white on a light page or card, black on a
        /// dark one): then the secondary text color, so the ring shows. Colors that differ in hue alone, as yellow on a
        /// light page, show well enough in their own.
        /// </summary>
        private Color RingColor(Theme theme)
        {
            var onBackground = theme.Background.Over(_color);
            var onSurface = theme.Surface.Over(_color);
            const float Visible = 1.25f;
            return Color.ContrastRatio(onBackground, theme.Background) < Visible || Color.ContrastRatio(onSurface, theme.Surface) < Visible
                ? theme.SecondaryForeground
                : _color;
        }

        internal override void AddDetails(ElementDetails details)
        {
            details.Add("Index", ElementDetails.Number(_index));
            details.Add("Chosen", ElementDetails.Bool(IsChosen));
        }
    }
}
