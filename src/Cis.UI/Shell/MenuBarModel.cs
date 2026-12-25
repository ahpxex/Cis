using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The app's menu bar where the platform shows none (<see cref="IPlatform.MenuBar"/> is null): mirrored as it would
/// be there, kept in memory. A window offers its commands' shortcuts the keys its elements leave (<see cref="Perform"/>),
/// as the system's menu bar takes them on a Mac, so an app declares a command and its keys once, in
/// <see cref="Application.MenuBar"/>, and they work wherever it runs. Where the menu bar belongs in the windows
/// (<see cref="IPlatform.MenusInWindows"/>), each window draws it from this: what it holds is tracked (the menus in
/// <see cref="Menu.Items"/>, each entry's properties in signals), so every window's bar follows the app's changes.
/// </summary>
/// <param name="style">How the windows draw it.</param>
/// <param name="about">Opens the window telling of the app: what <see cref="About"/> does.</param>
internal sealed class MenuBarModel(WindowMenuStyle style, Action about) : INativeMenuBar
{
    /// <summary>How the windows draw it: a row of titles, or one button.</summary>
    public WindowMenuStyle Style { get; } = style;

    public Menu Menus { get; } = new();

    public Menu ApplicationItems { get; } = new();

    /// <summary>The command telling of the app, after <see cref="ApplicationItems"/>: hidden unless the app says what (<see cref="Application.About"/>).</summary>
    public Item About { get; } = new(NativeMenuItemKind.Command, about) { IsVisible = false };

    /// <summary>Whether there is a command of the app as a whole to show: one of <see cref="ApplicationItems"/>, or <see cref="About"/>; tracked.</summary>
    public bool HasApplicationItems => WindowMenus.HasShown(ApplicationItems) || About.IsVisible;

    /// <summary>
    /// Whether a window has something to draw it for, tracked; without it, windows draw none. For a row of titles, one of
    /// them: a menu, the Edit menu or a command, shown (so none where the app's commands are all in the application
    /// menu). For one button, a command of the app's: a menu or a command, shown, or one in the application menu, or
    /// About; not the Edit menu, whose commands the button's menu leaves out (<see cref="WindowMenus.BuildMain"/>).
    /// </summary>
    public bool HasMenus => Style == WindowMenuStyle.Button ? HasCommands : HasTitles;

    private bool HasCommands
    {
        get
        {
            foreach (var item in Menus.Items)
            {
                if (WindowMenus.IsInMainMenu(item) && item.IsVisible) return true;
            }
            return HasApplicationItems;
        }
    }

    private bool HasTitles
    {
        get
        {
            foreach (var item in Menus.Items)
            {
                if (WindowMenus.HasTitle(item) && item.IsVisible) return true;
            }
            return false;
        }
    }

    INativeMenu INativeMenuBar.Menus => Menus;

    INativeMenu INativeMenuBar.ApplicationItems => ApplicationItems;

    /// <summary>Chooses the shown, enabled command whose shortcut <paramref name="shortcut"/> is, if there is one.</summary>
    public bool Perform(MenuShortcut shortcut) =>
        Reactive.Reactive.Untracked(() => ApplicationItems.Perform(shortcut) || Menus.Perform(shortcut));

    /// <summary>A menu of the bar, in memory: its entries in a list that tells of each one coming, going and moving.</summary>
    internal sealed class Menu : INativeMenu
    {
        public ReactiveList<Item> Items { get; } = new();

        public int Count => Items.Peek().Count;

        public INativeMenuItem this[int index] => Items.Peek()[index];

        public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, Count);
            var item = new Item(kind, chosen);
            Items.Insert(index, item);
            return item;
        }

        public void RemoveAt(int index) => Items.RemoveAt(index);

        public void Move(int from, int to) => Items.Move(from, to);

        public bool Perform(MenuShortcut shortcut)
        {
            foreach (var item in Items.Peek())
            {
                if (!item.IsVisible) continue;
                if (item.Submenu is { } submenu)
                {
                    if (submenu.Perform(shortcut)) return true;
                }
                else if (item.Kind == NativeMenuItemKind.Command && item.IsEnabled && item.Shortcut == shortcut)
                {
                    item.Chosen?.Invoke();
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// An entry of a <see cref="Menu"/>. Its properties are signals: read in a computation (a window's bar drawing it),
    /// they are tracked; set by the mirror as the app's entry changes. <see cref="Chosen"/> does what choosing it does.
    /// </summary>
    internal sealed class Item(NativeMenuItemKind kind, Action? chosen) : INativeMenuItem
    {
        private readonly Signal<string> _text = new("");
        private readonly Signal<string> _subtitle = new("");
        private readonly Signal<Bitmap?> _icon = new(null);
        private readonly Signal<VectorIcon?> _vectorIcon = new(null);
        private readonly Signal<string> _toolTip = new("");
        private readonly Signal<bool> _enabled = new(true);
        private readonly Signal<bool> _visible = new(true);
        private readonly Signal<bool> _checked = new(false);
        private readonly Signal<MenuShortcut?> _shortcut = new(null);

        public NativeMenuItemKind Kind { get; } = kind;

        public Action? Chosen { get; } = chosen;

        public string Text
        {
            get => _text.Value;
            set => _text.Value = value;
        }

        public string Subtitle
        {
            get => _subtitle.Value;
            set => _subtitle.Value = value;
        }

        public Bitmap? Icon
        {
            get => _icon.Value;
            set => _icon.Value = value;
        }

        /// <summary>The app's icon itself, which the windows draw at their own scale rather than <see cref="Icon"/>'s pixels.</summary>
        public VectorIcon? VectorIcon
        {
            get => _vectorIcon.Value;
            set => _vectorIcon.Value = value;
        }

        public string ToolTip
        {
            get => _toolTip.Value;
            set => _toolTip.Value = value;
        }

        public bool IsEnabled
        {
            get => _enabled.Value;
            set => _enabled.Value = value;
        }

        public bool IsVisible
        {
            get => _visible.Value;
            set => _visible.Value = value;
        }

        public bool IsChecked
        {
            get => _checked.Value;
            set => _checked.Value = value;
        }

        public MenuShortcut? Shortcut
        {
            get => _shortcut.Value;
            set => _shortcut.Value = value;
        }

        public Menu? Submenu { get; } = kind == NativeMenuItemKind.Submenu ? new Menu() : null;

        INativeMenu? INativeMenuItem.Submenu => Submenu;
    }
}
