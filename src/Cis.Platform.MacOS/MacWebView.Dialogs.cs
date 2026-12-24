namespace Cis.Platform.MacOS;

// What a page asks the user (WKUIDelegate); apart from the rest because an async method can't be in unsafe code.
internal sealed partial class MacWebView
{
    /// <summary>
    /// The page's <c>alert</c> and <c>confirm</c>: the system's alert on the window it shows in, saying whose words they
    /// are. Answered as cancelled where it doesn't show, or the window has another dialog up.
    /// </summary>
    internal async Task<bool> AskAsync(string message, bool canCancel)
    {
        if (!_shown || _view is not { IsClosed: false, IsDialogUp: false } view) return false;
        var says = _document?.IdnHost is { Length: > 0 } host ? host : _told.Title.Trim() is { Length: > 0 } title ? title : MacPlatform.ApplicationName();
        var answer = await view.ShowAlertAsync(new AlertOptions
        {
            Title = says,
            Message = message.Length > 2000 ? message[..2000] + "…" : message,
            Buttons = canCancel ? [new AlertButton("OK"), new AlertButton("Cancel") { IsCancel = true }] : [new AlertButton("OK")],
        });
        return answer.Button == 0;
    }

    /// <summary>The page's file field: the files the user picks, the only ones a page ever reads; none where it doesn't show.</summary>
    internal async Task<IReadOnlyList<PickedFile>> PickFilesAsync(bool multiple) =>
        _shown && _view is { IsClosed: false, IsDialogUp: false } view ? await view.OpenFilesAsync(new OpenFileOptions { AllowMultiple = multiple }) : [];
}
