namespace Cis.Platform.Linux;

/// <summary>The window's dialogs, sharing, dragging out and printing.</summary>
/// <remarks>
/// The file dialogs and alerts come through the desktop portal (roadmap 2.3 item 10), which isn't spoken yet: until
/// then they fail with <see cref="NotSupportedException"/> rather than answer as if the user cancelled.
/// </remarks>
internal sealed partial class LinuxView
{
    public Task<IReadOnlyList<PickedFile>> OpenFilesAsync(OpenFileOptions options) => NotYet<IReadOnlyList<PickedFile>>("open file dialog");

    public Task<SaveDestination?> SaveFileAsync(SaveFileOptions options) => NotYet<SaveDestination?>("save file dialog");

    public Task<PickedFolder?> OpenFolderAsync(OpenFolderOptions options) => NotYet<PickedFolder?>("folder dialog");

    public Task<AlertResult> ShowAlertAsync(AlertOptions options) => NotYet<AlertResult>("alert");

    public Task<string?> ShareAsync(ShareContent content, Rect anchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(_closed, this);
        // No sharing (SupportsSharing): as the contract says, nothing was chosen.
        return Task.FromResult<string?>(null);
    }

    public IDragSession StartDrag(DragStart drag) =>
        throw new InvalidOperationException("This platform can't drag out yet (SupportsDragOut).");

    public Task<PrintResult> PrintAsync(PrintRequest request) =>
        throw new InvalidOperationException("This platform can't print (SupportsPrinting).");

    private Task<T> NotYet<T>(string what)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return Task.FromException<T>(new NotSupportedException($"The {what} isn't there yet on Linux: it comes through the desktop portal (roadmap 2.3 item 10)."));
    }
}
