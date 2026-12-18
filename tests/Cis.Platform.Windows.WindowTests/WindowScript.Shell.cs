using System.Diagnostics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The app's files with Explorer: files and a folder of the script's own moved to the Recycle Bin (and deleted from it
/// again), the bin saying where each is; what nothing opens (files, URLs) isn't opened, with no Open with dialog put up
/// instead; what opens is told apart from it without opening it. Explorer isn't shown and nothing is opened for real: a test doesn't
/// put windows up on the user's desktop (both were checked by hand, see the roadmap).
/// </summary>
internal sealed partial class WindowScript
{
    private async Task FilesWithTheSystem()
    {
        Step("files with Explorer");
        var platform = _platform!;
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-shell-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        try
        {
            var gone = System.IO.Path.Combine(folder, "nothing here.txt");
            Check(!platform.RevealFile(gone) && !platform.OpenFile(gone), "nothing at a path: nothing is shown or opened");
            var relative = false;
            try
            {
                _ = platform.OpenFile("relative.txt");
            }
            catch (ArgumentException)
            {
                relative = true;
            }
            Check(relative, "a path that isn't a full one is refused");

            // What nothing opens: no app has the type, the file has no type, a shortcut points at nothing or at such a file.
            var unknown = System.IO.Path.Combine(folder, "unknown.cis-window-test");
            var untyped = System.IO.Path.Combine(folder, "untyped");
            var text = System.IO.Path.Combine(folder, "notes.txt");
            foreach (var file in new[] { unknown, untyped, text }) await File.WriteAllTextAsync(file, "the window tests' own file");
            var toNothing = System.IO.Path.Combine(folder, "to nothing.lnk");
            var toUnknown = System.IO.Path.Combine(folder, "to unknown.lnk");
            var toText = System.IO.Path.Combine(folder, "to notes.lnk");
            var toFolder = System.IO.Path.Combine(folder, "to folder.lnk");
            var made = MakeShortcut(toNothing, gone) && MakeShortcut(toUnknown, unknown) && MakeShortcut(toText, text) && MakeShortcut(toFolder, folder);
            Check(made, "the shortcuts are made");
            var openWith = Process.GetProcessesByName("OpenWith").Select(p => p.Id).ToHashSet();
            Check(!platform.OpenFile(unknown) && !platform.OpenFile(untyped) && !platform.OpenFile(toNothing) && !platform.OpenFile(toUnknown),
                "a file of a type no app has, one with no type, and shortcuts to nothing and to such a file aren't opened");
            Check(!platform.OpenUrl(new Uri("cis-window-tests-nothing:hello")) && !platform.OpenUrl(new Uri(unknown)) && !platform.OpenUrl(new Uri(gone)),
                "nor are a URL of a scheme no app has, and file URLs of such a file and of nothing");
            await Task.Delay(500);
            var dialogs = Process.GetProcessesByName("OpenWith").Where(p => !openWith.Contains(p.Id)).ToList();
            Check(dialogs.Count == 0, $"and no Open with dialog is put up instead: {string.Join(", ", dialogs.Select(p => p.Id))}");
            foreach (var dialog in dialogs) dialog.Kill();
            Check(WinShell.ShortcutTarget(toText) == text && WinShell.ShortcutTarget(text) is null,
                $"a shortcut's target is read, and a file that isn't one has none: {WinShell.ShortcutTarget(toText)}");
            Check(WinShell.Opens(text, 0) && WinShell.Opens(folder, 0) && WinShell.Opens(toText, 0) && WinShell.Opens(toFolder, 0),
                "what opens is told apart without opening it: a text file, a folder, shortcuts to them");
            Check(WinShell.HasApp("https", Shell32.ASSOCF_IS_PROTOCOL) && !WinShell.HasApp("cis-window-tests-nothing", Shell32.ASSOCF_IS_PROTOCOL),
                "and https has an app (Windows comes with a browser), a scheme of nothing none");
            var relativeUrl = false;
            try
            {
                _ = platform.OpenUrl(new Uri("relative/page", UriKind.Relative));
            }
            catch (ArgumentException)
            {
                relativeUrl = true;
            }
            Check(relativeUrl, "a relative URL is refused");

            // The Recycle Bin: a file, and a folder with a file in it.
            var moved = System.IO.Path.Combine(folder, "moved to the Recycle Bin.txt");
            await File.WriteAllTextAsync(moved, "moved to the Recycle Bin by the window tests");
            var where = await Trashed(platform, moved);
            var bin = System.IO.Path.Combine(System.IO.Path.GetPathRoot(moved)!, "$Recycle.Bin") + "\\";
            Check(where is not null && where.StartsWith(bin, StringComparison.OrdinalIgnoreCase) && File.Exists(where) && !File.Exists(moved)
                    && await File.ReadAllTextAsync(where) == "moved to the Recycle Bin by the window tests",
                $"the file went to the Recycle Bin, which says where: {where}");
            var movedFolder = System.IO.Path.Combine(folder, "a folder for the Recycle Bin");
            Directory.CreateDirectory(movedFolder);
            await File.WriteAllTextAsync(System.IO.Path.Combine(movedFolder, "inside.txt"), "inside");
            var whereFolder = await Trashed(platform, movedFolder);
            Check(whereFolder is not null && whereFolder.StartsWith(bin, StringComparison.OrdinalIgnoreCase) && Directory.Exists(whereFolder)
                    && File.Exists(System.IO.Path.Combine(whereFolder, "inside.txt")) && !Directory.Exists(movedFolder),
                $"so did the folder, with what it held: {whereFolder}");
            foreach (var recycled in new[] { where, whereFolder }) TakeOutOfTheBin(recycled);

            var missing = platform.MoveToTrashAsync(gone);
            try
            {
                await missing;
            }
            catch (FileNotFoundException)
            {
            }
            Check(missing.Exception?.InnerException is FileNotFoundException, $"nothing at the path: FileNotFoundException ({missing.Exception?.InnerException?.GetType().Name ?? "none"})");
            Check(_uiThread == Environment.CurrentManagedThreadId, "the tasks complete on the UI thread");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<string?> Trashed(IPlatform platform, string path)
    {
        try
        {
            return await platform.MoveToTrashAsync(path);
        }
        catch (IOException ex)
        {
            Console.WriteLine($"window tests: \"{path}\" wasn't moved to the Recycle Bin: {ex.Message}");
            return null;
        }
    }

    /// <summary>The script's own item, deleted from the Recycle Bin again: its <c>$R</c> item and the <c>$I</c> file that says where it came from.</summary>
    private static void TakeOutOfTheBin(string? recycled)
    {
        if (recycled is null) return;
        var name = System.IO.Path.GetFileName(recycled);
        if (!name.StartsWith("$R", StringComparison.Ordinal)) return;
        var info = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(recycled)!, "$I" + name[2..]);
        if (Directory.Exists(recycled)) Directory.Delete(recycled, recursive: true);
        else File.Delete(recycled);
        File.Delete(info);
    }

    /// <summary>Makes a shortcut at <paramref name="path"/> to <paramref name="target"/>, as Explorer's New Shortcut does.</summary>
    private static unsafe bool MakeShortcut(string path, string target)
    {
        var clsid = Shell32.CLSID_ShellLink;
        var iid = IShellLinkW.IID;
        IShellLinkW* link = null;
        IPersistFile* file = null;
        if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&link) < 0) return false;
        try
        {
            var persistIid = IPersistFile.IID;
            if (((IUnknown*)link)->QueryInterface(&persistIid, (void**)&file) < 0) return false;
            fixed (char* to = target)
            fixed (char* at = path)
            {
                return link->SetPath(to) >= 0 && file->Save(at, 1) >= 0;
            }
        }
        finally
        {
            Com.Release(ref file);
            Com.Release(ref link);
        }
    }
}
