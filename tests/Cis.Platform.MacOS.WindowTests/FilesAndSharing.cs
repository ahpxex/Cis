using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// The app's files with the system: a file of the script's own moved to the Trash (and deleted from it), what there
    /// is no file for refused, no recent documents outside a bundle that declares documents, and the share menu shown
    /// for a window of its own and taken down with it. Showing a file in the Finder and opening one with another app
    /// bring other apps forward, so they are checked by hand (see the roadmap).
    /// </summary>
    private async Task FilesAndSharing()
    {
        Step("files");
        var platform = _platform!;
        var folder = Directory.CreateTempSubdirectory("cis-window-tests-");
        try
        {
            var gone = System.IO.Path.Combine(folder.FullName, "gone.txt");
            Check(!platform.RevealFile(gone) && !platform.OpenFile(gone), "nothing at a path: nothing is shown or opened");

            var file = System.IO.Path.Combine(folder.FullName, $"Cis window tests {Environment.ProcessId}.txt");
            await File.WriteAllTextAsync(file, "moved to the Trash by the window tests");
            var trashed = platform.MoveToTrashAsync(file);
            await WithinTime(TimeSpan.FromSeconds(5), () => trashed.IsCompleted);
            var where = trashed.IsCompletedSuccessfully ? trashed.Result : null;
            var userTrash = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
            Check(where is not null && where.StartsWith(userTrash + "/", StringComparison.Ordinal) && !File.Exists(file),
                $"the file went to the user's Trash, which says where: {where} ({trashed.Exception?.InnerException?.Message})");
            if (where is not null)
            {
                // The script's own file, taken out of the Trash again; where the terminal may not read the Trash
                // (Full Disk Access), the user empties it.
                try
                {
                    File.Delete(where);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"window tests: left {where} in the Trash: {ex.Message}");
                }
            }
            var missing = platform.MoveToTrashAsync(gone);
            await WithinTime(TimeSpan.FromSeconds(5), () => missing.IsCompleted);
            Check(missing.Exception?.InnerException is FileNotFoundException, $"nothing at the path to move fails as not found: {missing.Exception?.InnerException}");

            Check(platform.RecentDocuments is null, "outside an app bundle declaring documents there are no recent documents");
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        Step("share menu");
        var handler = new RecordingApp(_ => { });
        var window = (MacView)platform.CreateView(new ViewOptions { Title = "Cis window tests (share)", Size = new Size(240, 160) }, handler);
        await Frames(2);
        Check(window.SupportsSharing, "the view offers sharing");
        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        HashSet<nint> Windows()
        {
            var windows = Msg.Send(app, Sel.Get("windows"));
            var count = (long)Msg.Send(windows, Sel.Get("count"));
            var set = new HashSet<nint>();
            for (var i = 0L; i < count; i++) set.Add(Msg.Send(windows, Sel.Get("objectAtIndex:"), (nint)i));
            return set;
        }
        var before = Windows();
        var active = platform.IsActive;
        var appeared = new List<string>();
        // AppKit may track the picker's menu before ShareAsync returns: the window closes from the dispatcher's work,
        // which runs meanwhile, as in any menu.
        _ = CloseLater();
        var shared = window.ShareAsync(new ShareContent { Text = "Shared by the Cis window tests", Url = new Uri("https://example.com/") }, new Rect(20, 20, 80, 24));
        await WithinTime(TimeSpan.FromSeconds(5), () => shared.IsCompleted);
        if (appeared.Count > 0) Console.WriteLine($"window tests: the share menu showed {string.Join(", ", appeared)}");
        else if (active) Check(false, "the share menu shows a window of its own: none appeared");
        else NotChecked("the share menu showing: the application was not active, and AppKit may not show it for an app behind another");
        Check(shared.IsCompletedSuccessfully && shared.Result is null, $"closing the window took the menu down, nothing chosen: {shared.Status} {(shared.IsCompletedSuccessfully ? shared.Result : null)}");

        async Task CloseLater()
        {
            await Task.Delay(700);
            foreach (var w in Windows())
            {
                if (!before.Contains(w)) appeared.Add(NSString.ToManaged(Msg.Send(Msg.Send(w, Sel.Get("className")), Sel.Get("description"))));
            }
            window.Dispose();
        }
    }
}
