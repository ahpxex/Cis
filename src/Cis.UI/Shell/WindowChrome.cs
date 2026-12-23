using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What a window draws of itself rather than the system, over its content and its popups: its minimize, maximize and
/// close buttons, where the system draws none over an overlaid title bar (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>),
/// its whole title bar under them where the system draws none at all (<see cref="WindowTitleBar"/>,
/// <see cref="IPlatformView.HandlerDrawsTitleBar"/>), and the app's menu bar, where it belongs in the windows (<see cref="IPlatform.MenusInWindows"/>) and the window
/// draws it itself (<see cref="Window.MenuBarVisibility"/>). A root of the
/// window's of its own, laid out across the title bar's strip (the top of the safe area), the buttons at its right end
/// and the menu bar before them (one button is just before them, a row of titles from the strip's start); where the
/// menu bar doesn't go in the strip, it is a row of its own under it (<see cref="Window.MenuBarBand"/>), which the
/// content is laid out below.
/// </summary>
/// <remarks>
/// It is the window's, not the app's: it never takes focus, and assistive technology reads what is in it after the
/// content and the popups. It takes no presses itself: where nothing in it is, a press goes on to what is under it (the
/// content, or the title bar that moves the window).
/// </remarks>
internal sealed class WindowChrome : Element
{
    private readonly Window _window;
    private Rect _strip;
    private Rect _band;

    /// <param name="drawsButtons">Whether it draws the window's buttons.</param>
    /// <param name="drawsTitleBar">Whether it draws the window's whole title bar (<see cref="Window.DrawsTitleBar"/>).</param>
    /// <param name="showsMenuBar">
    /// Whether it may show the app's menu bar (<see cref="Window.DrawableMenuBar"/>): it does while the window draws its
    /// own (<see cref="Window.DrawsOwnMenuBar"/>), following both.
    /// </param>
    public WindowChrome(Window window, bool drawsButtons, bool drawsTitleBar, bool showsMenuBar)
    {
        _window = window;
        if (drawsTitleBar)
        {
            TitleBar = new WindowTitleBar(window);
            AddChild(TitleBar);
        }
        if (drawsButtons)
        {
            Buttons = new WindowButtons(window);
            AddChild(Buttons);
        }
        if (showsMenuBar) Bind(() => window.DrawsOwnMenuBar ? window.DrawableMenuBar : null, ShowMenuBar);
    }

    /// <summary>The window's title bar, where it draws the whole of it.</summary>
    public WindowTitleBar? TitleBar { get; }

    /// <summary>The window's buttons, where it draws them.</summary>
    public WindowButtons? Buttons { get; }

    /// <summary>The app's menu bar, while the window shows one.</summary>
    public WindowMenuBar? MenuBar { get; private set; }

    private void ShowMenuBar(MenuBarModel? model)
    {
        // The binding runs again as what it reads changes (a menu coming or going changes whether the bar has titles):
        // the same bar stays, with a menu open from it or the keyboard at it.
        if (MenuBar?.Model == model) return;
        if (MenuBar is { } old)
        {
            MenuBar = null;
            RemoveChild(old);
            old.Dispose();
        }
        if (model is not null)
        {
            MenuBar = WindowMenuBar.Create(_window, model);
            MenuBar.FollowAppearance();
            // Over the title bar the window draws, before the window's buttons.
            InsertChild(TitleBar is null ? 0 : 1, MenuBar);
        }
        _window.OnMenuBarChanged();
    }

    /// <summary>
    /// Where its parts go, in the window's coordinates: <paramref name="strip"/>, the title bar's strip (empty where
    /// there is none), the buttons at its right end and the menu bar before them where <paramref name="band"/> is empty;
    /// else the menu bar across <paramref name="band"/>.
    /// </summary>
    public void Place(Rect strip, Rect band)
    {
        if (strip == _strip && band == _band) return;
        _strip = strip;
        _band = band;
        // Without a strip (in full screen), there are no buttons: neither drawn nor read; nor a title bar.
        Buttons?.HasStrip = strip.Height > 0;
        TitleBar?.IsVisible = strip.Height > 0;
        InvalidateMeasure();
    }

    /// <summary>
    /// The window's theme or appearance changed: what is drawn over the title bar's strip is drawn in what is under it,
    /// the window's theme or the other of light and dark (<see cref="Window.Appearance"/>).
    /// </summary>
    public void FollowAppearance()
    {
        Buttons?.FollowAppearance();
        MenuBar?.FollowAppearance();
    }

    /// <summary>The window got or lost the keyboard: what fades without it is drawn again.</summary>
    public void UpdateActive()
    {
        TitleBar?.UpdateActive();
        MenuBar?.UpdateActive();
    }

    protected override Size MeasureOverride(Size available)
    {
        Buttons?.Measure(new Size(float.PositiveInfinity, _strip.Height));
        var taken = Buttons?.DesiredSize.Width ?? 0;
        if (MenuBar is { } bar)
        {
            bar.HasOwnRow = _band.Height > 0;
            bar.Measure(!bar.HasOwnRow ? new Size(MathF.Max(0, _strip.Width - taken), _strip.Height) : _band.Size);
            // One button is before the window's, and the title clear of it too.
            if (bar is MenuBarButton { HasOwnRow: false }) taken += bar.DesiredSize.Width;
        }
        if (TitleBar is { } titleBar)
        {
            titleBar.ButtonsWidth = taken;
            titleBar.Measure(_strip.Size);
        }
        return new Size(MathF.Max(_strip.Right, _band.Right), MathF.Max(_strip.Bottom, _band.Bottom));
    }

    protected override void ArrangeOverride(Rect content)
    {
        TitleBar?.Arrange(_strip);
        var buttonsWidth = 0f;
        if (Buttons is { } buttons)
        {
            buttonsWidth = buttons.DesiredSize.Width;
            buttons.Arrange(new Rect(_strip.Right - buttonsWidth, _strip.Y, buttonsWidth, _strip.Height));
        }
        if (MenuBar is not { } bar) return;
        var room = MathF.Max(0, _strip.Width - buttonsWidth);
        if (bar.HasOwnRow) bar.Arrange(_band);
        else if (bar is MenuBarButton) bar.Arrange(new Rect(_strip.X + room - bar.DesiredSize.Width, _strip.Y, bar.DesiredSize.Width, _strip.Height));
        else bar.Arrange(new Rect(_strip.X, _strip.Y, room, _strip.Height));
    }
}
