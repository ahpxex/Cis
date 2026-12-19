using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A text box for searching: a magnifying glass at its leading end, "Search" while empty (or a placeholder of its own),
/// and while it has text a button at its trailing end that clears it, as Escape does. It is a <see cref="TextBox"/>:
/// it takes focus, shows the focus ring, reads as a text field and binds its text as one does; the glass and the
/// button sit in its padding, where scrolled text doesn't show.
/// </summary>
/// <remarks>
/// Escape with no text goes on as in any text box (an app's <see cref="TextBox.Canceled"/>, or the system), so a dialog
/// or a popup holding the box still closes on it. The clear button isn't a Tab stop: a press on it clears the text and
/// leaves the keyboard in the box.
/// </remarks>
public sealed class SearchBox : TextBox
{
    private const float Inset = 8;
    private const float Gap = 6;
    private const float ClearSize = 16;

    private readonly SecondaryBox _glass = new();
    private readonly Icon _glassIcon = new() { Source = Icons.Search };
    private readonly Button _clear;

    public SearchBox()
        : this("")
    {
    }

    public SearchBox(string text)
        : base(text)
    {
        InputKind = TextInputKind.Search;
        Placeholder = "Search";
        _glass.Add(_glassIcon);
        _clear = new Button(new SecondaryBox { new Icon { Source = Icons.Close, Size = 10 } })
        {
            Style = ButtonStyle.Plain,
            Focusable = false,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(ClearSize / 2),
            Cursor = PointerCursor.Arrow,
            AccessibilityLabel = "Clear",
            IsVisible = text.Length > 0,
        };
        _clear.Click += Clear;
        AddChild(_glass);
        AddChild(_clear);
        TextChanged += _ => ShowClear();
    }

    /// <summary>Clears the text, as the clear button and Escape do, and keeps the keyboard in the box.</summary>
    public void Clear()
    {
        if (IsReadOnly) return;
        Text = "";
        if (Window is not null && !IsFocused && IsEffectivelyEnabled) Focus();
    }

    /// <summary>The clear button shows while there is text to clear.</summary>
    private void ShowClear() => _clear.IsVisible = Text.Length > 0 && !IsReadOnly;

    private protected override void OnReadOnlyChanged() => ShowClear();

    private float GlassSize => MathF.Round(ScaleFontSize(float.IsNaN(FontSize) ? Theme.FontSize : FontSize));

    protected override Thickness DefaultPadding
    {
        get
        {
            var padding = base.DefaultPadding;
            // Room for the glass before the text and the button after it, whether or not the button shows, so the text
            // doesn't move as it appears.
            return new Thickness(Inset + GlassSize + Gap, padding.Top, Inset + ClearSize, padding.Bottom);
        }
    }

    private protected override Rect TextClip
    {
        get
        {
            var padding = Padding;
            var clip = base.TextClip;
            return new Rect(padding.Left - 2, clip.Y, MathF.Max(0, Bounds.Width - padding.Left - padding.Right + 4), clip.Height);
        }
    }

    /// <summary>Where the text shows, for tests.</summary>
    internal Rect TextArea => TextClip;

    protected override Size MeasureOverride(Size available)
    {
        var size = base.MeasureOverride(available);
        _glassIcon.Size = GlassSize;
        _glass.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
        _clear.Measure(new Size(ClearSize, ClearSize));
        return size;
    }

    protected override void ArrangeOverride(Rect content)
    {
        var height = Bounds.Height;
        var glass = _glass.DesiredSize;
        _glass.Arrange(new Rect(Inset, MathF.Round((height - glass.Height) / 2), glass.Width, glass.Height));
        _clear.Arrange(new Rect(Bounds.Width - Inset - ClearSize + 2, MathF.Round((height - ClearSize) / 2), ClearSize, ClearSize));
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Escape clears what was typed; with nothing typed, it goes on.
        if (e.Handled || e.Key != Key.Escape || e.Modifiers != KeyModifiers.None || Text.Length == 0 || IsReadOnly) return;
        Clear();
        e.Handled = true;
    }

    /// <summary>Holds the glass or the clear button's cross, drawing it in the secondary color (or the disabled one).</summary>
    private sealed class SecondaryBox : Box
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }
}
