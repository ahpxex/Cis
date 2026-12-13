using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>How a <see cref="Badge"/> stands out.</summary>
public enum BadgeStyle
{
    /// <summary>Quietly: secondary text on a tint of it. A count, a tag.</summary>
    Neutral,

    /// <summary>In the accent color: something new, something to look at.</summary>
    Accent,

    /// <summary>In the theme's error color: something wrong, something waiting.</summary>
    Error,
}

/// <summary>
/// A short piece of text in a pill: a count beside a tab, a "New" on a tile, a tag. Smaller and bolder than the text
/// around it, colored by its <see cref="Style"/>; a background or foreground of its own takes the place of the
/// style's. It is one line: given less room than its text needs, the text ends in an ellipsis rather than the pill
/// growing a second line. It reads as its text.
/// </summary>
public sealed class Badge : Element
{
    private readonly BadgeText _label = new();
    private BadgeStyle _style;

    public Badge()
    {
        AddChild(_label);
    }

    public Badge(string text)
        : this()
    {
        Text = text;
    }

    /// <summary>The text.</summary>
    public string Text
    {
        get => _label.Text;
        set
        {
            if (_label.Text == value) return;
            var wasEmpty = _label.Text.Length == 0;
            _label.Text = value;
            // Becoming empty or no longer empty, the badge leaves the accessibility tree or joins it, as a label does.
            if (wasEmpty != (value.Length == 0)) Window?.OnAccessibilityExposureChanged(this);
            else NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>How it stands out: <see cref="BadgeStyle.Neutral"/> by default.</summary>
    public BadgeStyle Style
    {
        get => _style;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a badge style.");
            if (_style == value) return;
            _style = value;
            InvalidateVisualTree();
        }
    }

    protected override Thickness DefaultPadding => new(7, 1);

    // A pill: half its height, however tall its text makes it (more than it can be, which a corner radius caps).
    protected override CornerRadius DefaultCornerRadius => new(1000);

    protected internal override Brush? ContentForeground => base.ContentForeground ?? _style switch
    {
        BadgeStyle.Accent => Theme.AccentForeground,
        BadgeStyle.Error => Theme.ErrorForeground,
        _ => Theme.SecondaryForeground,
    };

    /// <summary>A filled badge fades with its fill while disabled, rather than its words turning gray on it.</summary>
    protected internal override Brush? DisabledContentForeground => _style switch
    {
        BadgeStyle.Accent => Theme.Disabled(Theme.AccentForeground),
        BadgeStyle.Error => Theme.Disabled(Theme.ErrorForeground),
        _ => null,
    };

    protected internal override AccessibilityRole? DefaultAccessibilityRole => _label.Text.Length == 0 ? null : Platform.AccessibilityRole.Text;

    protected internal override string? DefaultAccessibilityLabel => _label.Text;

    protected override void OnRender(DrawingContext context)
    {
        if (Background is not null) return;
        var fill = _style switch
        {
            BadgeStyle.Accent => Theme.Accent,
            BadgeStyle.Error => Theme.ErrorFill,
            // A tint of the secondary text color: on any background, a shade darker in light themes and lighter in dark.
            _ => Theme.SecondaryForeground.WithAlpha(0.16f),
        };
        context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), IsEffectivelyEnabled ? fill : Theme.Disabled(fill), CornerRadius);
    }

    internal override void AddDetails(ElementDetails details) => details.Add("Style", _style.ToString());

    /// <summary>The badge's text: smaller and bolder than the theme's, on one line.</summary>
    private sealed class BadgeText : Label
    {
        public BadgeText()
        {
            MaxLines = 1;
        }

        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;

        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }
}
