using Cis.Platform;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// What the window shows (<see cref="PrintedList"/>) printed through the system's print panel, or saved as a PDF where
/// the user names (File › Export as PDF…, Print…).
/// </summary>
public static class Printout
{
    /// <summary>
    /// Asks <paramref name="window"/>'s user where to save, then writes what <paramref name="view"/> shows there as a
    /// PDF, as it is when they chose (made into pages on the UI thread, written off it: all or nothing where the
    /// platform gives a path and the folder allows). A toast says how it went and can show the file in the system's file manager;
    /// cancelling the dialog does nothing, and so does asking while one of the window's dialogs is up.
    /// </summary>
    public static Task SavePdf(Window window, ViewState view)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(view);
        return window.Dispatcher.Observe(Save());

        async Task Save()
        {
            if (window.IsDialogUp) return;
            var title = view.Title;
            var destination = await window.SaveFileAsync(new SaveFileOptions
            {
                Title = "Export as PDF",
                SuggestedName = FileName(title) + ".pdf",
                FileTypes = [new FileType("PDF", ["pdf"])],
            });
            if (destination is null || !window.IsOpen) return;
            byte[] content;
            using (var pdf = new MemoryStream())
            {
                await window.ExportPdfAsync(pdf, PrintedList.Document(view));
                content = pdf.ToArray();
            }
            try
            {
                await Task.Run(() => Export.Write(destination, content));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Couldn't save {destination.Path ?? destination.Name}: {e.Message}");
                Export.Tell(window, new Toast($"Couldn't save “{title}” as a PDF. {e.Message}") { Style = NoticeStyle.Error });
                return;
            }
            var saved = $"Saved “{title}” as “{destination.Name}”.";
            Export.Tell(window, destination.Path is { } path
                ? new Toast(saved) { Style = NoticeStyle.Success, ActionText = window.SystemNames.RevealFile, Action = () => window.RevealFile(path) }
                : new Toast(saved) { Style = NoticeStyle.Success });
        }
    }

    /// <summary>
    /// Prints what <paramref name="view"/> shows with the system's print panel on <paramref name="window"/>; nothing is
    /// printed unless the user prints there. A print that fails is told in a toast; asking while one of the window's
    /// dialogs is up does nothing.
    /// </summary>
    public static Task Print(Window window, ViewState view)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(view);
        return window.Dispatcher.Observe(Run());

        async Task Run()
        {
            if (window.IsDialogUp) return;
            var title = view.Title;
            var result = await window.PrintAsync(PrintedList.Document(view));
            if (result.Outcome == PrintOutcome.Failed)
            {
                Export.Tell(window, new Toast($"Couldn't print “{title}”. {result.Reason}") { Style = NoticeStyle.Error });
            }
        }
    }

    /// <summary>A title as a file's name: what a file name can't hold (a slash, a colon) becomes a hyphen.</summary>
    private static string FileName(string title)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var name = string.Concat(title.Select(c => c is '/' or ':' or '\\' || invalid.Contains(c) ? '-' : c)).Trim();
        return name.Length > 0 ? name : "Reminders";
    }
}
