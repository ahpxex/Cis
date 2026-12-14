using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The system's message box (<see cref="IPlatformView.ShowAlertAsync"/>, <see cref="IPlatform.ShowAlertAsync"/>): an
/// <c>NSAlert</c>, as a sheet on a view's window, or run modally for the app.
/// </summary>
/// <remarks>
/// As a sheet it is <see cref="MacFilePanel"/>'s twin: AppKit calls the completion handler (an
/// <see cref="EscapingBlock"/> whose context is this object) once the sheet ended, answered or ended by
/// <see cref="Abandon"/> as the window closes; the answer is read there, the suppression check box's state with it, and
/// the task completes in posted work. The app's alert is run with <c>runModal</c> from posted work, AppKit's modal loop
/// running the dispatcher's work meanwhile (its source is in the common modes).
/// </remarks>
internal sealed unsafe class MacAlert
{
    // NSAlert.h, NSApplication.h.
    private const nint FirstButtonReturn = 1000;
    private const nint ResponseAbort = -1001;
    private const nint StateOn = 1;

    private readonly MacPlatform _platform;
    private readonly TaskCompletionSource<AlertResult> _result = new();
    private readonly int _buttons;
    private nint _alert;
    private bool _ended;

    private MacAlert(MacPlatform platform, nint alert, int buttons)
    {
        _platform = platform;
        _alert = alert;
        _buttons = buttons;
    }

    /// <summary>Whether the sheet is still up.</summary>
    public bool IsOpen => !_ended;

    public Task<AlertResult> Result => _result.Task;

    /// <summary>An alert as <paramref name="options"/> say, shown as a sheet on <paramref name="window"/>.</summary>
    public static MacAlert ShowSheet(MacPlatform platform, nint window, AlertOptions options)
    {
        using var pool = AutoreleasePool.Push();
        var sheet = new MacAlert(platform, Build(options), options.Buttons.Count);
        var completion = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Completed, sheet);
        try
        {
            // AppKit copies the handler to keep it.
            Msg.SendVoid(sheet._alert, Sel.Get("beginSheetModalForWindow:completionHandler:"), window, completion);
        }
        finally
        {
            EscapingBlock.Release(completion);
        }
        return sheet;
    }

    /// <summary>
    /// The app's alert: run modally from work posted to the dispatcher, so that the caller returns first; the task
    /// completes in work posted after AppKit's modal loop returned.
    /// </summary>
    /// <param name="ended">Runs once the alert is gone, before the task completes.</param>
    public static Task<AlertResult> RunModal(MacPlatform platform, AlertOptions options, Action ended)
    {
        var result = new TaskCompletionSource<AlertResult>();
        platform.Dispatcher.Post(() =>
        {
            using var pool = AutoreleasePool.Push();
            var alert = Build(options);
            try
            {
                var answer = Answer(alert, Msg.Send(alert, Sel.Get("runModal")), options.Buttons.Count);
                platform.Dispatcher.Post(() => result.SetResult(answer));
            }
            finally
            {
                ObjCRuntime.objc_release(alert);
                ended();
            }
        });
        return result.Task;
    }

    /// <summary>The window is closing with the sheet up: ends it unanswered; the task completes with no button.</summary>
    public void Abandon(nint window)
    {
        if (_ended) return;
        Msg.SendVoid(window, Sel.Get("endSheet:returnCode:"), Msg.Send(_alert, Sel.Get("window")), ResponseAbort);
        End(new AlertResult(-1, false));
    }

    /// <summary>An <c>NSAlert</c> (+1 reference) as <paramref name="options"/> say.</summary>
    private static nint Build(AlertOptions options)
    {
        var alert = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSAlert"), Sel.Get("alloc")), Sel.Get("init"));
        Msg.SendVoid(alert, Sel.Get("setMessageText:"), NSString.Create(options.Title));
        if (!string.IsNullOrEmpty(options.Message)) Msg.SendVoid(alert, Sel.Get("setInformativeText:"), NSString.Create(options.Message));
        // NSAlertStyle: warning 0, informational 1, critical 2.
        Msg.SendVoid(alert, Sel.Get("setAlertStyle:"), options.Style switch
        {
            AlertStyle.Warning => 0,
            AlertStyle.Critical => 2,
            _ => (nint)1,
        });
        for (var i = 0; i < options.Buttons.Count; i++)
        {
            var spec = options.Buttons[i];
            var button = Msg.Send(alert, Sel.Get("addButtonWithTitle:"), NSString.Create(spec.Text));
            // AppKit gives the first button Return and one titled Cancel Escape: what the options say decides instead.
            if (spec.IsCancel) Msg.SendVoid(button, Sel.Get("setKeyEquivalent:"), NSString.Create("\u001b"));
            else if (i > 0 || spec.IsDestructive) Msg.SendVoid(button, Sel.Get("setKeyEquivalent:"), NSString.Create(""));
            if (spec.IsDestructive) Msg.SendVoid(button, Sel.Get("setHasDestructiveAction:"), true);
        }
        if (options.SuppressionText is { } suppression)
        {
            Msg.SendVoid(alert, Sel.Get("setShowsSuppressionButton:"), true);
            Msg.SendVoid(Msg.Send(alert, Sel.Get("suppressionButton")), Sel.Get("setTitle:"), NSString.Create(suppression));
        }
        return alert;
    }

    /// <summary>The answer <paramref name="response"/> stands for, the check box read from <paramref name="alert"/>.</summary>
    private static AlertResult Answer(nint alert, nint response, int buttons)
    {
        var button = (int)(response - FirstButtonReturn);
        var suppressed = Msg.SendBool(alert, Sel.Get("showsSuppressionButton")) &&
            Msg.Send(Msg.Send(alert, Sel.Get("suppressionButton")), Sel.Get("state")) == StateOn;
        return button >= 0 && button < buttons ? new AlertResult(button, suppressed) : new AlertResult(-1, false);
    }

    private void End(AlertResult answer)
    {
        if (_ended) return;
        _ended = true;
        _platform.Dispatcher.Post(() => _result.SetResult(answer));
    }

    private void OnCompleted(nint response)
    {
        if (_alert == 0) return;
        try
        {
            End(Answer(_alert, response, _buttons));
        }
        finally
        {
            // AppKit still uses the alert until this returns.
            _platform.ReleaseLater(_alert);
            _alert = 0;
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void Completed(nint block, nint response)
    {
        try
        {
            ((MacAlert)EscapingBlock.GetTarget(block)).OnCompleted(response);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
