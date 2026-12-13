using System.Diagnostics.CodeAnalysis;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// An item the app keeps in the system's own bar while it runs (on macOS, at the right of the menu bar), shown with
/// <see cref="Application.ShowStatusItem"/>: an icon, a few words, or both, and a menu that opens when it is pressed (or
/// <see cref="Pressed"/>, without one). Values given as signals keep it up to date. It doesn't keep the app running:
/// the app still ends when its last window closes.
/// </summary>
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

    /// <summary>What pressing it does, without a menu.</summary>
    public Action? Pressed { get; init; }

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
        var item = app.Platform.CreateStatusItem(() => Pressed?.Invoke());
        _item = item;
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
        _mirror?.Dispose();
        _menu?.Dispose();
        _owner?.Dispose();
        _item?.Dispose();
        _mirror = null;
        _menu = null;
        _owner = null;
        _item = null;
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
