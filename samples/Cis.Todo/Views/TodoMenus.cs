using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The app's menu bar, as Apple's Reminders has it: File makes reminders and lists, exports them, and saves or prints
/// what the window shows; View chooses a smart list (Command and its number) or goes to the search box, Reminder acts
/// on the chosen reminder, and the platform's Edit and Window menus sit where the convention puts them. Its commands
/// act on the window open (<c>view</c>), and are disabled while there is none; their keys work in the window wherever
/// the platform shows no menu bar too. Today's reminders make the menu of the Dock icon and of the item at the right of
/// the menu bar (<see cref="DueToday"/>).
/// </summary>
public static class TodoMenus
{
    /// <param name="window">The window open, which an export asks where to save in.</param>
    /// <param name="showsToday">Whether today's reminders are at the right of the menu bar too, which View turns on and off.</param>
    /// <param name="statusArea">What the system calls the place of status items, as a title: Menu Bar, Notification Area.</param>
    /// <param name="quickAddKeys">The quick-add shortcut as the platform writes it, which View's command names.</param>
    /// <param name="quickAdd">Whether the quick-add shortcut is on, as the command's check mark shows.</param>
    /// <param name="toggleQuickAdd">Turns the quick-add shortcut on or off.</param>
    /// <param name="checkForUpdates">Checks for a newer version of the app and shows where it stands, from the application menu; null where the app has no updates.</param>
    public static void Bar(Signal<ViewState?> view, Func<Window?> window, Signal<bool> showsToday, string statusArea, string quickAddKeys, Func<bool> quickAdd, Action toggleQuickAdd,
        Action? checkForUpdates = null)
    {
        if (checkForUpdates is not null)
        {
            ApplicationMenu(() => MenuItem("Check for Updates…", enabled: Bind(() => view.Value is not null), onClick: checkForUpdates));
        }
        MenuItem("File", submenu: () =>
        {
            MenuItem("New Reminder", shortcut: KeyGesture.Shortcut(Key.N), enabled: Bind(() => view.Value?.CanAdd == true),
                onClick: () => view.Peek()?.Add(view.Peek()!.Selected.Peek()));
            MenuItem("New List", shortcut: KeyGesture.Shortcut(Key.N, KeyModifiers.Shift), enabled: Bind(() => view.Value is not null),
                onClick: () => view.Peek()?.AddList());
            MenuSeparator();
            MenuItem("Export Reminders…", shortcut: KeyGesture.Shortcut(Key.E), enabled: Bind(() => view.Value is not null), onClick: () =>
            {
                if (window() is { IsOpen: true } open && view.Peek() is { } v) _ = Export.Reminders(open, v.Store);
            });
            MenuItem(Bind(() => view.Value?.Store.LastExport.Value is { } last ? $"Export Again to “{last.Name}”" : "Export Again"),
                shortcut: KeyGesture.Shortcut(Key.E, KeyModifiers.Shift), enabled: Bind(() => view.Value?.Store.LastExport.Value is not null), onClick: () =>
                {
                    if (window() is { IsOpen: true } open && view.Peek() is { } v) _ = Export.Again(open, v.Store);
                });
            MenuSeparator();
            MenuItem("Export as PDF…", enabled: Bind(() => view.Value is not null), onClick: () =>
            {
                if (window() is { IsOpen: true } open && view.Peek() is { } v) _ = Printout.SavePdf(open, v);
            });
            // Where the system can't print, printing says so.
            MenuItem("Print…", shortcut: KeyGesture.Shortcut(Key.P), enabled: Bind(() => view.Value is not null), onClick: () =>
            {
                if (window() is { IsOpen: true } open && view.Peek() is { } v) _ = Printout.Print(open, v);
            });
        });
        EditMenu();
        MenuItem("View", submenu: () =>
        {
            var key = Key.Digit1;
            foreach (var list in Enum.GetValues<SmartList>())
            {
                MenuItem(list.ToString(), shortcut: KeyGesture.Shortcut(key++), isChecked: Bind(() => view.Value?.IsShowing(list) == true),
                    enabled: Bind(() => view.Value is not null), onClick: () => view.Peek()?.Show(list));
            }
            MenuSeparator();
            MenuItem("Search", shortcut: KeyGesture.Shortcut(Key.F), enabled: Bind(() => view.Value is not null),
                onClick: () => view.Peek()?.StartSearch());
            MenuSeparator();
            MenuItem($"Show Today in {statusArea}", isChecked: showsToday, onClick: () => showsToday.Value = !showsToday.Peek());
            MenuItem($"Quick Add from Anywhere ({quickAddKeys})", isChecked: Bind(quickAdd), onClick: toggleQuickAdd);
        });
        MenuItem("Reminder", submenu: () =>
        {
            MenuItem("Completed", shortcut: KeyGesture.Shortcut(Key.C, KeyModifiers.Shift), enabled: Bind(() => Chosen(view) is not null),
                isChecked: Bind(() => Chosen(view)?.IsDone == true), onClick: () =>
                {
                    if (view.Peek() is { } v && v.Selected.Peek() is { } chosen) v.SetDone(chosen, !chosen.IsDone);
                });
            MenuItem("Flagged", shortcut: KeyGesture.Shortcut(Key.F, KeyModifiers.Shift), enabled: Bind(() => Chosen(view) is not null),
                isChecked: Bind(() => Chosen(view)?.Flagged.Value == true), onClick: () =>
                {
                    if (view.Peek()?.Selected.Peek() is { } chosen) chosen.Flagged.Value = !chosen.Flagged.Peek();
                });
            MenuSeparator();
            // Only while the reminder's row itself has the keyboard. Anywhere else may be text (its title, its notes, the
            // search box), where Command+Delete deletes to the start of the line, and the menu's keys come before it.
            MenuItem("Delete", shortcut: KeyGesture.Shortcut(Key.Backspace),
                enabled: Bind(() => Chosen(view) is not null && view.Value!.Focus.Value is Focus.Row), onClick: () =>
                {
                    if (view.Peek() is { } v && v.Selected.Peek() is { } chosen) v.Delete(chosen);
                });
        });
        WindowMenu();
    }

    /// <summary>
    /// The reminders due today, overdue included, each a command that ticks it off: the Dock icon's menu, and the menu
    /// of the item at the right of the menu bar while it is shown. They follow the store as it changes.
    /// </summary>
    public static void DueToday(TodoStore store)
    {
        MenuItem(Bind(() => store.Count(SmartList.Today) == 0 ? "Nothing Due Today" : "Due Today"), enabled: false);
        For(() => store.Reminders.Where(reminder => store.Belongs(SmartList.Today, reminder)), reminder =>
            MenuItem(Bind(() => $"Complete “{(reminder.IsBlank ? "New Reminder" : reminder.Title.Value)}”"),
                onClick: () => store.SetDone(reminder, true)));
    }

    /// <summary>The reminder chosen in the window open, if any.</summary>
    private static Reminder? Chosen(Signal<ViewState?> view) => view.Value?.Selected.Value;
}
