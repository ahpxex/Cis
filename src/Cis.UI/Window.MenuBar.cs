using Cis.Platform;

namespace Cis.UI;

public partial class Window
{
    // The height of the menu bar's row of its own, where it has one (see MenuBarBand): 0 otherwise.
    private float _menuBarBand;

    /// <summary>
    /// Whether the window shows the app's menu bar where the platform puts it in the windows (<see cref="IPlatform.MenuBarInWindows"/>):
    /// a standard window of the app of its own, with a title bar of the system's (overlaid or not), as Windows apps carry
    /// their menus in their main windows. Windows that belong to another (<see cref="Owner"/>: a dialog, a palette, an
    /// inspector), panels, windows over other apps, popups, borderless windows and windows without a title bar
    /// (<see cref="TitleBarStyle.None"/>, whose app draws all of it) show none.
    /// </summary>
    private bool MayShowMenuBar => _platform is { MenuBarInWindows: true } && Kind == WindowKind.Standard && Owner is null && !Borderless
        && TitleBar != TitleBarStyle.None && Application is not null;

    /// <summary>The app's menu bar as the window draws it, while it shows one.</summary>
    internal MenuBarStrip? MenuBarStrip => _chrome?.MenuBar;

    /// <summary>
    /// The height of the row the app's menu bar takes along the top of the window, under the title bar's strip, where
    /// the window shows the menu bar (<see cref="IPlatform.MenuBarInWindows"/>) and the title bar isn't overlaid (with
    /// one, the menu bar is in its strip, before the window's buttons): the content is laid out below it
    /// (<see cref="ContentArea"/>), and the sizes the window asks of the platform (<see cref="InitialSize"/>,
    /// <see cref="MinSize"/>, <see cref="MaxSize"/>) are its content's, the row added. 0 without one.
    /// </summary>
    internal float MenuBarBand => _menuBarBand;

    /// <summary>Whether the menu bar goes in the overlaid title bar's strip rather than a row of its own.</summary>
    private bool MenuBarInTitleBar => TitleBar == TitleBarStyle.Overlay && !Borderless && (_view is null || _metrics.SafeArea.Top > 0);

    /// <summary>The height of the menu bar's row as things are now: whole device pixels, rounded up.</summary>
    private float CurrentMenuBarBand()
    {
        if (!MayShowMenuBar || Application?.WindowMenuBar is null || MenuBarInTitleBar) return 0;
        var scale = LayoutScale;
        return MathF.Ceiling(UI.MenuBarStrip.BandHeight(_theme.Peek()) * scale) / scale;
    }

    /// <summary>The menu bar's row may have come, gone or changed height: the content's area follows, and the sizes asked of the platform.</summary>
    private void UpdateMenuBarBand()
    {
        var band = CurrentMenuBarBand();
        if (band == _menuBarBand) return;
        _menuBarBand = band;
        _ = _view?.TrySetMinSize(WithMenuBar(_minSize));
        _ = _view?.TrySetMaxSize(WithMenuBar(_maxSize));
        InvalidateRootsArrange();
        Ask("its menu bar's row changed");
    }

    /// <summary>The app's menu bar came or went in the window (<see cref="WindowChrome"/>).</summary>
    internal void OnMenuBarChanged()
    {
        UpdateMenuBarBand();
        _chrome?.InvalidateMeasure();
        OnAccessibilityStructureChanged(null);
        Ask("its menu bar changed");
    }

    /// <summary>A size of the content's, as the platform sizes the view: with the menu bar's row (where there is a size across it).</summary>
    private Size WithMenuBar(Size size) =>
        _menuBarBand > 0 && size.Height > 0 ? new Size(size.Width, size.Height + _menuBarBand) : size;
}
