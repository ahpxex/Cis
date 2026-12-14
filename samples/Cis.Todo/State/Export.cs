using Cis.Platform;
using Cis.Storage;
using Cis.UI;

namespace Cis.Todo;

/// <summary>Writes the reminders to a file the user names, in the app's own format, as a copy to keep or move elsewhere.</summary>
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
    /// platform gives a path). How it went is told in a toast, which can show the file in the Finder; cancelling the
    /// dialog does nothing.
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
            var content = TodoStorage.Serialize(store);
            var count = store.Reminders.Peek().Count;
            try
            {
                await Task.Run(() => Write(destination, content));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Couldn't export to {destination.Path ?? destination.Name}: {e.Message}");
                Tell(new Toast($"Couldn't export your reminders. {e.Message}") { Style = NoticeStyle.Error });
                return;
            }
            var exported = $"Exported {count} {(count == 1 ? "reminder" : "reminders")} to “{destination.Name}”.";
            Tell(destination.Path is { } path
                ? new Toast(exported) { Style = NoticeStyle.Success, ActionText = "Show in Finder", Action = () => window.RevealFile(path) }
                : new Toast(exported) { Style = NoticeStyle.Success });
        }

        void Tell(Toast toast)
        {
            if (window.IsOpen) window.ShowToast(toast);
        }
    }

    private static void Write(SaveDestination destination, byte[] content)
    {
        if (destination.Path is { } path)
        {
            AtomicFile.Write(path, content);
            return;
        }
        using var stream = destination.OpenWrite();
        stream.Write(content);
    }
}
