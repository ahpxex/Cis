using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>The view's dialogs: the system's file dialogs and message box, owned by its window (<see cref="WinDialog"/>).</summary>
/// <remarks>
/// <para>
/// Each is shown on a thread of its own, owned by the window, which the system disables while it is up: the window
/// takes no input, the app's other windows still do, and nothing waits in a nested loop on the UI thread. The
/// dialog has the keyboard meanwhile (the window loses it as it would to any window, keyboard held for automation
/// with it), and Windows gives it back to the window as the dialog closes, if it was the active one.
/// </para>
/// <para>
/// As the window closes with a dialog up, the dialog is given up (<see cref="WinDialog.Abandon"/>) and the task
/// completes as for a closed view: no files, no destination or folder, button -1.
/// </para>
/// <para>
/// There is no color or font panel (<see cref="IPlatform.ColorPanel"/>, <see cref="IPlatform.FontPanel"/>): Windows'
/// are dialogs that answer once, as they close, not panels that tell each pick as the user makes it.
/// </para>
/// </remarks>
internal sealed partial class WinView
{
    // The dialog up, owned by the window, until its answer is posted back; read from the app's message box's thread too.
    private volatile WinDialog? _dialog;

    // The window's share sheet, made as the app first shares from it.
    private WinShareSheet? _shareSheet;

    /// <summary>The window's share sheet, for the window tests; null until the app shares from the window.</summary>
    internal WinShareSheet? ShareSheet => _shareSheet;

    /// <inheritdoc/>
    /// <remarks>A file dialog or a message box owned by the window, until its answer is in.</remarks>
    public bool IsDialogUp => _dialog is not null;

    /// <summary>The dialog up, for the window tests; null when none is.</summary>
    internal WinDialog? Dialog => _dialog;

    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show<OpenFileOptions, IReadOnlyList<PickedFile>>("Open dialog", WinFileDialog.Open, options, []);
    }

    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show("Save dialog", WinFileDialog.Save, options, null);
    }

    public Task<PickedFolder?> OpenFolderAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show("Folder dialog", WinFileDialog.Folder, options, null);
    }

    /// <inheritdoc/>
    /// <remarks>A task dialog owned by the window (<see cref="WinAlert"/>), captioned with the window's title.</remarks>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var caption = _title.Length > 0 ? _title : WinPlatform.Identity.Name;
        return Show("Message box", (dialog, alert) => WinAlert.Show(dialog, alert, caption), options, new AlertResult(-1, false),
            Comctl32.TDM_CLICK_BUTTON, (nuint)WinAlert.ButtonId(options.Buttons, 0));
    }

    /// <summary>Shows a file dialog (closed by <c>WM_CLOSE</c>, as its cancel button does).</summary>
    private Task<T> Show<TOptions, T>(string name, Func<WinDialog, TOptions, T> show, TOptions options, T whenAbandoned) =>
        Show(name, show, options, whenAbandoned, User32.WM_CLOSE, 0);

    private Task<T> Show<TOptions, T>(string name, Func<WinDialog, TOptions, T> show, TOptions options, T whenAbandoned, uint closeMessage, nuint closeWParam)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (_dialog is not null) throw new InvalidOperationException("A dialog of this window (a file dialog or a message box) is up already.");
        WinDialog? started = null;
        (started, var answer) = WinDialog.Start(_platform, Handle, $"Cis {name.ToLowerInvariant()}", closeMessage, closeWParam,
            dialog => show(dialog, options), whenAbandoned, () =>
            {
                if (_dialog != started) return;
                _dialog = null;
                // The dialog gave the window its input back as it closed; not while the app's message box is up.
                UpdateEnabled();
            });
        _dialog = started;
        GiveKeyboardToDialog();
        return answer;
    }

    /// <summary>The dialog has the keyboard now, also over focus the view held for automation.</summary>
    private void GiveKeyboardToDialog()
    {
        if (!_heldFocus) return;
        _heldFocus = false;
        UpdateFocus();
    }

    /// <summary>Gives the dialog up as the window closes: its task completes as for a closed view.</summary>
    private void AbandonDialog()
    {
        _dialog?.Abandon();
        _dialog = null;
    }

    private void ThrowIfDialogUp()
    {
        if (_dialog is not null) throw new InvalidOperationException("A dialog of this window (a file dialog or a message box) is up: it has the keyboard and the mouse.");
        if (_platform.IsAlertUp) throw new InvalidOperationException("The app's message box is up: it has the keyboard and the mouse, the app's windows take no input.");
    }

    /// <summary>Whether a dialog of the window's own is up, asked from any thread (the app's message box's, as it closes).</summary>
    internal bool HasOwnDialog => _dialog is not null;

    /// <summary>
    /// Lets the window take input or not, as one rule has it whichever dialog changed: it takes none while a dialog of
    /// its own or the app's message box is up (<see cref="WinPlatform.ShowAlertAsync"/>). A dialog of its own disables
    /// it as it opens and enables it as it closes, by the system; this undoes that enabling under the app's message box,
    /// and the app's message box enabling it under a dialog of its own.
    /// </summary>
    internal void UpdateEnabled()
    {
        if (_closed) return;
        var enabled = _dialog is null && !_platform.IsAlertUp;
        _ = User32.EnableWindow(Handle, enabled ? 1 : 0);
        if (!enabled) GiveKeyboardToDialog();
    }
}
