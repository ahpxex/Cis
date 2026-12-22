using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

public partial class Window
{
    // The height of the menu bar's row of its own, where it has one (see MenuBarBand): 0 otherwise.
    private float _menuBarBand;
    // The height of the title bar the window draws itself, as it opened (MakeRoomForTitleBar): the sizes asked of the
    // platform include it, as they do the menu bar's row.
    private float _titleBarStrip;
    private readonly Signal<MenuBarVisibility> _menuBarVisibility = new(MenuBarVisibility.Automatic);
    // The app whose menu bar the window may draw, while it is open in it and may draw one (see MayShowMenuBar); null otherwise.
    private readonly Signal<Application?> _menuBarApplication = new(null, ReferenceEqualityComparer.Instance);
    // The app's menu bars placed in the content (AppMenuBar), in the order they joined the tree; and how many, tracked.
    private readonly List<AppMenuBar> _placedMenuBars = new();
    private readonly Signal<int> _placedMenuBarCount = new(0);

    /// <summary>
    /// Whether the window draws the app's menu bar (<see cref="Application.MenuBar"/>) of itself, where the platform
    /// puts the menus in the windows rather than along the top of the screen (<see cref="IPlatform.MenuBarInWindows"/>:
    /// Windows). <see cref="MenuBarVisibility.Automatic"/>, as at first, draws it as a row under the system's title bar
    /// (<see cref="TitleBarStyle.Standard"/>), as a Windows app's main window has it, and not in a window whose title bar
    /// is overlaid: its app draws the top of the window itself, and puts the menu bar there itself, with
    /// <see cref="Markup.AppMenuBar"/>, if it wants one. Nor where the content has a menu bar placed already. The app's
    /// commands' shortcuts work either way, the menu bar drawn or not. Followed as it changes.
    /// </summary>
    /// <remarks>
    /// Only standard windows of the app's own draw it: windows that belong to another (<see cref="Owner"/>: a dialog, a
    /// palette, an inspector), panels, windows over other apps, borderless windows and windows without a title bar
    /// (<see cref="TitleBarStyle.None"/>) never do, whatever this says. On macOS, the menu bar is the system's, along the
    /// top of the screen, and windows draw none.
    /// </remarks>
    public MenuBarVisibility MenuBarVisibility
    {
        get => _menuBarVisibility.Peek();
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a menu bar visibility.");
            _menuBarVisibility.Value = value;
        }
    }

    /// <summary>
    /// Whether the window may draw the app's menu bar at all, in its chrome or where its content places it: the platform
    /// puts menus in the windows, and this is a standard window of the app of its own with a title bar of the system's
    /// (overlaid or not), as Windows apps carry their menus in their main windows. Windows that belong to another
    /// (<see cref="Owner"/>), panels, windows over other apps, popups, borderless windows and windows without a title
    /// bar (<see cref="TitleBarStyle.None"/>) draw none.
    /// </summary>
    private bool MayShowMenuBar => _platform is { MenuBarInWindows: true } && Kind == WindowKind.Standard && Owner is null && !Borderless
        && TitleBar != TitleBarStyle.None && Application is not null;

    /// <summary>
    /// The app's menu bar as the window may draw it (in its chrome or where the content places it,
    /// <see cref="AppMenuBar"/>), while it is open in an app that has one with a title to show and may draw it; null
    /// otherwise. Tracked.
    /// </summary>
    internal MenuBarModel? DrawableMenuBar => _menuBarApplication.Value?.WindowMenuBar is { HasTitles: true } bar ? bar : null;

    /// <summary>
    /// Whether the window's chrome draws the menu bar, as <see cref="MenuBarVisibility"/> has it: tracked, so the chrome
    /// follows it, and the menu bars placed in the content coming and going.
    /// </summary>
    internal bool DrawsOwnMenuBar => _menuBarVisibility.Value switch
    {
        MenuBarVisibility.Visible => true,
        MenuBarVisibility.Hidden => false,
        _ => TitleBar == TitleBarStyle.Standard && _placedMenuBarCount.Value == 0,
    };

    /// <summary>The app's menu bar as the window's chrome draws it, while it draws one.</summary>
    internal MenuBarStrip? MenuBarStrip => _chrome?.MenuBar;

    /// <summary>
    /// The menu bar the keyboard reaches (Alt, F10, an access key): the one the window's chrome draws, else the first
    /// placed in the content that is shown; null where there is none.
    /// </summary>
    internal MenuBarStrip? KeyboardMenuBar
    {
        get
        {
            if (_chrome?.MenuBar is { } own) return own;
            foreach (var placed in _placedMenuBars)
            {
                if (placed.Strip is { } strip && IsShownInTree(strip)) return strip;
            }
            return null;
        }
    }

    /// <summary>Whether the window has a menu bar: its chrome's, or one placed in its content.</summary>
    private bool HasMenuBars => _chrome?.MenuBar is not null || _placedMenuBars.Count > 0;

    /// <summary>Each menu bar the window has: its chrome's and those placed in its content, shown or not.</summary>
    private void ForEachMenuBar<TState>(TState state, Action<MenuBarStrip, TState> action)
    {
        if (_chrome?.MenuBar is { } own) action(own, state);
        for (var i = 0; i < _placedMenuBars.Count; i++)
        {
            if (_placedMenuBars[i].Strip is { } strip) action(strip, state);
        }
    }

    /// <summary>Whether one of the window's menu bars took a press at <paramref name="hit"/> to switch to another title's menu; each is told of the press first.</summary>
    private bool MenuBarsTakePress(Element? hit, bool switches)
    {
        var taken = false;
        ForEachMenuBar(0, static (bar, _) => bar.OnPointerPressed());
        if (!switches) return false;
        if (_chrome?.MenuBar is { } own) taken = own.SwitchOnPress(hit);
        for (var i = 0; i < _placedMenuBars.Count && !taken; i++)
        {
            if (_placedMenuBars[i].Strip is { } strip) taken = strip.SwitchOnPress(hit);
        }
        return taken;
    }

    /// <summary>An app's menu bar joined the window's content (<see cref="AppMenuBar"/>).</summary>
    internal void AddPlacedMenuBar(AppMenuBar bar)
    {
        _placedMenuBars.Add(bar);
        _placedMenuBarCount.Value = _placedMenuBars.Count;
    }

    /// <summary>An app's menu bar left the window's content.</summary>
    internal void RemovePlacedMenuBar(AppMenuBar bar)
    {
        if (!_placedMenuBars.Remove(bar)) return;
        _placedMenuBarCount.Value = _placedMenuBars.Count;
    }

    /// <summary>
    /// The height of the row the app's menu bar takes along the top of the window, under the title bar's strip, where
    /// the window's chrome draws the menu bar and the title bar isn't overlaid (with one, the menu bar is in its strip,
    /// before the window's buttons): the content is laid out below it (<see cref="ContentArea"/>), and the sizes the
    /// window asks of the platform (<see cref="InitialSize"/>, <see cref="MinSize"/>, <see cref="MaxSize"/>) are its
    /// content's, the row added. 0 without one.
    /// </summary>
    internal float MenuBarBand => _menuBarBand;

    /// <summary>Whether the menu bar goes in the overlaid title bar's strip rather than a row of its own.</summary>
    private bool MenuBarInTitleBar => TitleBar == TitleBarStyle.Overlay && !Borderless && (_view is null || _metrics.SafeArea.Top > 0);

    /// <summary>The height of the menu bar's row as things are now (whole device pixels, rounded up), not tracked.</summary>
    private float CurrentMenuBarBand()
    {
        if (MenuBarInTitleBar) return 0;
        var drawn = _chrome is { } chrome
            ? chrome.MenuBar is not null
            : MayShowMenuBar && Reactive.Reactive.Untracked(() => DrawsOwnMenuBar && Application?.WindowMenuBar is { HasTitles: true });
        if (!drawn) return 0;
        var scale = LayoutScale;
        return MathF.Ceiling(UI.MenuBarStrip.BandHeight(_theme.Peek(), _textScale.Peek()) * scale) / scale;
    }

    /// <summary>The menu bar's row may have come, gone or changed height: the content's area follows, and the sizes asked of the platform.</summary>
    private void UpdateMenuBarBand()
    {
        var band = CurrentMenuBarBand();
        if (band == _menuBarBand) return;
        _menuBarBand = band;
        _ = _view?.TrySetMinSize(WithChrome(_minSize));
        _ = _view?.TrySetMaxSize(WithChrome(_maxSize));
        InvalidateRootsArrange();
        Ask("its menu bar's row changed");
    }

    /// <summary>The app's menu bar came or went in the window's chrome (<see cref="WindowChrome"/>).</summary>
    internal void OnMenuBarChanged()
    {
        UpdateMenuBarBand();
        _chrome?.InvalidateMeasure();
        OnAccessibilityStructureChanged(null);
        Ask("its menu bar changed");
    }

    /// <summary>
    /// A size of the content's, as the platform sizes the view: with the menu bar's row and the title bar the window
    /// draws itself (where there is a size across them).
    /// </summary>
    private Size WithChrome(Size size)
    {
        var chrome = _menuBarBand + _titleBarStrip;
        return chrome > 0 && size.Height > 0 ? new Size(size.Width, size.Height + chrome) : size;
    }

    /// <summary>
    /// Asks the platform to make the content <paramref name="size"/>, the bars the window draws beside it added;
    /// false where the platform doesn't resize windows.
    /// </summary>
    internal bool TryResizeContent(Size size) => _view?.TryResize(WithChrome(size)) == true;

    /// <summary>The content's size: the view's without the bars the window draws beside it, not tracked.</summary>
    internal Size ContentSize
    {
        get
        {
            var size = _metrics.Size;
            return new Size(size.Width, MathF.Max(size.Height - _menuBarBand - _titleBarStrip, 0));
        }
    }

    /// <summary>
    /// As the window opens, where it draws its title bar itself (<see cref="DrawsTitleBar"/>): the bar is in the view,
    /// which was made at the content's size before either knew of it, so the view grows by it (unless it opens where
    /// the user left it, whose size had the bar), and its limits with it, so the content has the size the app gave.
    /// </summary>
    private void MakeRoomForTitleBar()
    {
        if (!DrawsTitleBar || _metrics.SafeArea.Top <= 0) return;
        _titleBarStrip = _metrics.SafeArea.Top;
        // The largest first, so the least is never above it.
        _ = _view!.TrySetMaxSize(WithChrome(_maxSize));
        _ = _view.TrySetMinSize(WithChrome(_minSize));
        if (InitialPlacement is null) _ = _view.TryResize(WithChrome(InitialSize));
    }
}
