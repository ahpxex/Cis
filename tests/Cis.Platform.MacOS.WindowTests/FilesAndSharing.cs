using System.Diagnostics;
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

        await FilePictures();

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
        var appeared = new List<string>();
        var active = platform.IsActive;
        // How long the menu may take to show: on a busy or virtual machine, longer than on a desk.
        var limit = TimeSpan.FromSeconds(5 * WaitScale);
        // AppKit may track the picker's menu before ShareAsync returns: the window closes from the dispatcher's work,
        // which runs meanwhile, as in any menu, once the menu's window is there (or it never came).
        _ = CloseOnceShown();
        var shared = window.ShareAsync(new ShareContent { Text = "Shared by the Cis window tests", Url = new Uri("https://example.com/") }, new Rect(20, 20, 80, 24));
        await WithinTime(limit + TimeSpan.FromSeconds(5), () => shared.IsCompleted);
        // A popover (_NSPopoverWindow) on macOS 26, also while another app is active.
        Check(appeared.Count > 0, appeared.Count > 0
            ? $"the share menu shows a window of its own: {string.Join(", ", appeared)}"
            : $"the share menu shows a window of its own: none came within {limit.TotalSeconds:0.#} s (the app {(active ? "active" : "behind another")}, {SharingServices()} sharing services for the items)");
        Check(shared.IsCompletedSuccessfully && shared.Result is null, $"closing the window took the menu down, nothing chosen: {shared.Status} {(shared.IsCompletedSuccessfully ? shared.Result : null)}");

        async Task CloseOnceShown()
        {
            var started = Stopwatch.GetTimestamp();
            while (appeared.Count == 0 && Stopwatch.GetElapsedTime(started) < limit)
            {
                await Task.Delay(50);
                Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
                foreach (var w in Windows())
                {
                    if (!before.Contains(w)) appeared.Add(NSString.ToManaged(Msg.Send(Msg.Send(w, Sel.Get("className")), Sel.Get("description"))));
                }
            }
            // Shown a moment, as a user would see it, before the window goes and takes it down.
            await Task.Delay(200);
            window.Dispose();
        }

        // How many services the system offers for what is shared, as the picker lists them.
        static long SharingServices()
        {
            using var pool = AutoreleasePool.Push();
            var items = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), NSString.Create("Shared by the Cis window tests"));
            var services = Msg.Send(ObjCRuntime.GetClass("NSSharingService"), Sel.Get("sharingServicesForItems:"), items);
            return services == 0 ? 0 : (long)Msg.Send(services, Sel.Get("count"));
        }
    }

    /// <summary>
    /// A file's icon, thumbnail and app, given on the UI thread, and Quick Look's panel on a file of the script's own,
    /// which finds the app delegate at the end of the responder chain, shows its files and is closed again. What opens
    /// what isn't changed: outside a bundle it can't be.
    /// </summary>
    private async Task FilePictures()
    {
        Step("file pictures");
        var platform = _platform!;
        var folder = Directory.CreateTempSubdirectory("cis-window-tests-");
        try
        {
            string[] files = [System.IO.Path.Combine(folder.FullName, "one.txt"), System.IO.Path.Combine(folder.FullName, "two.txt")];
            foreach (var file in files) await File.WriteAllTextAsync(file, "Shown by the Cis window tests\n");

            var icon = platform.FileImages.GetIconAsync(files[0], 64);
            var thumbnail = platform.FileImages.GetThumbnailAsync(files[0], 64);
            var opener = platform.DefaultApps.FindForFileAsync(files[0]);
            await WithinTime(TimeSpan.FromSeconds(30), () => icon.IsCompleted && thumbnail.IsCompleted && opener.IsCompleted);
            Check(icon.IsCompletedSuccessfully && icon.Result is { Width: 64, Height: 64 }, $"a text file has an icon: {icon.Status}");
            Check(thumbnail.IsCompletedSuccessfully && thumbnail.Result is { Width: <= 64, Height: <= 64 }, $"and a thumbnail of its text: {thumbnail.Status}");
            Check(opener.IsCompletedSuccessfully && opener.Result is { Name.Length: > 0, IsThisApp: false }, $"and an app that opens it: {(opener.IsCompletedSuccessfully ? opener.Result : null)}");
            var made = platform.DefaultApps.MakeDefaultAsync(DefaultAppTarget.Extension("txt"));
            await WithinTime(TimeSpan.FromSeconds(5), () => made.IsCompleted);
            Check(made.Exception?.InnerException is InvalidOperationException, $"outside a bundle the app can't be the default: {made.Status}");

            Check(platform.FileImages.CanShowPreview && !platform.FileImages.ShowPreview([System.IO.Path.Combine(folder.FullName, "gone.txt")]), "a preview of nothing isn't shown");
            Check(platform.FileImages.ShowPreview(files), "Quick Look shows files");
            var panel = MacFileImages.Panel;
            nint Items() => Msg.Send(Msg.Send(panel, Sel.Get("dataSource")), Sel.Get("numberOfPreviewItemsInPreviewPanel:"), panel);
            await WithinTime(TimeSpan.FromSeconds(10), () => Msg.SendBool(panel, Sel.Get("isVisible")) && Msg.Send(panel, Sel.Get("dataSource")) != 0);
            Check(Msg.SendBool(panel, Sel.Get("isVisible")), "its panel is up");
            Check(Msg.Send(panel, Sel.Get("currentController")) == ((MacPlatform)platform).DelegateHandle && Items() == 2, $"the app gives it both files: {Items()}");
            Check(platform.FileImages.ShowPreview([files[1]]) && Items() == 1, "shown another, the panel up shows that");
            platform.FileImages.ClosePreview();
            await WithinTime(TimeSpan.FromSeconds(10), () => !Msg.SendBool(panel, Sel.Get("isVisible")));
            Check(!Msg.SendBool(panel, Sel.Get("isVisible")), "and it closes");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
