using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The app's menu bar (<see cref="Application.MenuBar"/>) placed where the app wants it in a window: where the platform
/// puts the menus in the windows as titles (<see cref="WindowMenuStyle.Titles"/>: Windows), a row of them, each
/// opening its menu below it, with a Windows menu bar's keyboard (Alt alone or F10 moves the keyboard to it, Alt and a
/// title's access key opens that menu), drawn on what is behind it. An app whose window has an overlaid title bar
/// (<see cref="TitleBarStyle.Overlay"/>) puts it in the strip it draws along the top, as an editor with a title bar of
/// its own does; a window with one placed draws none of its own (<see cref="Window.MenuBarVisibility"/>).
/// </summary>
/// <remarks>
/// <para>
/// Where the menu bar is one button (<see cref="WindowMenuStyle.Button"/>: Linux), the window draws it beside its own
/// buttons, and this is hidden; it is that button where the window draws none (<see cref="MenuBarVisibility.Hidden"/>,
/// for an app that has something of its own there; or a title bar the system draws).
/// </para>
/// <para>
/// Where the menu bar is the system's, along the top of the screen (macOS), in windows that draw no menu bar (one that
/// belongs to another, a panel, a borderless window, one without a title bar; see <see cref="Window.MenuBarVisibility"/>),
/// and while the app has no menu with a title, it is hidden and takes no room: the same code runs everywhere. It never
/// takes focus: what had it keeps it while a menu is open, and gets back what a chosen command does. It reads as a menu
/// bar of menu items, or as a menu button.
/// </para>
/// </remarks>
public sealed class AppMenuBar : Element
{
    // The window the bar is in, tracked: what it may draw follows the bar joining and leaving windows.
    private readonly Signal<Window?> _window = new(null, ReferenceEqualityComparer.Instance);

    public AppMenuBar()
    {
        HidesItself = true;
        Bind(() => _window.Value?.PlaceableMenuBar, Show);
    }

    /// <summary>The app's menu bar as the bar draws it, while it draws one.</summary>
    internal WindowMenuBar? Bar { get; private set; }

    private void Show(MenuBarModel? model)
    {
        // Run again as a menu comes or goes (whether the bar has titles): the same bar stays, in use or not.
        if (Bar?.Model == model) return;
        if (Bar is { } old)
        {
            Bar = null;
            RemoveChild(old);
            old.Dispose();
        }
        if (model is not null && _window.Peek() is { } window)
        {
            var bar = WindowMenuBar.Create(window, model);
            AddChild(bar);
            Bar = bar;
            // Under a dialog open already, it is inert as the window's other menu bars are.
            bar.UpdateBlocked();
        }
        HidesItself = Bar is null;
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        var window = Window!;
        window.AddPlacedMenuBar(this);
        _window.Value = window;
    }

    protected override void OnDetached()
    {
        if (_window.Peek() is { } window)
        {
            window.RemovePlacedMenuBar(this);
            _window.Value = null;
        }
        base.OnDetached();
    }
}
