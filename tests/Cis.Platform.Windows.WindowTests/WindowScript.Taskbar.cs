using System.Diagnostics;
using System.Text;
using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The taskbar button: the progress and badge set on the window's button once Explorer says it exists, and again when
/// it makes it anew; a request for attention; the commands as a jump list, written under an app id of the test's own
/// (the list a real app writes is its executable's, which the dotnet host running the tests isn't), whose entry a
/// second run of the program hands to this one, which chooses it (a disabled command, or another run's entry, chosen
/// by no one); and the list deleted as the platform stops.
/// </summary>
internal sealed partial class WindowScript
{
    private string? _jumpListAppId;
    private string? _jumpListFile;

    private static string CustomDestinations =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent\CustomDestinations");

    private async Task TaskbarButton()
    {
        Step("taskbar button");
        var platform = (WinPlatform)_platform!;
        var tile = platform.Tile!;
        Check(ReferenceEquals(platform.AppTile, tile), "the platform's tile is the taskbar's");

        // Explorer says the button exists once the window is shown; where there is no taskbar, nothing says so.
        await Until(() => platform.TaskbarButtons.Contains(Hwnd), TimeSpan.FromSeconds(3));
        var button = platform.TaskbarButtons.Contains(Hwnd);
        if (!button) NotChecked("the taskbar button's progress and badge: Explorer never said the window's button exists (no taskbar here)");
        var updates = tile.ButtonUpdates;
        tile.Progress = 0.5;
        tile.Badge = "3";
        if (button)
        {
            Check(tile.ButtonUpdates == updates + 2, $"the progress and the badge were each set on the window's button: {tile.ButtonUpdates - updates} updates");
            Check(tile.LastFailure is null, $"the taskbar took them: {tile.LastFailure}");
        }
        updates = tile.ButtonUpdates;
        tile.Progress = 0.50001;
        Check(tile.ButtonUpdates == updates && tile.Progress == 0.50001, $"a change the bar wouldn't show isn't told the taskbar: {tile.ButtonUpdates - updates} updates, {tile.Progress}");
        // Explorer making the button anew (it restarted): the progress and badge are set on it again.
        _ = SendMessageW(Hwnd, WinPlatform.TaskbarButtonCreatedMessage, 0, 0);
        Check(platform.TaskbarButtons.Contains(Hwnd) && tile.ButtonUpdates == updates + 1,
            $"a button made anew shows them again: {tile.ButtonUpdates - updates} updates");
        if (button) Check(tile.LastFailure is null, $"the taskbar took them again: {tile.LastFailure}");
        foreach (var state in (TileProgressState[])[TileProgressState.Paused, TileProgressState.Error, TileProgressState.Indeterminate, TileProgressState.Normal])
        {
            updates = tile.ButtonUpdates;
            tile.ProgressState = state;
            if (button) Check(tile.ButtonUpdates == updates + 1 && tile.LastFailure is null, $"the taskbar takes {state}: {tile.LastFailure}");
        }

        // The buttons under the window's preview: added, changed, pressed as the taskbar says so, and added again to a button made anew.
        var view = (WinView)_view!;
        var pressed = new List<string>();
        ViewThumbnailButton Thumbnail(string name, bool enabled = true) => new(Bitmap.Create(32, 32, 0, static (pixels, _) => pixels.Fill(255)), name, () => pressed.Add(name)) { IsEnabled = enabled };
        Check(view.TrySetThumbnailButtons([Thumbnail("Previous", enabled: false), Thumbnail("Play")]), "Windows shows thumbnail buttons");
        if (button) Check(view.ThumbnailButtonUpdates == 1 && tile.LastFailure is null, $"the taskbar took them: {tile.LastFailure}");
        void Press(int id) => _ = SendMessageW(Hwnd, WM_COMMAND, (nuint)((Interop.Windows.Taskbar.THBN_CLICKED << 16) | (uint)id), 0);
        Press(0);
        Press(1);
        Press(2);
        Check(pressed is ["Play"], $"a press reaches the app, not one of a disabled or missing button: {string.Join(", ", pressed)}");
        _ = view.TrySetThumbnailButtons([Thumbnail("Previous"), Thumbnail("Pause"), Thumbnail("Next")]);
        if (button) Check(view.ThumbnailButtonUpdates == 2 && tile.LastFailure is null, $"and took more of them: {tile.LastFailure}");
        Press(2);
        Check(pressed is ["Play", "Next"], $"the new ones are pressed: {string.Join(", ", pressed)}");
        _ = view.TrySetThumbnailButtons([]);

        tile.Progress = 2;
        Check(tile.Progress == 1, $"progress past the end is the end: {tile.Progress}");
        tile.Progress = -1;
        Check(tile.Progress == 0, $"and before the start the start: {tile.Progress}");
        var refused = false;
        try
        {
            tile.Progress = double.NaN;
        }
        catch (ArgumentException)
        {
            refused = true;
        }
        Check(refused && tile.Progress == 0, $"NaN is no progress: {tile.Progress}");
        tile.Progress = null;
        tile.Badge = "";
        Check(tile.Badge is null, $"an empty badge is none: {tile.Badge}");

        // Attention: an active app's button doesn't flash (Windows lights it only for an app in the background).
        var attention = tile.RequestAttention(AttentionRequest.Critical);
        attention.Dispose();
        attention.Dispose();
        if (platform.IsActive) NotChecked("the button flashing for attention: the app is the active one here");

        await JumpList(tile);
    }

    private async Task JumpList(WinAppTile tile)
    {
        Step("jump list");
        var chosen = new List<string>();
        var menu = tile.Menu;
        var first = (WinShellMenuItem)menu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("First"));
        first.Text = "First command";
        var second = (WinShellMenuItem)menu.Insert(1, NativeMenuItemKind.Command, () => chosen.Add("Second"));
        second.Text = "Second command";
        second.IsEnabled = false;
        var more = (WinShellMenuItem)menu.Insert(2, NativeMenuItemKind.Submenu);
        more.Text = "More";
        var third = (WinShellMenuItem)more.Submenu!.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("Third"));
        third.Text = "Third command";

        // The app's own list waits for an executable of its own that may write to the shell: none here.
        await Until(() => tile.JumpList is not null, TimeSpan.FromMilliseconds(600));
        Check(tile.JumpList is null, "the tests' run (the dotnet host, CIS_NO_SHELL_REGISTRATION) wrote no jump list of its own");

        var executable = Environment.ProcessPath!;
        _jumpListAppId = $"io.github.ahpxex.cis.windowtests.{Environment.ProcessId}";
        var started = DateTime.UtcNow.AddSeconds(-2);
        // With the shell's Recent category among the app's own: appending it is checked to fail in no way but the shell's
        // refusing categories (shown among the tasks then); what it lists was checked by hand with the published Books.
        var written = tile.WriteList(executable, _jumpListAppId, recent: true);
        await Until(() => written.IsCompleted, TimeSpan.FromSeconds(10));
        var jumpList = tile.JumpList!;
        Check(written.IsCompletedSuccessfully && jumpList.IsWritten && jumpList.LastFailure is null,
            $"the jump list was written: {written.Status}, {jumpList.LastFailure ?? written.Exception?.ToString()}");
        if (jumpList.CategoriesShownAsTasks)
            NotChecked("the jump list's categories: the shell refuses them here (it isn't tracking what was opened); their entries were shown among the tasks");
        _jumpListFile = FindJumpListFile(started, WinJumpList.Arguments(first.Id));
        if (_jumpListFile is null)
        {
            Fail($"the jump list's file holds the first command's entry: none in {CustomDestinations} does");
        }
        else
        {
            // Its strings are UTF-16 at whatever byte they fall on: looked for as bytes.
            var bytes = File.ReadAllBytes(_jumpListFile);
            bool Holds(string text) => bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;
            foreach (var expected in (string[])["First command", "Third command", WinJumpList.Arguments(third.Id)])
                Check(Holds(expected), $"the list holds \"{expected}\"");
            Check(!Holds("Second command") && !Holds(WinJumpList.Arguments(second.Id)), "and not the disabled command");
            Check(jumpList.CategoriesShownAsTasks || Holds("More"), "the submenu is a category named with its text");
        }

        // A run of the program (the dotnet host, as the tests run) for an entry hands its command to this one.
        Check(await HandOver(WinPlatform.TileCommandValue(first.Id)) == 0, "a run for the first command's entry handed it over");
        await Until(() => chosen.Count > 0);
        Check(chosen is ["First"], $"the command was chosen, once: {string.Join(", ", chosen)}");
        Check(await HandOver(WinPlatform.TileCommandValue(third.Id)) == 0, "a run for the submenu's command's entry handed it over");
        await Until(() => chosen.Count > 1);
        Check(chosen is ["First", "Third"], $"the submenu's command was chosen: {string.Join(", ", chosen)}");
        Check(await HandOver(WinPlatform.TileCommandValue(second.Id)) == 0, "a run for the disabled command handed it over: the command is this run's");
        var other = WinPlatform.TileCommandToken[0] == '0' ? "1" : "0";
        Check(await HandOver($"{other}{WinPlatform.TileCommandToken[1..]}-{first.Id}") == 5, "a run for another run's entry (a list left by a run that ended) hands it to no one");
        Check(await HandOver($"{WinPlatform.TileCommandToken}-x") == 5, "nor one whose id is no number");
        await Frames(2);
        Check(chosen is ["First", "Third"], $"the disabled command and the others weren't chosen: {string.Join(", ", chosen)}");
        // Left written: the platform deletes it as it stops (CheckJumpListGone).
    }

    /// <summary>Runs the program to hand <paramref name="value"/> over as a jump list entry's run does; its exit code.</summary>
    private static async Task<int> HandOver(string value)
    {
        var self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(self), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "Cis.Platform.Windows.WindowTests.dll"));
        start.ArgumentList.Add("--hand-over-tile-command");
        start.ArgumentList.Add(value);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            // Awaited on the UI thread, whose messages go on meanwhile: the other run's message is answered.
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            process.Kill();
            return -1;
        }
        var said = await errors;
        if (said.Length > 0) Console.Error.WriteLine($"window tests: the run handing {value} over said: {said}");
        return process.ExitCode;
    }

    /// <summary>The jump list file written since <paramref name="since"/> that holds <paramref name="arguments"/>; null if none does.</summary>
    private static string? FindJumpListFile(DateTime since, string arguments)
    {
        if (!Directory.Exists(CustomDestinations)) return null;
        var bytes = Encoding.Unicode.GetBytes(arguments);
        foreach (var file in Directory.EnumerateFiles(CustomDestinations, "*.customDestinations-ms"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= since && File.ReadAllBytes(file).AsSpan().IndexOf(bytes) >= 0) return file;
            }
            catch (IOException)
            {
                // Being written by the shell for another app.
            }
        }
        return null;
    }

    /// <summary>After the run: the jump list the step left written was deleted as the platform stopped.</summary>
    private void CheckJumpListGone()
    {
        if (_jumpListFile is null) return;
        Check(!File.Exists(_jumpListFile), $"the platform deleted the jump list as it stopped: {_jumpListFile} is still there (app id {_jumpListAppId})");
        _jumpListFile = null;
    }
}
