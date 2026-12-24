using System.Diagnostics.CodeAnalysis;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// An item the app keeps in the system's own bar while it runs (on macOS, at the right of the menu bar), shown with
/// <see cref="Application.ShowStatusItem"/>: an icon, a few words, or both, and what pressing it does: opens its
/// <see cref="Menu"/>, opens a panel of the app's own beside it (<see cref="Panel"/>), or tells the app
/// (<see cref="Pressed"/>). Values given as signals keep it up to date. It doesn't keep the app running: the app still
/// ends when its last window closes.
/// </summary>
/// <remarks>
/// With a menu alone every press opens it. With a panel too, the primary button opens the panel and the secondary one the
/// menu, as the system's own items have it; <see cref="MenuOpensOn"/> says so for an item that tells the app of presses.
/// Linux trays differ: some open the menu for every press, so what the panel is for should be reachable from the menu.
/// </remarks>
[SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "It lasts while shown: what it holds goes when it is removed (Remove) or the app ends, as a window's goes when its view closes.")]
public sealed class StatusItem
{
    /// <summary>The size of its icon, in points: the menu bar's on macOS.</summary>
    public const int IconSize = 16;

    // The scale its icon is drawn at: a Retina screen's, which the system scales down for a screen of a lower one.
    private const float IconScale = 2;

    private Application? _app;
    private IStatusItem? _item;
    private Owner? _owner;
    private Menu? _menu;
    private NativeMenuMirror? _mirror;
    private StatusItemPanel? _panel;
    private readonly Signal<bool> _panelOpen = new(false);

    /// <summary>The words it shows, after its icon if it has one; empty for none.</summary>
    public Prop<string> Text { get; init; } = "";

    /// <summary>
    /// Its icon (<c>Icons</c> has some), drawn as the system draws its bar's own: in the bar's text color, so it follows
    /// the bar's light or dark look; null for none.
    /// </summary>
    public Prop<VectorIcon?> Icon { get; init; }

    /// <summary>What assistive technology reads it as, and its tooltip; give one for an item with only an icon.</summary>
    public Prop<string> ToolTip { get; init; } = "";

    /// <summary>The block that builds the menu pressing it opens (its <c>MenuItem</c>s and <c>MenuSeparator</c>s); null for none.</summary>
    public Content? Menu { get; init; }

    /// <summary>
    /// Which presses open the <see cref="Menu"/>; the app is told of the others. Null (the default): the secondary button's
    /// with a <see cref="Panel"/>, any without one.
    /// </summary>
    public StatusItemMenuPress? MenuOpensOn { get; init; }

    /// <summary>
    /// What pressing it with the primary button does (or the keyboard, or assistive technology), when that opens neither the
    /// menu nor a panel. The first click of a double click is told here too.
    /// </summary>
    public Action? Pressed { get; init; }

    /// <summary>
    /// What the second click of a double click does; null to take it as another press. Not told on Linux, nor with a
    /// <see cref="Panel"/>, which the first click opened.
    /// </summary>
    public Action? DoublePressed { get; init; }

    /// <summary>What pressing it with the secondary button does, when that doesn't open the menu.</summary>
    public Action? SecondaryPressed { get; init; }

    /// <summary>What pressing it with the middle button does, when that doesn't open the menu.</summary>
    public Action? MiddlePressed { get; init; }

    /// <summary>
    /// Asked, as the user drags something over it, what a drop does: set <see cref="DragEventArgs.Effect"/>. Positions are
    /// in the item, and the arguments have no <see cref="RoutedEventArgs.Source"/>. Only where <see cref="TakesDrops"/>:
    /// offer another way as well.
    /// </summary>
    public Action<DragEventArgs>? DragOver { get; init; }

    /// <summary>The drag left it without a drop.</summary>
    public Action? DragLeave { get; init; }

    /// <summary>Takes what was dropped on it (<see cref="DragEventArgs.Files"/>, <see cref="DragEventArgs.Content"/>), setting the <see cref="DragEventArgs.Effect"/> it had.</summary>
    public Action<DragEventArgs>? Drop { get; init; }

    /// <summary>Whether it can be dropped on, while shown: on macOS (see <see cref="IStatusItem.TakesDrops"/>).</summary>
    public bool TakesDrops => _item?.TakesDrops == true;

    /// <summary>
    /// Where it is on the desktop now, as <see cref="WindowPlacement.Bounds"/> are; null while it isn't shown, and where
    /// the system doesn't say (Linux; see <see cref="IStatusItem.Bounds"/>). Read when needed: it moves.
    /// </summary>
    public Rect? Bounds => _item?.Bounds;

    /// <summary>
    /// The block that builds a panel a press of the primary button opens beside the item, and another puts away; null for
    /// none. It is a card in the theme's colors, <see cref="PanelWidth"/> wide and as tall as what it holds, up to the
    /// screen's height (what may be longer scrolls in a <see cref="ScrollView"/> of its own), in a window that takes the
    /// keyboard without bringing the app forward. Escape, or turning to another window, closes it; built each time it
    /// opens, what it holds goes as it closes, so keep what should last in signals outside it.
    /// </summary>
    /// <remarks>
    /// Where the system doesn't say where the item is, the panel opens at the pointer; on Wayland, which puts windows
    /// where it likes, wherever the desktop opens new ones.
    /// </remarks>
    public Content? Panel { get; init; }

    /// <summary>The width of the <see cref="Panel"/>'s card.</summary>
    public float PanelWidth { get; init; } = 320;

    /// <summary>The room inside the <see cref="Panel"/>'s card, around what it holds; null for the card's own.</summary>
    public ThicknessValue? PanelPadding { get; init; }

    /// <summary>What assistive technology reads the <see cref="Panel"/> as; null for the <see cref="ToolTip"/>.</summary>
    public string? PanelTitle { get; init; }

    /// <summary>The <see cref="Panel"/>'s theme, as <c>Window(theme: ...)</c> takes it; null for the main window's while it is open, else the system's appearance.</summary>
    public Func<ColorScheme, ContrastPreference, Theme>? PanelTheme { get; init; }

    /// <summary>Whether the <see cref="Panel"/> is open. Tracked.</summary>
    public bool IsPanelOpen => _panelOpen.Value;

    /// <summary>The window the <see cref="Panel"/> is in while it is open, for a dialog attached to it; null otherwise.</summary>
    public Window? PanelWindow => _panel?.Window;

    /// <summary>Opens the <see cref="Panel"/> as a press does (from a global shortcut, say); brings one open forward. Nothing without one, or while the item isn't shown.</summary>
    public void OpenPanel() => _panel?.Open();

    /// <summary>Closes the <see cref="Panel"/>, if it is open.</summary>
    public void ClosePanel() => _panel?.Close();

    /// <summary>Whether it is in the bar: shown by a launched app, on a platform that has one.</summary>
    public bool IsShown => _item is not null;

    /// <summary>Takes it out of the bar; showing it again puts it back.</summary>
    public void Remove()
    {
        if (_app is not { } app) return;
        Detach();
        _app = null;
        app.OnStatusItemRemoved(this);
    }

    /// <summary>The app shows it (<see cref="Application.ShowStatusItem"/>), from launch if it hasn't launched yet.</summary>
    internal void ShownBy(Application app) => _app = app;

    /// <summary>Puts it in the platform's bar, the app having launched.</summary>
    internal void Attach()
    {
        if (_app is not { } app || !app.Platform.SupportsStatusItems) return;
        var item = app.Platform.CreateStatusItem(OnPressed, DragOver is null && Drop is null ? null : OnDrag);
        _item = item;
        item.MenuOpensOn = MenuOpensOn ?? (Panel is null ? StatusItemMenuPress.Any : StatusItemMenuPress.Secondary);
        if (Panel is not null) _panel = new StatusItemPanel(this, app);
        _owner = new Owner();
        Text.Apply(_owner, text => item.Text = text);
        ToolTip.Apply(_owner, text => item.ToolTip = text);
        item.IconScale = IconScale;
        Icon.Apply(_owner, icon => item.Icon = icon is null ? null : IconBitmaps.Render(icon, (int)(IconSize * IconScale), IconScale));
        BuildMenu();
    }

    /// <summary>Hot reload changed the app's code: the menu is built again from its block.</summary>
    internal void Reload() => BuildMenu();

    internal void Detach()
    {
        _panel?.Close();
        _panel = null;
        _mirror?.Dispose();
        _menu?.Dispose();
        _owner?.Dispose();
        _item?.Dispose();
        _mirror = null;
        _menu = null;
        _owner = null;
        _item = null;
    }

    /// <summary>The tooltip it shows now.</summary>
    internal string ShownToolTip => _item?.ToolTip ?? "";

    internal void OnPanelChanged(bool open) => _panelOpen.Value = open;

    private void OnPressed(StatusItemPress press)
    {
        switch (press.Button)
        {
            case PointerButtons.Secondary:
                SecondaryPressed?.Invoke();
                break;
            case PointerButtons.Middle:
                MiddlePressed?.Invoke();
                break;
            case PointerButtons.Primary when _panel is { } panel:
                // The second click of a double click leaves open what the first opened.
                if (press.ClickCount < 2) panel.Toggle();
                break;
            case PointerButtons.Primary when press.ClickCount == 2 && DoublePressed is { } twice:
                twice();
                break;
            case PointerButtons.Primary:
                Pressed?.Invoke();
                break;
        }
    }

    private DropEffects OnDrag(DragEvent e)
    {
        if (e.Kind == DragEventKind.Leave)
        {
            DragLeave?.Invoke();
            return DropEffects.None;
        }
        var args = new DragEventArgs { Event = e };
        if (e.Kind == DragEventKind.Over) DragOver?.Invoke(args);
        else Drop?.Invoke(args);
        return args.Effect & e.Allowed;
    }

    private void BuildMenu()
    {
        _mirror?.Dispose();
        _menu?.Dispose();
        _mirror = null;
        _menu = null;
        if (_item is not { } item || Menu is not { } block || _app is not { } app) return;
        _menu = ShellMenus.Build(block);
        _mirror = new NativeMenuMirror(_menu, item.Menu, app.Platform.KeyBindings);
    }
}
