using Cis.Platform;
using Cis.Storage;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// Writes the reminders to a file the user names, in the app's own format, as a copy to keep or move elsewhere; and
/// again to the same file later (File › Export Again), wherever the user has moved or renamed it meanwhile.
/// </summary>
public static class Export
{
    /// <summary>What the save dialog offers: a JSON file.</summary>
    public static readonly SaveFileOptions Options = new()
    {
        Title = "Export Reminders",
        SuggestedName = "Reminders.json",
        FileTypes = [new FileType("JSON", ["json"])],
    };

    /// <summary>
    /// Asks <paramref name="window"/>'s user where to save, then writes every list and reminder of
    /// <paramref name="store"/> there as they are now (read on the UI thread, written off it: all or nothing where the
    /// platform gives a path and the folder allows). How it went is told in a toast, which can show the file in the
    /// system's file manager; cancelling the dialog does nothing. The file is kept as a bookmark (<see cref="TodoStore.LastExport"/>)
    /// where the platform keeps them, for <see cref="Again"/>.
    /// </summary>
    public static Task Reminders(Window window, TodoStore store)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(store);
        return window.Dispatcher.Observe(Save());

        async Task Save()
        {
            var destination = await window.SaveFileAsync(Options);
            if (destination is null) return;
            var content = TodoStorage.Serialize(store, withLastExport: false);
            var count = store.Reminders.Peek().Count;
            try
            {
                await Task.Run(() => Write(destination, content));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Couldn't export to {destination.Path ?? destination.Name}: {e.Message}");
                Tell(window, new Toast($"Couldn't export your reminders. {e.Message}") { Style = NoticeStyle.Error });
                return;
            }
            Tell(window, Exported(window, count, destination.Name, destination.Path, again: false));
            if (destination.Path is { } path && window.Application is { KeepsBookmarks: true } app) await Remember(app, store, path);
        }
    }

    /// <summary>
    /// Writes the reminders again to the file they were last exported to (<see cref="TodoStore.LastExport"/>), where it
    /// is now: found by its bookmark, renamed or moved as it may be. When it can't be found any more, the toast says so
    /// and offers to export to a new file, and the bookmark is dropped. Nothing happens without a last export.
    /// </summary>
    public static Task Again(Window window, TodoStore store)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(store);
        return window.Dispatcher.Observe(Save());

        async Task Save()
        {
            if (store.LastExport.Peek() is not { } target || window.Application is not { KeepsBookmarks: true } app) return;
            var content = TodoStorage.Serialize(store, withLastExport: false);
            var count = store.Reminders.Peek().Count;
            BookmarkedFile<bool>? written;
            try
            {
                written = await app.UseBookmarkAsync(target.Bookmark, path =>
                {
                    AtomicFile.WriteChosen(path, content);
                    return true;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Couldn't export again to {target.Name}: {e.Message}");
                Tell(window, new Toast($"Couldn't export your reminders to “{target.Name}”. {e.Message}") { Style = NoticeStyle.Error });
                return;
            }
            if (written is null)
            {
                // Only if it's still the one this went for: an export meanwhile set another.
                if (ReferenceEquals(store.LastExport.Peek(), target)) store.LastExport.Value = null;
                Tell(window, new Toast($"“{target.Name}” isn't there any more.")
                {
                    Style = NoticeStyle.Warning,
                    ActionText = "Export…",
                    Action = () => _ = Reminders(window, store),
                });
                return;
            }
            var name = System.IO.Path.GetFileName(written.Path);
            if ((written.Renewed || name != target.Name) && ReferenceEquals(store.LastExport.Peek(), target))
                store.LastExport.Value = new ExportTarget(name, written.Bookmark);
            Tell(window, Exported(window, count, name, written.Path, again: true));
        }
    }

    // Kept as a bookmark only once it's written; a file the system makes no bookmark of just can't be exported again.
    private static async Task Remember(Application app, TodoStore store, string path)
    {
        try
        {
            store.LastExport.Value = new ExportTarget(System.IO.Path.GetFileName(path), await app.CreateBookmarkAsync(path));
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"Couldn't keep {path} to export to again: {e.Message}");
        }
    }

    private static Toast Exported(Window window, int count, string name, string? path, bool again)
    {
        var exported = $"Exported {count} {(count == 1 ? "reminder" : "reminders")} to “{name}”{(again ? " again" : "")}.";
        return path is null
            ? new Toast(exported) { Style = NoticeStyle.Success }
            : new Toast(exported) { Style = NoticeStyle.Success, ActionText = window.SystemNames.RevealFile, Action = () => window.RevealFile(path) };
    }

    internal static void Tell(Window window, Toast toast)
    {
        if (window.IsOpen) window.ShowToast(toast);
    }

    internal static void Write(SaveDestination destination, byte[] content)
    {
        if (destination.Path is { } path)
        {
            AtomicFile.WriteChosen(path, content);
            return;
        }
        using var stream = destination.OpenWrite();
        stream.Write(content);
    }
}
