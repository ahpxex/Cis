namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The documents opened lately: none for the app under the <c>dotnet</c> host (it has no id of its own, nor document
/// types it opens); under an id of the script's own, files of the script's own of a type no program id names that id for
/// aren't filed under it, as the shell lists an app's own types alone, and the list empties. The script registers no type
/// for real (a test doesn't change what opens the user's files): the order of the list and the jump list's Recent
/// category were checked by hand with the published Books (see the roadmap). The shortcuts the shell made among the user's
/// recent items for those files are deleted after.
/// </summary>
internal sealed partial class WindowScript
{
    private const string RecentTestAppId = "Cis.WindowTests.Recent";

    private async Task RecentDocumentsStep()
    {
        Step("recent documents");
        Check(_platform!.RecentDocuments is null, "under the dotnet host the app keeps no list of recent documents");
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-recent-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        var first = System.IO.Path.Combine(folder, $"cis-window-tests-recent-{Environment.ProcessId}-first.txt");
        var second = System.IO.Path.Combine(folder, $"cis-window-tests-recent-{Environment.ProcessId}-second.txt");
        var recent = new WinRecentDocuments(RecentTestAppId);
        try
        {
            foreach (var file in new[] { first, second }) await File.WriteAllTextAsync(file, "the window tests' own file");
            Check(recent.Capacity >= 1, $"it keeps some: {recent.Capacity}");
            Check(Throws<ArgumentException>(() => recent.Add("relative.txt")), "a path that isn't a full one is refused");
            recent.Clear();
            recent.Add(first);
            recent.Add(second);
            recent.Add(System.IO.Path.Combine(folder, "nothing here.txt"));
            var paths = await Settled(() => recent.Paths, paths => paths.Count > 0, TimeSpan.FromSeconds(1));
            Check(paths.Count == 0, $"files of a type not the app's aren't filed under it: {string.Join(", ", paths)}");
            recent.Clear();
            Check(recent.Paths.Count == 0, "the list is emptied");
        }
        finally
        {
            recent.Clear();
            // The shortcuts the shell made for the script's files among the user's recent items, and nothing else.
            var items = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            foreach (var file in new[] { first, second })
            {
                var shortcut = System.IO.Path.Combine(items, System.IO.Path.GetFileName(file) + ".lnk");
                if (File.Exists(shortcut)) File.Delete(shortcut);
            }
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>What <paramref name="read"/> gives once <paramref name="done"/> holds, or after <paramref name="patience"/>: the shell writes its lists as it goes.</summary>
    private async Task<IReadOnlyList<string>> Settled(Func<IReadOnlyList<string>> read, Func<IReadOnlyList<string>, bool> done, TimeSpan patience)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var value = read();
        while (!done(value) && clock.Elapsed < patience)
        {
            await Delay(TimeSpan.FromMilliseconds(100));
            value = read();
        }
        return value;
    }
}
