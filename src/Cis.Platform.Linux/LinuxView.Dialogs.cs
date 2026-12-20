using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The window's dialogs (files, printing) through the desktop portal, sharing, dragging out, and its idle inhibitor.</summary>
/// <remarks>
/// <para>
/// The file dialogs (<see cref="PortalFileChooser"/>) and the print dialog (<see cref="PortalPrint"/>) are the
/// desktop's, shown by the portal attached to the window: the window is exported (xdg-foreign,
/// <see cref="WindowExport"/>) and named as their parent, so the compositor keeps them above it and modal to it where
/// it does so. While one is up the window takes no input of its own (the seat drops the pointer's and new keys'), and
/// it reports no focus, which the dialog has, also over focus held for automation; its focus comes back with the
/// keyboard once the dialog is gone.
/// </para>
/// <para>
/// As the window closes with a dialog up, the dialog is closed (the portal's <c>Request.Close</c>) and the task
/// completes as for a closed view: no files, no destination or folder, a print cancelled. Each task completes in work
/// posted to the UI dispatcher, after the window takes input again.
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    // The dialog up: closing the window cancels it. Null when none is.
    private CancellationTokenSource? _dialog;
    private WindowExport? _export;
    private nint _idleInhibitor;

    /// <inheritdoc/>
    /// <remarks>A file dialog or the print dialog, until its answer is in.</remarks>
    public bool IsDialogUp => _dialog is not null;

    /// <inheritdoc/>
    /// <remarks>Where the desktop portal has a print dialog (<c>org.freedesktop.portal.Print</c>).</remarks>
    public bool SupportsPrinting => _platform.ServicesAsync is { IsCompletedSuccessfully: true, Result.Print: not null };

    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show((host, parent, closing) => PortalFileChooser.OpenFilesAsync(host, parent, options, closing));
    }

    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show((host, parent, closing) => PortalFileChooser.SaveFileAsync(host, parent, options, closing));
    }

    public Task<PickedFolder?> OpenFolderAsync(OpenFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Show((host, parent, closing) => PortalFileChooser.OpenFolderAsync(host, parent, options, closing));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The desktop's print dialog through the portal (<see cref="PortalPrint"/>), the job named for the request's title,
    /// the window's otherwise. The window closing before the user answered cancels the print; after, the job goes on.
    /// </remarks>
    public Task<PrintResult> PrintAsync(PrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        var title = request.Title is { Length: > 0 } named ? named : _title.Length > 0 ? _title : LinuxPlatform.Identity.Name;
        return Show((host, parent, closing) => PortalPrint.PrintAsync(host, parent, request, title, closing));
    }

    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        return Task.FromException<AlertResult>(new NotSupportedException("Linux desktops offer apps no message box to show (IPlatform.HasAlerts is false): Cis.UI draws the alert in the window."));
    }

    public Task<string?> ShareAsync(ShareContent content, Rect anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(_closed, this);
        // No sharing (SupportsSharing): as the contract says, nothing was chosen.
        return Task.FromResult<string?>(null);
    }

    public IDragSession StartDrag(DragStart drag) =>
        throw new InvalidOperationException("This platform can't drag out yet (SupportsDragOut).");

    /// <summary>
    /// The window as the portal names a dialog's parent (<c>wayland:HANDLE</c>), exported as first needed; empty while
    /// it isn't mapped or the compositor can't export it.
    /// </summary>
    internal async Task<string> ParentWindowAsync()
    {
        if (_closed || _toplevel == 0) return "";
        _export ??= WindowExport.Export(_wayland, _surface);
        return _export is { } export ? await export.ParentWindowAsync().ConfigureAwait(true) : "";
    }

    /// <summary>Shows a dialog of the window (see the remarks): <paramref name="show"/> asks, closed by its token as the window closes.</summary>
    private Task<T> Show<T>(Func<DesktopHost, string, CancellationToken, Task<T>> show)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Dispatcher.VerifyAccess();
        if (_dialog is not null) throw new InvalidOperationException("A dialog of this window (a file dialog or the print dialog) is up already.");
        var closing = new CancellationTokenSource();
        _dialog = closing;
        // The dialog has the keyboard and the pointer now, over what the window held.
        _heldFocus = false;
        _pointer.Cancel(LinuxClock.Now);
        UpdateFocus();
        return _platform.Dispatcher.Complete(Run());

        async Task<T> Run()
        {
            try
            {
                var parent = await ParentWindowAsync().ConfigureAwait(true);
                return await show(_platform.Desktop, parent, closing.Token).ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                throw new InvalidOperationException($"The desktop's dialog failed: {e.ErrorMessage ?? e.ErrorName}", e);
            }
            finally
            {
                if (_dialog == closing) _dialog = null;
                closing.Dispose();
                if (!_closed) UpdateFocus();
            }
        }
    }

    /// <summary>The window is closing: its dialog closes (its task completing as for a closed view), its export and idle inhibitor go.</summary>
    private void CloseDialogs()
    {
        _dialog?.Cancel();
        Unexport();
        UpdateIdleInhibitor();
    }

    /// <summary>The window's toplevel goes: a handle named it, and goes with it.</summary>
    private void Unexport()
    {
        _export?.Dispose();
        _export = null;
    }

    /// <summary>
    /// Puts an idle inhibitor on the window while the app keeps the screens awake (<see cref="LinuxPlatform.InhibitsIdle"/>),
    /// takes it off otherwise or as the window closes.
    /// </summary>
    internal void UpdateIdleInhibitor()
    {
        var wanted = !_closed && _platform.InhibitsIdle && _wayland.IdleInhibitManager != 0 && _surface != 0;
        if (wanted == (_idleInhibitor != 0)) return;
        if (wanted)
        {
            _idleInhibitor = ZwpIdleInhibitManagerV1.CreateInhibitor(_wayland.IdleInhibitManager, _surface);
        }
        else
        {
            ZwpIdleInhibitorV1.Destroy(_idleInhibitor);
            _idleInhibitor = 0;
        }
    }
}
