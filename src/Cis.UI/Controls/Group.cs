using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// Rows that belong together, as settings and forms group them: in a card, with an inset line between each row shown,
/// under a heading and over a note if it has them. The rows are what its content builds (<see cref="Rows"/>), usually
/// <see cref="FormRow"/>s; a row hidden takes its line with it.
/// </summary>
/// <remarks>
/// The heading is smaller and bolder than the text around it, in the secondary color; the note smaller still, and
/// wrapped. Disabling the group dims all of it, as disabling any element does what it holds.
/// </remarks>
public sealed class Group : Element
{
    private readonly StackPanel _stack = new() { Spacing = 8 };
    private readonly GroupLabel _header = new(heading: true) { Margin = new Thickness(4, 0), IsVisible = false, IsAccessibilityHidden = true };
    private readonly Card _card = new() { Padding = new Thickness(0) };
    private readonly GroupRows _rows = new();
    private readonly GroupLabel _footer = new(heading: false) { Margin = new Thickness(4, 0), IsVisible = false, Wrapping = TextWrapping.Wrap };

    public Group()
    {
        _card.Add(_rows);
        _stack.Add(_header);
        _stack.Add(_card);
        _stack.Add(_footer);
        AddChild(_stack);
    }

    /// <summary>The heading over the rows; empty (the default) for none.</summary>
    public string Header
    {
        get => _header.Text;
        set
        {
            if (_header.Text == value) return;
            var had = _header.Text.Length > 0;
            _header.Text = value;
            _header.IsVisible = value.Length > 0;
            // Gaining a heading or losing it, the group joins the accessibility tree as a group or leaves it.
            if (had != (value.Length > 0)) Window?.OnAccessibilityExposureChanged(this);
            else NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>The note under the rows; empty (the default) for none.</summary>
    public string Footer
    {
        get => _footer.Text;
        set
        {
            _footer.Text = value;
            _footer.IsVisible = value.Length > 0;
        }
    }

    /// <summary>The panel the rows go in, one under another.</summary>
    public Panel Rows => _rows;

    /// <summary>How far in from the card's leading edge the lines between rows start: 16 points, a row's own padding.</summary>
    public float SeparatorInset
    {
        get => _rows.Inset;
        set => _rows.Inset = value;
    }

    /// <summary>A group with a heading reads as a group named by it (the heading itself is not read again); one without is
    /// only its rows.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => _header.Text.Length > 0 ? Platform.AccessibilityRole.Group : null;

    protected internal override string? DefaultAccessibilityLabel => _header.Text.Length > 0 ? _header.Text : null;

    /// <summary>The group's heading or note: smaller than the theme's text, the heading bolder.</summary>
    private sealed class GroupLabel(bool heading) : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - (heading ? 1 : 2);

        private protected override float DefaultFontWeight(FontDescription font) => heading ? 600 : font.Weight;

        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }

    /// <summary>The rows, one under another a point apart, with a line in each gap between two shown.</summary>
    private sealed class GroupRows : StackPanel
    {
        private float _inset = 16;

        public GroupRows() => Spacing = 1;

        public float Inset
        {
            get => _inset;
            set
            {
                if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "An inset is zero or more, and finite.");
                if (_inset == value) return;
                _inset = value;
                InvalidateVisual();
            }
        }

        protected override void ArrangeOverride(Rect content)
        {
            base.ArrangeOverride(content);
            // The lines sit between the rows as they are now placed.
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            Element? above = null;
            foreach (var row in Children)
            {
                if (!row.IsVisible) continue;
                if (above is not null)
                {
                    var y = above.Bounds.Bottom;
                    var line = new Rect(_inset, y, Bounds.Width - _inset, row.Bounds.Y - y);
                    if (line.Width > 0 && line.Height > 0) context.FillRectangle(line, Theme.Border);
                }
                above = row;
            }
        }
    }
}
