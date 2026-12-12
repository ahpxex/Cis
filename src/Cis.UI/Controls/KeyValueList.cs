using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// Facts in two columns, as an info panel lists them: each <see cref="KeyValue"/> row's key on the left in the
/// secondary color, its value beside it, the keys' column as wide as the widest key (no more than two fifths of the
/// width, past which keys wrap) so the values line up. Other elements among the rows take the whole width.
/// </summary>
public sealed class KeyValueList : Panel
{
    private float _rowSpacing = 6;
    private float _columnSpacing = 12;

    /// <summary>The space between one row and the next: 6 points by default.</summary>
    public float RowSpacing
    {
        get => _rowSpacing;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A spacing is zero or more, and finite.");
            if (_rowSpacing == value) return;
            _rowSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The space between the keys' column and the values': 12 points by default.</summary>
    public float ColumnSpacing
    {
        get => _columnSpacing;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A spacing is zero or more, and finite.");
            if (_columnSpacing == value) return;
            _columnSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The width of the keys' column, as last measured.</summary>
    internal float KeyWidth { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        // The widest key, as wide as it asks, up to two fifths of a bounded width.
        var keys = 0f;
        foreach (var child in Children)
        {
            if (child is not KeyValue { IsVisible: true } row) continue;
            row.KeyLabel.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            keys = MathF.Max(keys, row.KeyLabel.DesiredSize.Width);
        }
        if (float.IsFinite(available.Width)) keys = MathF.Min(keys, MathF.Max(0, (available.Width - _columnSpacing) * 0.4f));
        KeyWidth = keys;

        var width = 0f;
        var height = 0f;
        var shown = 0;
        foreach (var child in Children)
        {
            if (child is KeyValue row && (row.KeyWidth != keys || row.ColumnSpacing != _columnSpacing))
            {
                row.KeyWidth = keys;
                row.ColumnSpacing = _columnSpacing;
                // What the row's measure reads changed, though the size it is given didn't.
                row.RemeasureNextTime();
            }
            child.Measure(new Size(available.Width, float.PositiveInfinity));
            if (!child.IsVisible) continue;
            width = MathF.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
            shown++;
        }
        if (shown > 1) height += _rowSpacing * (shown - 1);
        return new Size(width, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var y = content.Y;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                child.Arrange(new Rect(content.X, y, 0, 0));
                continue;
            }
            var height = child.DesiredSize.Height;
            child.Arrange(new Rect(content.X, y, content.Width, height));
            y += height + _rowSpacing;
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("RowSpacing", ElementDetails.Number(_rowSpacing));
        details.Add("ColumnSpacing", ElementDetails.Number(_columnSpacing));
        details.Add("KeyWidth", ElementDetails.Number(KeyWidth));
    }
}

/// <summary>
/// A row of a <see cref="KeyValueList"/>: what a fact is (<see cref="Key"/>, in the secondary color) and what it is
/// (<see cref="Value"/>, wrapped), and under the value whatever else is put in <see cref="Values"/> (a badge, a link).
/// Outside a list, its key's column is as wide as its key.
/// </summary>
public sealed class KeyValue : Element
{
    private readonly KeyText _key = new() { Wrapping = TextWrapping.Wrap };
    private readonly StackPanel _values = new() { Spacing = 4 };
    private readonly Label _value = new() { Wrapping = TextWrapping.Wrap, IsVisible = false };

    public KeyValue()
    {
        _values.Add(_value);
        AddChild(_key);
        AddChild(_values);
    }

    /// <summary>What the fact is.</summary>
    public string Key
    {
        get => _key.Text;
        set => _key.Text = value;
    }

    /// <summary>What it is; empty (the default) for none, when <see cref="Values"/> shows it.</summary>
    public string Value
    {
        get => _value.Text;
        set
        {
            _value.Text = value;
            _value.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The panel the value is in, one thing under another: what else a row shows goes here, after the value's text.</summary>
    public Panel Values => _values;

    internal Label KeyLabel => _key;

    /// <summary>The width of the key's column, as the list gives it; NaN outside a list, for the key's own width.</summary>
    internal float KeyWidth { get; set; } = float.NaN;

    internal float ColumnSpacing { get; set; } = 12;

    protected override Size MeasureOverride(Size available)
    {
        var keys = KeyWidth;
        if (float.IsNaN(keys))
        {
            _key.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            keys = _key.DesiredSize.Width;
            if (float.IsFinite(available.Width)) keys = MathF.Min(keys, MathF.Max(0, (available.Width - ColumnSpacing) * 0.4f));
        }
        _key.Measure(new Size(keys, float.PositiveInfinity));
        var rest = MathF.Max(0, available.Width - keys - ColumnSpacing);
        _values.Measure(new Size(rest, float.PositiveInfinity));
        return new Size(keys + ColumnSpacing + _values.DesiredSize.Width, MathF.Max(_key.DesiredSize.Height, _values.DesiredSize.Height));
    }

    protected override void ArrangeOverride(Rect content)
    {
        var keys = MathF.Min(_key.DesiredSize.Width, content.Width);
        var column = float.IsNaN(KeyWidth) ? keys : MathF.Min(KeyWidth, content.Width);
        _key.Arrange(new Rect(content.X, content.Y, column, _key.DesiredSize.Height));
        var x = content.X + column + ColumnSpacing;
        _values.Arrange(new Rect(x, content.Y, MathF.Max(0, content.Right - x), _values.DesiredSize.Height));
    }

    /// <summary>The key: in the secondary color.</summary>
    private sealed class KeyText : Label
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }
}
