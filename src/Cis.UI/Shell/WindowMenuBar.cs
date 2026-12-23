using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The app's menu bar as a window draws it, where it belongs in the windows (<see cref="IPlatform.MenusInWindows"/>): a
/// row of the menus' titles (<see cref="MenuBarStrip"/>, Windows) or one button that opens them all
/// (<see cref="MenuBarButton"/>, Linux). Part of the window's chrome (<see cref="WindowChrome"/>) where the window draws
/// it itself (<see cref="Window.MenuBarVisibility"/>): in the title bar's strip, or a row of its own along the top, above
/// the content (<see cref="HasOwnRow"/>); or where the app placed it in the content (<see cref="AppMenuBar"/>).
/// </summary>
/// <remarks>
/// Focus stays with what had it while a menu is open: the menu keeps its focus (<see cref="Popup.FocusKeeper"/>), so the
/// element isn't told it lost focus, and what an item does runs with focus back there. While a modal shown in the window
/// that isn't one of its own menus is open (a dialog), it is disabled and inert: it isn't hit or read.
/// </remarks>
internal abstract class WindowMenuBar : Element
{
    private bool _hasOwnRow;

    private protected WindowMenuBar(Window window, MenuBarModel model)
    {
        Host = window;
        Model = model;
    }

    /// <summary>The menu bar for <paramref name="window"/>, drawn as <paramref name="model"/> says.</summary>
    public static WindowMenuBar Create(Window window, MenuBarModel model) =>
        model.Style == WindowMenuStyle.Button ? new MenuBarButton(window, model) : new MenuBarStrip(window, model);

    /// <summary>The window it is drawn in, whether it is in its tree now or not.</summary>
    private protected Window Host { get; }

    /// <summary>The app's menu bar it draws.</summary>
    internal MenuBarModel Model { get; }

    /// <summary>
    /// How tall the bar's own row is in <paramref name="theme"/>, where it isn't in the title bar: a line of the theme's
    /// text, at the size it shows at for the user's <paramref name="textScale"/>, with room above and below, as a
    /// control's height is.
    /// </summary>
    public static float BandHeight(Theme theme, float textScale) => BandHeightFor(TextScaling.Apply(theme.FontSize, textScale));

    /// <summary>The height of the bar's own row as the bar is now, its text at the size it shows at.</summary>
    private protected float OwnBandHeight => BandHeightFor(ScaleFontSize(Theme.FontSize));

    /// <summary>The height of a row holding a line of text of <paramref name="textSize"/>.</summary>
    private static float BandHeightFor(float textSize) => (2 * textSize) + 4;

    /// <summary>
    /// Whether it is a row of its own along the top of the window, under the title bar (the window's background, a line
    /// under it), rather than laid out in the title bar's strip or where the content placed it (<see cref="AppMenuBar"/>),
    /// with no background of its own.
    /// </summary>
    public bool HasOwnRow
    {
        get => _hasOwnRow;
        set
        {
            if (_hasOwnRow == value) return;
            _hasOwnRow = value;
            FollowAppearance();
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Whether it is in use: a menu of it is open, or the keyboard is at it.</summary>
    internal abstract bool IsActive { get; }

    /// <summary>Closes the menu open from it, if any, and ends the keyboard being at it.</summary>
    internal abstract void Deactivate();

    /// <summary>A key, before the focused element has it. Whether the bar took it.</summary>
    internal abstract bool OnKeyBeforeElements(in KeyEvent e);

    /// <summary>A key the elements left. Whether the bar took it.</summary>
    internal abstract bool OnKeyAfterElements(in KeyEvent e);

    /// <summary>A press anywhere in the window.</summary>
    internal virtual void OnPointerPressed()
    {
    }

    /// <summary>
    /// A press on <paramref name="hit"/>, before popups close for it: whether it switched to another of the bar's menus,
    /// and goes no further.
    /// </summary>
    internal virtual bool SwitchOnPress(Element? hit) => false;

    /// <summary>The window lost the keyboard: the bar's use ends (an open menu closes as the window turns away).</summary>
    internal virtual void OnWindowDeactivated()
    {
    }

    /// <summary>The window got or lost the keyboard: what fades without it is drawn again.</summary>
    internal virtual void UpdateActive()
    {
    }

    /// <summary>What it is drawn over may be another of light and dark now (<see cref="Window.Appearance"/>, <see cref="HasOwnRow"/>).</summary>
    internal virtual void FollowAppearance()
    {
    }

    /// <summary>
    /// The modals shown in the window changed: while one that isn't the bar's own menu is in charge (a dialog), the bar
    /// is disabled and inert.
    /// </summary>
    internal void UpdateBlocked()
    {
        var modal = Host.ActiveModal;
        var blocked = modal is not null && !Window.IsLogicallyWithin(modal, this);
        if (blocked == IsInert) return;
        if (blocked) Deactivate();
        IsInert = blocked;
        IsEnabled = !blocked;
    }

    protected override void OnRender(DrawingContext context)
    {
        if (!_hasOwnRow) return;
        // A row of its own: the window's background, a line under it.
        var theme = Theme;
        var line = 1 / LayoutScale;
        context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), theme.Background);
        context.FillRectangle(new Rect(0, Bounds.Height - line, Bounds.Width, line), theme.Border);
    }
}
