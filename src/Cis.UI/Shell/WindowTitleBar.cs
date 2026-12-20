using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The window's title bar, where the window draws the whole of it as the system draws none
/// (<see cref="IPlatformView.HandlerDrawsTitleBar"/>, Linux compositors that leave frames to apps): the strip across the
/// top of the safe area in the theme's <see cref="Theme.Muted"/>, a line of <see cref="Theme.Border"/> under it, and
/// the window's title in semibold, centered on the window where it fits, else moved left of the window's buttons (which
/// <see cref="WindowChrome"/> lays out over its right end) and cut short with an ellipsis, and left out where not even
/// that fits. The title is fainter while the window doesn't have
/// the keyboard, as the buttons' glyphs are.
/// </summary>
/// <remarks>
/// It takes no presses: a press on it is on the title bar, which moves the window, maximizes it with a double press
/// and shows the system's window menu with the secondary button (the platform does these). Assistive technology reads
/// the window's title from the window, so the bar itself isn't read.
/// </remarks>
internal sealed class WindowTitleBar : Element
{
    /// <summary>The least space kept between the title and either end of the bar, besides the buttons' room.</summary>
    private const float TitleMargin = 12;

    private readonly Window _window;
    private readonly Label _title;

    public WindowTitleBar(Window window)
    {
        _window = window;
        _title = new Label { Text = window.Title, MaxLines = 1, FontWeight = 600, IsAccessibilityHidden = true };
        AddChild(_title);
        UpdateActive();
    }

    /// <summary>The room at each end kept free of the title: the buttons' width, so the title stays centered on the window.</summary>
    public float ButtonsWidth
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The window got or lost the keyboard: the title fades while it doesn't have it.</summary>
    public void UpdateActive() => _title.Style = _window.HasFocus ? LabelStyle.Standard : LabelStyle.Secondary;

    protected override Size MeasureOverride(Size available)
    {
        var room = TitleRoom(available.Width);
        _title.Measure(new Size(room, available.Height));
        // Too narrow even for an ellipsis: no title, rather than one running out of its room.
        _title.IsPutAway = _title.DesiredSize.Width > room;
        return available;
    }

    protected override void ArrangeOverride(Rect content)
    {
        var size = _title.DesiredSize;
        // Centered on the window where it can be, else as near as it gets, kept clear of the buttons.
        var x = Math.Clamp((content.Width - size.Width) / 2, TitleMargin, MathF.Max(TitleMargin, TitleMargin + TitleRoom(content.Width) - size.Width));
        _title.Arrange(new Rect(content.X + x, content.Y + (content.Height - size.Height) / 2, size.Width, size.Height));
    }

    /// <summary>The room for the title in a bar <paramref name="width"/> wide: between its left end and the buttons, a margin from each.</summary>
    private float TitleRoom(float width) => MathF.Max(0, width - ButtonsWidth - 2 * TitleMargin);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), theme.Muted);
        var line = 1 / MathF.Max(1, _window.LayoutScale);
        context.FillRectangle(new Rect(0, Bounds.Height - line, Bounds.Width, line), theme.Border);
    }
}
