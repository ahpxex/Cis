using System.Diagnostics.CodeAnalysis;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The app's icon where the system shows the running app, and what the app shows on it: the Dock on macOS
/// (<see cref="IAppTile"/>). Set from the start or at any time; a value given as a signal keeps the icon up to date.
/// On a platform without one (<see cref="IsAvailable"/> false) it shows nothing. Used on the UI thread.
/// </summary>
/// <example>
/// <code>
/// app.Tile.Badge = new Computed&lt;string?&gt;(() =&gt; store.DueToday.Value is > 0 and var n ? n.ToString() : null);
/// app.Tile.Menu = () =&gt; MenuItem("New Reminder", onClick: ...);
/// </code>
/// </example>
[SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "It lasts as long as the app: what it holds goes when the app ends (IApplication.OnExiting).")]
public sealed class AppTile
{
    private readonly Application _app;
    private Prop<string?> _badge;
    private Prop<double?> _progress;
    private Content? _menu;
    private IAppTile? _tile;
    private Owner? _badgeOwner;
    private Owner? _progressOwner;
    private Owner? _progressStateOwner;
    private Menu? _builtMenu;
    private NativeMenuMirror? _mirror;

    internal AppTile(Application app) => _app = app;

    /// <summary>Whether the platform shows the app's icon while it runs; false before the app launched.</summary>
    public bool IsAvailable => _tile is not null;

    /// <summary>
    /// A few characters over a corner of the icon (on macOS, in a red badge): a count of what waits for the user;
    /// null or empty for none, the default.
    /// </summary>
    public Prop<string?> Badge
    {
        get => _badge;
        set
        {
            _badge = value;
            ApplyBadge();
        }
    }

    /// <summary>How far a long task is, from 0 to 1, as a bar over the icon; null for none, the default.</summary>
    public Prop<double?> Progress
    {
        get => _progress;
        set
        {
            _progress = value;
            ApplyProgress();
        }
    }

    /// <summary>
    /// How the <see cref="Progress"/> shows: going on (the default), paused (yellow) or stopped on an error (red), or a task
    /// nobody knows the end of, which shows without a <see cref="Progress"/> too. Linux docks show the amount alone.
    /// </summary>
    public Prop<TileProgressState> ProgressState
    {
        get => _progressState;
        set
        {
            _progressState = value;
            ApplyProgressState();
        }
    }

    private Prop<TileProgressState> _progressState;

    /// <summary>
    /// The block that builds the app's commands in the menu of its icon (its <c>MenuItem</c>s and
    /// <c>MenuSeparator</c>s; on macOS, above the Dock's own Options, Hide and Quit); null for none. Built once and
    /// kept up to date as its signals change, as the menu bar is.
    /// </summary>
    public Content? Menu
    {
        get => _menu;
        set
        {
            _menu = value;
            BuildMenu();
        }
    }

    /// <summary>
    /// Asks for the user's attention while the app isn't in front (on macOS, the Dock icon bounces once, or until the
    /// user brings the app forward for <see cref="AttentionRequest.Critical"/>); nothing while it is, before launch or
    /// without an icon. Disposing what it returns ends the request.
    /// </summary>
    public IDisposable RequestAttention(AttentionRequest request = AttentionRequest.Informational) =>
        _tile?.RequestAttention(request) ?? NoRequest.Instance;

    private sealed class NoRequest : IDisposable
    {
        public static readonly NoRequest Instance = new();

        public void Dispose()
        {
        }
    }

    internal void Attach(IPlatform platform)
    {
        _tile = platform.AppTile;
        ApplyBadge();
        ApplyProgress();
        ApplyProgressState();
        BuildMenu();
    }

    /// <summary>Hot reload changed the app's code: the menu is built again from its block.</summary>
    internal void Reload() => BuildMenu();

    internal void Detach()
    {
        _badgeOwner?.Dispose();
        _progressOwner?.Dispose();
        _progressStateOwner?.Dispose();
        _badgeOwner = _progressOwner = _progressStateOwner = null;
        DisposeMenu();
        _tile = null;
    }

    private void ApplyBadge()
    {
        _badgeOwner?.Dispose();
        _badgeOwner = null;
        if (_tile is not { } tile) return;
        _badgeOwner = new Owner();
        _badge.Apply(_badgeOwner, value => tile.Badge = value);
    }

    private void ApplyProgress()
    {
        _progressOwner?.Dispose();
        _progressOwner = null;
        if (_tile is not { } tile) return;
        _progressOwner = new Owner();
        _progress.Apply(_progressOwner, value => tile.Progress = value);
    }

    // Apart from the progress: each is set on its own, and the one left alone may follow something that is gone already.
    private void ApplyProgressState()
    {
        _progressStateOwner?.Dispose();
        _progressStateOwner = null;
        if (_tile is not { } tile) return;
        _progressStateOwner = new Owner();
        _progressState.Apply(_progressStateOwner, value => tile.ProgressState = value);
    }

    private void BuildMenu()
    {
        DisposeMenu();
        if (_tile is not { } tile || _menu is not { } block) return;
        _builtMenu = ShellMenus.Build(block);
        _mirror = new NativeMenuMirror(_builtMenu, tile.Menu, _app.Platform.KeyBindings);
    }

    private void DisposeMenu()
    {
        _mirror?.Dispose();
        _builtMenu?.Dispose();
        _mirror = null;
        _builtMenu = null;
    }
}

/// <summary>Builds the menus the system draws for the app from their blocks.</summary>
internal static class ShellMenus
{
    /// <summary>
    /// A menu of what <paramref name="block"/> builds, belonging to nothing but itself (it may be built while something
    /// is being computed, and must outlive it): disposed by whoever built it, with what the block built.
    /// </summary>
    public static Menu Build(Content block)
    {
        Menu? made = null;
        Reactive.Reactive.Detached(block, b =>
        {
            var menu = new Menu();
            made = menu;
            using (menu.Enter()) Builder.Fill(new Region(new PanelHost(menu.Entries), new Signal<Theme>(Theme.Light), null, null), b);
        });
        return made!;
    }
}
