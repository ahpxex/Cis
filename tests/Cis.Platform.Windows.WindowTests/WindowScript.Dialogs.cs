using System.Runtime.CompilerServices;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The system's dialogs, as the user would meet them, answered the way the user's clicks and keys answer them: each
/// window's own (owned by it, the window disabled meanwhile, one at a time), what they show of the options, cancelling,
/// accepting in a folder of the test's own (names typed into the name box, as the user types them; nothing is opened
/// or written), a window closing with one up or about to appear, and the message box's buttons and check box; and the
/// app's message box, which disables every window, the window with the keyboard getting it back as it closes.
/// </summary>
internal sealed partial class WindowScript
{
    /// <summary>The longest a step waits for a system dialog to appear: the shell's first one in a process takes a while.</summary>
    private static readonly TimeSpan s_dialogPatience = TimeSpan.FromSeconds(20);

    private async Task Dialogs(WinView view)
    {
        var folder = Directory.CreateTempSubdirectory("cis-dialogs-").FullName;
        try
        {
            await DialogsIn(view, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private async Task DialogsIn(WinView view, string folder)
    {
        await OpenDialog(view);
        await Accepting(view, folder);
        await SaveDialog();
        await FolderDialog(view);
        await GivenUpAsItOpens();
        await Printing(view);
        await MessageBoxes(view);
        await AppMessageBox(view);
    }

    private async Task OpenDialog(WinView view)
    {
        Step("dialogs: open files");
        var folder = System.IO.Path.GetTempPath();
        var open = view.OpenFilesAsync(new OpenFileOptions
        {
            Title = "Cis test: open",
            AllowMultiple = true,
            StartFolder = folder,
            FileTypes = [new FileType("Text", ["txt"]), new FileType("Image", ["png", "jpg"])],
        });
        Check(view.IsDialogUp, "the view has a dialog up once it asked for files");
        Check(Throws<InvalidOperationException>(() => view.OpenFoldersAsync(new OpenFolderOptions())), "a second dialog of the view is refused while one is up");
        Check(Throws<InvalidOperationException>(() => view.TakeFocus()), "automation can't take the keyboard while a dialog is up");
        Check(Throws<InvalidOperationException>(() => view.SendMouse(PointerEventKind.Move, new Point(10, 10), PointerButtons.None, KeyModifiers.None, 0)),
            "automation's mouse is refused while a dialog is up");
        var dialog = await DialogWindow(view);
        if (dialog == 0)
        {
            Fail($"the open dialog appeared: no dialog window owned by the view's ({DescribeDialogThread(view)})");
            return;
        }
        Check(Native.TitleOf(dialog) == "Cis test: open", $"the open dialog's title is the one asked: \"{Native.TitleOf(dialog)}\"");
        Check(IsWindowEnabled(Hwnd) == 0, "the window is disabled while its dialog is up");
        var combos = Native.Descendants(dialog).Where(w => Native.ClassOf(w) == "ComboBox").Select(Native.ComboItems).ToList();
        string[] kinds = ["Text, Image (*.txt;*.png;*.jpg)", "Text (*.txt)", "Image (*.png;*.jpg)"];
        Check(combos.Exists(items => items.SequenceEqual(kinds)),
            $"the open dialog offers the kinds of file, all of them together first: {string.Join(" | ", combos.Select(c => string.Join(", ", c)))}");
        // Cancelled as its title bar's close button does.
        _ = PostMessageW(dialog, WM_CLOSE, 0, 0);
        var files = await Answer(open);
        Check(files is { Count: 0 }, $"the open dialog cancelled gives no files: {(files is null ? "no answer" : string.Join(", ", files))}");
        Check(!view.IsDialogUp, "the view has no dialog up once it was cancelled");
        Check(IsWindowEnabled(Hwnd) != 0, "the window takes input again once its dialog was cancelled");
    }

    /// <summary>
    /// Each file dialog accepted as the user accepts one, with names typed into its name box and its Open, Save or Select
    /// Folder button: files the test made, a name to save as (which the dialog completes with the kind's extension, and
    /// nothing writes), and a folder the test made.
    /// </summary>
    private async Task Accepting(WinView view, string folder)
    {
        Step("dialogs: accepted");
        File.WriteAllText(System.IO.Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(System.IO.Path.Combine(folder, "b.txt"), "b");
        var inner = Directory.CreateDirectory(System.IO.Path.Combine(folder, "inner")).FullName;

        var open = view.OpenFilesAsync(new OpenFileOptions { AllowMultiple = true, StartFolder = folder, FileTypes = [new FileType("Text", ["txt"])] });
        if (await NameBox(view, "the open dialog") is { } openDialog)
        {
            Native.SetText(openDialog.Name, "\"a.txt\" \"b.txt\"");
            _ = PostMessageW(openDialog.Dialog, WM_COMMAND, IDOK, 0);
        }
        var files = await Answer(open);
        string[] expected = [System.IO.Path.Combine(folder, "a.txt"), System.IO.Path.Combine(folder, "b.txt")];
        Check(files is not null && files.Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(expected, StringComparer.OrdinalIgnoreCase),
            $"the open dialog accepted with two names gives the two files: {(files is null ? "no answer" : string.Join(", ", files))}");

        var save = view.SaveFileAsync(new SaveFileOptions { StartFolder = folder, SuggestedName = "Cis accepted", FileTypes = [new FileType("JSON", ["json"])] });
        if (await NameBox(view, "the save dialog") is { } saveDialog) _ = PostMessageW(saveDialog.Dialog, WM_COMMAND, IDOK, 0);
        var destination = await Answer(save);
        var path = System.IO.Path.Combine(folder, "Cis accepted.json");
        Check(string.Equals(destination?.Path, path, StringComparison.OrdinalIgnoreCase),
            $"the save dialog accepted gives the name suggested with the kind's extension, in its folder: {destination}");
        Check(!File.Exists(path), "and nothing is written there: saving is the app's");

        var pick = view.OpenFoldersAsync(new OpenFolderOptions { StartFolder = inner });
        if (await NameBox(view, "the folder dialog") is { } folderDialog)
        {
            Native.SetText(folderDialog.Name, "");
            _ = PostMessageW(folderDialog.Dialog, WM_COMMAND, IDOK, 0);
        }
        var picked = await Answer(pick);
        Check(picked is [{ Path: var chosen }] && string.Equals(chosen.TrimEnd('\\'), inner, StringComparison.OrdinalIgnoreCase),
            $"the folder dialog accepted in a folder gives that folder: {(picked is null ? "no answer" : string.Join(", ", picked))}");
    }

    private const uint WM_COMMAND = 0x0111;
    private const nuint IDOK = 1;

    /// <summary>The folder picker's name box: a plain edit, control <c>edt1</c>.</summary>
    private const int FolderNameBoxId = 0x0480;

    /// <summary>The file dialog up for <paramref name="view"/> and its name box, once it appeared.</summary>
    private async Task<(nint Dialog, nint Name)?> NameBox(WinView view, string what)
    {
        var dialog = await DialogWindow(view);
        if (dialog == 0)
        {
            Fail($"{what} appeared: no dialog window owned by the view's ({DescribeDialogThread(view)})");
            return null;
        }
        var name = (nint)0;
        // A file's name is typed into a combo box's edit; a folder's into a plain edit.
        await Until(() => (name = Native.Descendants(dialog).Find(w => Native.ClassOf(w) == "Edit"
            && (Native.GetDlgCtrlID(w) == FolderNameBoxId
                || (Native.ClassOf(Native.GetParent(w)) == "ComboBox" && Native.ClassOf(Native.GetParent(Native.GetParent(w))) == "ComboBoxEx32")))) != 0);
        if (name != 0) return (dialog, name);
        Fail($"{what} has a name box: {string.Join(", ", Native.Descendants(dialog).Select(w => $"{Native.ClassOf(w)} {Native.GetDlgCtrlID(w)} under {Native.ClassOf(Native.GetParent(w))}"))}");
        _ = PostMessageW(dialog, WM_CLOSE, 0, 0);
        return null;
    }

    /// <summary>A window closing with its save dialog up: the dialog goes, and the answer is a closed view's.</summary>
    private async Task SaveDialog()
    {
        Step("dialogs: save, the window closing");
        var other = OpenOther("Cis window tests (save)");
        var save = other.SaveFileAsync(new SaveFileOptions { Title = "Cis test: save", SuggestedName = "Cis test", FileTypes = [new FileType("JSON", ["json"])] });
        var dialog = await DialogWindow(other);
        var shown = other.Dialog;
        if (dialog == 0)
        {
            Fail($"the save dialog appeared: no dialog window owned by the view's ({DescribeDialogThread(other)})");
            other.Dispose();
            return;
        }
        Check(Native.TitleOf(dialog) == "Cis test: save", $"the save dialog's title is the one asked: \"{Native.TitleOf(dialog)}\"");
        var edits = Native.Descendants(dialog).Where(w => Native.ClassOf(w) == "Edit").Select(Native.TextOf).ToList();
        // The dialog shows the name with the kind's extension where Explorer shows extensions, without where it hides them.
        Check(edits.Exists(e => e is "Cis test" or "Cis test.json"), $"the save dialog starts with the name suggested: {string.Join(" | ", edits)}");
        var combos = Native.Descendants(dialog).Where(w => Native.ClassOf(w) == "ComboBox").Select(Native.ComboItems).ToList();
        Check(combos.Exists(items => items.SequenceEqual(["JSON (*.json)"])),
            $"the save dialog offers the kind of file, alone: {string.Join(" | ", combos.Select(c => string.Join(", ", c)))}");
        other.Dispose();
        var destination = await Answer(save);
        Check(save.IsCompleted && destination is null, $"the save dialog of a window closing answers nothing: {destination}");
        await Until(() => shown is not { IsRunning: true }, s_dialogPatience);
        Check(shown is not { IsRunning: true }, "the save dialog's thread ended once its window closed (the dialog closed with it)");
    }

    private async Task FolderDialog(WinView view)
    {
        Step("dialogs: a folder");
        var pick = view.OpenFoldersAsync(new OpenFolderOptions
        {
            Title = "Cis test: folder",
            Message = "Books in them & below are added.",
            AcceptLabel = "Add",
            AllowMultiple = true,
            ShowsHiddenFiles = true,
            StartFolder = System.IO.Path.GetTempPath(),
        });
        var dialog = await DialogWindow(view);
        if (dialog == 0)
        {
            Fail($"the folder dialog appeared: no dialog window owned by the view's ({DescribeDialogThread(view)})");
            return;
        }
        Check(Native.TitleOf(dialog) == "Cis test: folder", $"the folder dialog's title is the one asked: \"{Native.TitleOf(dialog)}\"");
        // The dialog makes the message's control a little after it appears.
        var texts = new List<string>();
        await Until(() => (texts = Native.Descendants(dialog).Select(Native.TextOf).ToList()).Exists(IsMessage));
        Check(texts.Exists(IsMessage), $"the folder dialog shows the message: {string.Join(" | ", texts.Where(t => t.Length > 0))}");
        Check(texts.Contains("Add"), "the folder dialog's button accepting says what was asked");
        _ = PostMessageW(dialog, WM_CLOSE, 0, 0);
        var folders = await Answer(pick);
        Check(pick.IsCompleted && folders is { Count: 0 }, $"the folder dialog cancelled gives no folder: {folders?.Count}");

        // The control's text has the ampersand as it was given to the dialog, doubled, or as it is drawn.
        static bool IsMessage(string text) => text is "Books in them && below are added." or "Books in them & below are added.";
    }

    /// <summary>A window closing as its dialogs begin: none is left up, and each answers a closed view's answer.</summary>
    private async Task GivenUpAsItOpens()
    {
        Step("dialogs: given up as they open");
        var other = OpenOther("Cis window tests (given up)");
        var folder = other.OpenFoldersAsync(new OpenFolderOptions { Title = "Cis test: given up" });
        var dialog = other.Dialog;
        other.Dispose();
        var answer = await Answer(folder);
        Check(folder.IsCompleted && answer is { Count: 0 }, $"a folder dialog of a window closed as it opens answers nothing: {answer?.Count}");
        await Until(() => dialog is not { IsRunning: true }, s_dialogPatience);
        Check(dialog is not { IsRunning: true }, "the folder dialog given up as it opened closed itself (its thread ended)");

        other = OpenOther("Cis window tests (given up)");
        var alert = other.ShowAlertAsync(new AlertOptions { Title = "Cis test: given up", Buttons = [new AlertButton("OK")] });
        dialog = other.Dialog;
        other.Dispose();
        var result = await Answer(alert);
        Check(result == new AlertResult(-1, false), $"a message box of a window closed as it opens answers no button: {result}");
        await Until(() => dialog is not { IsRunning: true }, s_dialogPatience);
        Check(dialog is not { IsRunning: true }, "the message box given up as it opened closed itself (its thread ended)");
    }

    private async Task MessageBoxes(WinView view)
    {
        Step("dialogs: a message box");
        AlertButton[] buttons = [new("Delete") { IsDestructive = true }, new("Cancel") { IsCancel = true }, new("Keep")];
        var options = new AlertOptions
        {
            Title = "Delete “Groceries”?",
            Message = "Its 4 reminders are deleted with it.",
            Buttons = buttons,
            Style = AlertStyle.Critical,
            SuppressionText = "Don't ask again",
        };
        var asked = view.ShowAlertAsync(options);
        Check(view.IsDialogUp, "the view has a dialog up once it showed a message box");
        var dialog = await DialogWindow(view);
        if (dialog == 0)
        {
            Fail($"the message box appeared: no dialog window owned by the view's ({DescribeDialogThread(view)})");
            return;
        }
        Check(Native.TitleOf(dialog) == "Cis window tests", $"the message box is captioned with the window's title: \"{Native.TitleOf(dialog)}\"");
        Check(IsWindowEnabled(Hwnd) == 0, "the window is disabled while its message box is up");
        // The check box checked and the third button pressed, as the user's clicks do.
        _ = SendMessageW(dialog, Comctl32.TDM_CLICK_VERIFICATION, 1, 0);
        _ = PostMessageW(dialog, Comctl32.TDM_CLICK_BUTTON, (nuint)WinAlert.ButtonId(buttons, 2), 0);
        var result = await Answer(asked);
        Check(result == new AlertResult(2, true), $"the message box answers the button pressed and the check box checked: {result}");
        Check(IsWindowEnabled(Hwnd) != 0, "the window takes input again once its message box was answered");

        Step("dialogs: a message box cancelled");
        asked = view.ShowAlertAsync(options with { SuppressionText = null });
        dialog = await DialogWindow(view);
        if (dialog == 0)
        {
            Fail("the second message box appeared");
            return;
        }
        // The title bar's close button, as Escape: the cancel button.
        _ = PostMessageW(dialog, WM_CLOSE, 0, 0);
        result = await Answer(asked);
        Check(result == new AlertResult(1, false), $"the message box closed answers its cancel button: {result}");
    }

    private async Task AppMessageBox(WinView view)
    {
        Step("dialogs: the app's message box");
        var wasActive = GetForegroundWindow() == Hwnd;
        var asked = _platform!.ShowAlertAsync(new AlertOptions { Title = "Cis test: the app's", Buttons = [new AlertButton("OK"), new AlertButton("Later")] });
        Check(IsWindowEnabled(Hwnd) == 0, "the app's windows are disabled while its message box is up");
        Check(Throws<InvalidOperationException>(() => view.TakeFocus()), "automation can't take the keyboard while the app's message box is up");
        Check(!view.IsDialogUp, "the app's message box is no window's dialog");
        var dialog = (nint)0;
        await Until(() => (dialog = AppDialogWindow()) != 0, s_dialogPatience);
        if (dialog == 0)
        {
            Fail("the app's message box appeared: no task dialog of the process's but its windows");
            return;
        }
        Check(GetWindow(dialog, GW_OWNER) == 0, "the app's message box is owned by no window");
        Check(Native.TitleOf(dialog) == WinPlatform.Identity.Name, $"the app's message box is captioned with the app's name ({WinPlatform.Identity.Name}): \"{Native.TitleOf(dialog)}\"");
        _ = PostMessageW(dialog, Comctl32.TDM_CLICK_BUTTON, (nuint)WinAlert.ButtonId([new AlertButton("OK"), new AlertButton("Later")], 1), 0);
        var result = await Answer(asked);
        Check(result == new AlertResult(1, false), $"the app's message box answers the button pressed: {result}");
        Check(IsWindowEnabled(Hwnd) != 0, "the app's windows take input again once its message box was answered");
        if (!wasActive)
        {
            NotChecked("the window active again once the app's message box was answered: it wasn't in front before");
        }
        else
        {
            await Until(() => GetForegroundWindow() == Hwnd);
            Check(GetForegroundWindow() == Hwnd, $"the window is active again once the app's message box was answered, not another app's: {Native.TitleOf(GetForegroundWindow())}");
        }
    }

    /// <summary>Another window, with a handler that records nothing, for a dialog the step closes with it.</summary>
    private WinView OpenOther(string title) =>
        (WinView)_platform!.CreateView(new ViewOptions { Title = title, Size = new Size(240, 160) }, new SecondWindow());

    /// <summary>The visible dialog window (<c>#32770</c>) owned by <paramref name="view"/>'s window, once it appeared; 0 if none did in time.</summary>
    private async Task<nint> DialogWindow(WinView view)
    {
        var found = (nint)0;
        await Until(() => (found = DialogOf(view)) != 0, s_dialogPatience);
        return found;
    }

    private static nint DialogOf(WinView view) =>
        view.Dialog is { ThreadId: not 0 and var thread }
            ? WinDialog.WindowsOf(thread, view.Handle).Find(w => Native.ClassOf(w) == "#32770" && IsWindowVisible(w) != 0)
            : 0;

    /// <summary>The app's message box's window, once it appeared: the visible dialog window of its thread.</summary>
    private nint AppDialogWindow() =>
        ((WinPlatform)_platform!).AlertDialog is { ThreadId: not 0 and var thread }
            ? WinDialog.WindowsOf(thread, 0).Find(w => Native.ClassOf(w) == "#32770" && IsWindowVisible(w) != 0)
            : 0;

    private static string DescribeDialogThread(WinView view) =>
        view.Dialog is not { } dialog ? "no dialog" :
        $"thread {dialog.ThreadId} {(dialog.IsRunning ? "running" : "ended")}, its windows {string.Join(", ", WinDialog.WindowsOf(dialog.ThreadId, 0).Select(w => $"{Native.ClassOf(w)} \"{Native.TitleOf(w)}\""))}";

    /// <summary>What <paramref name="task"/> answers once complete, or the default if it didn't in time.</summary>
    private async Task<T?> Answer<T>(Task<T> task, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        await Until(() => task.IsCompleted, s_dialogPatience, file, line);
        if (!task.IsCompleted)
        {
            Fail($"the dialog answered in time ({System.IO.Path.GetFileName(file)}:{line})");
            return default;
        }
        if (task.IsFaulted)
        {
            Fail($"the dialog answered without failing: {task.Exception!.InnerException}");
            return default;
        }
        return task.Result;
    }
}
