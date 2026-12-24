using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The window's minimize, maximize and close buttons, which the window draws where the system draws none over an
/// overlaid title bar (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>, Windows): a row at the right end of the
/// title bar's strip (the top safe-area inset), over the content and the popups, as the system's own buttons are.
/// </summary>
/// <remarks>
/// <para>
/// They are the window's, not the app's: always there and pressable, a modal in the window included (as the system's
/// buttons are with a dialog drawn in the window), never focused or tabbed to; assistive technology reads them as
/// buttons. The window tells the system where they are (<see cref="IViewHandler.HitTestWindow"/>), so it treats them
/// as its own: on Windows 11, hovering the maximize button shows the snap layouts.
/// </para>
/// <para>
/// They look as Windows 11's do: <see cref="ButtonWidth"/> points wide and the strip's height, glyphs ten points
/// across drawn with lines one device pixel wide in the theme's text color (fainter while the window doesn't have the
/// keyboard), a tint under the pointer, and the close button red under it. The theme is the window's, or the one of
/// <see cref="Window.Appearance"/> where it says otherwise (<see cref="FollowAppearance"/>).
/// </para>
/// </remarks>
internal sealed class WindowButtons : Element
{
    /// <summary>How wide each button is.</summary>
    public const float ButtonWidth = 46;

    private readonly Window _window;
    private readonly WindowButton _minimize;
    private readonly WindowButton _maximize;
    private readonly WindowButton _close;

    public WindowButtons(Window window)
    {
        _window = window;
        _minimize = new WindowButton(WindowRegion.MinimizeButton) { AccessibilityLabel = "Minimize" };
        _maximize = new WindowButton(WindowRegion.MaximizeButton);
        _close = new WindowButton(WindowRegion.CloseButton) { AccessibilityLabel = "Close" };
        _minimize.Click += () => _ = _window.Minimize();
        _maximize.Click += () => _ = _window.IsMaximized ? _window.Restore() : _window.Maximize();
        _close.Click += _window.CloseAsUser;
        AddChild(_minimize);
        AddChild(_maximize);
        AddChild(_close);
        Update();
        FollowAppearance();
    }

    /// <summary>
    /// Draws the buttons in what is under them: the window's theme, unless the app says the title bar's strip is the
    /// other of light and dark (<see cref="Window.Appearance"/>, a dark page running up under the buttons of a window
    /// whose theme is light), where they take the framework's theme of that (<see cref="Theme.For(ColorScheme)"/>), as the system's
    /// own buttons follow it where the system draws them.
    /// </summary>
    public void FollowAppearance()
    {
        if (_window.StripAppearance is { } scheme) Theme = Theme.For(scheme);
        else ClearTheme();
    }

    /// <summary>
    /// Shows what the window can do now: minimize and maximize, each disabled where the window can't (both gone where
    /// it can do neither), as Windows does; close, disabled where it can't; maximize as restore while maximized. The
    /// glyphs fade while the window doesn't have the keyboard.
    /// </summary>
    public void Update()
    {
        var abilities = _window.Abilities;
        var minimizes = (abilities & WindowAbilities.Minimize) != 0;
        var maximizes = (abilities & (WindowAbilities.Maximize | WindowAbilities.Resize)) == (WindowAbilities.Maximize | WindowAbilities.Resize);
        _minimize.IsVisible = _maximize.IsVisible = minimizes || maximizes;
        _minimize.IsEnabled = minimizes;
        _maximize.IsEnabled = maximizes;
        _close.IsEnabled = (abilities & WindowAbilities.Close) != 0;
        var maximized = _window.IsMaximizedNow;
        _maximize.Restores = maximized;
        _maximize.AccessibilityLabel = maximized ? "Restore" : "Maximize";
        _minimize.InvalidateVisual();
        _maximize.InvalidateVisual();
        _close.InvalidateVisual();
    }

    /// <summary>Whether the window has a title bar's strip to put the buttons in: none in full screen, where they hide.</summary>
    public bool HasStrip
    {
        get => _hasStrip;
        set
        {
            _hasStrip = value;
            HidesItself = !(_hasStrip && _isAsked);
        }
    }

    /// <summary>Whether the app wants them (<see cref="Window.ShowsWindowButtons"/>).</summary>
    public bool IsAsked
    {
        get => _isAsked;
        set
        {
            _isAsked = value;
            HidesItself = !(_hasStrip && _isAsked);
        }
    }

    private bool _hasStrip = true;
    private bool _isAsked = true;

    /// <summary>Which button is at <paramref name="point"/>, in the window's coordinates, if any is.</summary>
    public WindowRegion? RegionAt(Point point)
    {
        if (!IsVisible) return null;
        foreach (var button in (ReadOnlySpan<WindowButton>)[_minimize, _maximize, _close])
        {
            if (button.IsVisible && button.Bounds.Contains(new Point(point.X - Bounds.X, point.Y - Bounds.Y))) return button.Region;
        }
        return null;
    }

    protected override Size MeasureOverride(Size available)
    {
        var count = 0;
        for (var i = 0; i < Children.Length; i++)
        {
            if (!Children[i].IsVisible) continue;
            Children[i].Measure(new Size(ButtonWidth, available.Height));
            count++;
        }
        return new Size(count * ButtonWidth, float.IsFinite(available.Height) ? available.Height : 0);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var x = content.X;
        for (var i = 0; i < Children.Length; i++)
        {
            if (!Children[i].IsVisible) continue;
            Children[i].Arrange(new Rect(x, content.Y, ButtonWidth, content.Height));
            x += ButtonWidth;
        }
    }
}

/// <summary>One of the window's buttons (<see cref="WindowButtons"/>).</summary>
internal sealed class WindowButton : ButtonBase
{
    // Windows 11's close button under the pointer, and pressed.
    private static readonly Color s_closeHover = Color.FromRgb(196, 43, 28);
    private static readonly Color s_closePressed = Color.FromRgba(196, 43, 28, 230);

    public WindowButton(WindowRegion region)
    {
        Region = region;
        Focusable = false;
        FocusOnPress = false;
        Cursor = PointerCursor.Arrow;
    }

    /// <summary>Which of the window's buttons it is, as the system knows it.</summary>
    public WindowRegion Region { get; }

    /// <summary>Whether the maximize button restores the window instead (it is maximized).</summary>
    public bool Restores { get; set; }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var enabled = IsEffectivelyEnabled;
        var pressed = enabled && IsPressed;
        var over = enabled && IsPointerOver;
        var close = Region == WindowRegion.CloseButton;
        if (pressed || over)
        {
            context.FillRectangle(bounds, close ? pressed ? s_closePressed : s_closeHover : pressed ? theme.ControlFillPressed : theme.ControlFillHover);
        }
        var glyph = close && (pressed || over) ? Colors.White : theme.Foreground;
        if (!enabled) glyph = theme.Disabled(glyph);
        else if (Window is { HasFocus: false } && !over) glyph = theme.SecondaryForeground;

        // Lines one device pixel wide, on the device pixels, as the system's glyphs are drawn.
        var scale = LayoutScale;
        var line = 1 / scale;
        var size = MathF.Round(10 * scale) / scale;
        var left = Snap((bounds.Width - size) / 2, scale);
        var top = Snap((bounds.Height - size) / 2, scale);
        var half = line / 2;
        switch (Region)
        {
            case WindowRegion.MinimizeButton:
                {
                    var y = Snap(top + (size / 2), scale) + half;
                    context.DrawLine(new Point(left, y), new Point(left + size, y), line, glyph);
                    break;
                }
            case WindowRegion.MaximizeButton when Restores:
                {
                    // The window restored to, behind the window as it is: two squares, the back one showing at the top right.
                    var front = MathF.Round(8 * scale) / scale;
                    var offset = size - front;
                    context.DrawBorder(new Rect(left, top + offset, front, front), line, glyph, new CornerRadius(line));
                    context.DrawLine(new Point(left + offset, top + half), new Point(left + size - half, top + half), line, glyph);
                    context.DrawLine(new Point(left + size - half, top), new Point(left + size - half, top + front), line, glyph);
                    break;
                }
            case WindowRegion.MaximizeButton:
                context.DrawBorder(new Rect(left, top, size, size), line, glyph, new CornerRadius(line));
                break;
            default:
                context.DrawLine(new Point(left, top), new Point(left + size, top + size), line, glyph, LineCap.Square);
                context.DrawLine(new Point(left + size, top), new Point(left, top + size), line, glyph, LineCap.Square);
                break;
        }
    }

    private static float Snap(float value, float scale) => MathF.Round(value * scale) / scale;
}
