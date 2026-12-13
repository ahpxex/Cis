using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The app's menu bar where the platform shows none (<see cref="IPlatform.MenuBar"/> is null): mirrored as it would
/// be there, but kept only for its commands' shortcuts, which the app's windows offer a key their elements leave
/// (<see cref="Perform"/>), as the system's menu bar takes it on a Mac. So an app declares a command and its keys once,
/// in <see cref="Application.MenuBar"/>, and they work wherever it runs.
/// </summary>
internal sealed class MenuBarKeys : INativeMenuBar
{
    public KeyMenu Menus { get; } = new();

    public KeyMenu ApplicationItems { get; } = new();

    INativeMenu INativeMenuBar.Menus => Menus;

    INativeMenu INativeMenuBar.ApplicationItems => ApplicationItems;

    /// <summary>Chooses the shown, enabled command whose shortcut <paramref name="shortcut"/> is, if there is one.</summary>
    public bool Perform(MenuShortcut shortcut) => ApplicationItems.Perform(shortcut) || Menus.Perform(shortcut);

    /// <summary>A menu of the bar, in memory.</summary>
    internal sealed class KeyMenu : INativeMenu
    {
        private readonly List<KeyItem> _items = [];

        public int Count => _items.Count;

        public INativeMenuItem this[int index] => _items[index];

        public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
            var item = new KeyItem(kind, chosen);
            _items.Insert(index, item);
            return item;
        }

        public void RemoveAt(int index) => _items.RemoveAt(index);

        public void Move(int from, int to)
        {
            var item = _items[from];
            _items.RemoveAt(from);
            _items.Insert(to, item);
        }

        public bool Perform(MenuShortcut shortcut)
        {
            foreach (var item in _items)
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

    /// <summary>An entry of a <see cref="KeyMenu"/>: only what finding and choosing it by its shortcut needs.</summary>
    internal sealed class KeyItem(NativeMenuItemKind kind, Action? chosen) : INativeMenuItem
    {
        public NativeMenuItemKind Kind { get; } = kind;

        public Action? Chosen { get; } = chosen;

        public string Text { get; set; } = "";

        public bool IsEnabled { get; set; } = true;

        public bool IsVisible { get; set; } = true;

        public bool IsChecked { get; set; }

        public MenuShortcut? Shortcut { get; set; }

        public KeyMenu? Submenu { get; } = kind == NativeMenuItemKind.Submenu ? new KeyMenu() : null;

        INativeMenu? INativeMenuItem.Submenu => Submenu;
    }
}
