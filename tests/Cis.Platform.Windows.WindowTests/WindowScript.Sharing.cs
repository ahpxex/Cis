using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The share sheet: there is one, nothing to share is refused, and the title it shows says what is shared. The sheet
/// itself is the system's UI over the desktop, so it opens only where asked (<c>CIS_TEST_SHARE_SHEET=1</c>, on a machine
/// of its own, as the VM, run at medium integrity: elevated, the sheet can't list the apps): shared from the window, text, a link and a file of the script's own, it asks for them and
/// comes up in front; a second share meanwhile is refused; closed as its close button closes it, the share completes
/// with no app.
/// </summary>
internal sealed partial class WindowScript
{
    private async Task Sharing()
    {
        Step("sharing");
        var view = _view!;
        Check(view.SupportsSharing, "Windows has a share sheet");
        Check(Throws<ArgumentException>(() => _ = view.ShareAsync(new ShareContent(), default)), "nothing to share is refused");
        Check(WinShareSheet.TitleOf(new ShareContent { Files = [@"C:\Books\Walk.epub"], Text = "A book" }, "Window") == "Walk.epub", "the title of one file is its name");
        Check(WinShareSheet.TitleOf(new ShareContent { Text = "  First line\nsecond" }, "Window") == "First line", "of text, its first line");
        Check(WinShareSheet.TitleOf(new ShareContent { Url = new Uri("https://example.com/a") }, "Window") == "https://example.com/a", "of a link, the link");
        Check(WinShareSheet.TitleOf(new ShareContent { Files = [@"C:\a.txt", @"C:\b.txt"] }, "Window") == "Window", "of several files, the window's title");
        if (Environment.GetEnvironmentVariable("CIS_TEST_SHARE_SHEET") != "1")
        {
            NotChecked("the share sheet: it is the system's UI over the desktop (CIS_TEST_SHARE_SHEET=1 on a machine of its own)");
            return;
        }
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-share-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        var file = System.IO.Path.Combine(folder, "Shared by the Cis window tests.txt");
        nint sheet = 0;
        try
        {
            await File.WriteAllTextAsync(file, "A file the Cis window tests shared.");
            var content = new ShareContent { Text = "Shared by the Cis window tests", Url = new Uri("https://example.com/cis"), Files = [file] };
            var shared = view.ShareAsync(content, new Rect(10, 10, 80, 24));
            Check(Throws<InvalidOperationException>(() => _ = view.ShareAsync(content, default)), "a second share while one is under way is refused");
            await Until(() => view.ShareSheet?.WasAsked == true || shared.IsCompleted, TimeSpan.FromSeconds(10));
            Check(view.ShareSheet?.WasAsked == true, $"the sheet asked for what is shared and was given it: {shared.Status} {shared.Exception?.InnerException?.Message}");
            await Until(() => GetForegroundWindow() != Hwnd, TimeSpan.FromSeconds(5));
            sheet = GetForegroundWindow();
            Check(sheet != Hwnd && Native.ClassOf(sheet) == "ApplicationFrameWindow", $"the sheet came up in front of the window: {Native.ClassOf(sheet)} \"{Native.TitleOf(sheet)}\"");
            Check(Throws<InvalidOperationException>(() => _ = view.ShareAsync(content, default)), "and while it is up, another is refused");
            // Long enough to look at it (the VM's job captures the screen meanwhile).
            await Delay(TimeSpan.FromSeconds(3));
            Check(!shared.IsCompleted, "the share waits for the sheet");
            // Closed as its close button closes it: Esc sent with SendInput doesn't reach the sheet, whose frame has the
            // foreground but not the keyboard focus of the system's view inside it.
            Check(PostMessageW(sheet, WM_CLOSE, 0, 0) != 0, "the sheet was told to close");
            await Until(() => shared.IsCompleted, TimeSpan.FromSeconds(10));
            Check(shared.IsCompletedSuccessfully && shared.Result is null, $"dismissed, the share completes with no app: {shared.Status} {(shared.IsCompletedSuccessfully ? shared.Result : shared.Exception?.InnerException?.Message)}");
            Check(view.ShareSheet?.IsSharing == false, "and another may start");
            await Until(() => IsWindowVisible(sheet) == 0, TimeSpan.FromSeconds(5));
            Check(IsWindowVisible(sheet) == 0, "the sheet went away");
        }
        finally
        {
            // A sheet left up by a failed check would sit over the desktop: it goes with the test.
            if (sheet != 0 && sheet != Hwnd && IsWindowVisible(sheet) != 0 && Native.ClassOf(sheet) == "ApplicationFrameWindow") _ = PostMessageW(sheet, WM_CLOSE, 0, 0);
            Directory.Delete(folder, recursive: true);
        }
    }
}
