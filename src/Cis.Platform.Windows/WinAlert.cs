using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Comctl32;

namespace Cis.Platform.Windows;

/// <summary>
/// The system's message box (<see cref="IPlatformView.ShowAlertAsync"/>, <see cref="IPlatform.ShowAlertAsync"/>): a task
/// dialog, with buttons in the app's words and the suppression check box as its verification check box, shown on a
/// <see cref="WinDialog"/>'s thread.
/// </summary>
/// <remarks>
/// <para>
/// The buttons are the app's, in its order; the cancel button (<see cref="AlertButton.IsCancel"/>) is the dialog's
/// <c>IDCANCEL</c>, so Escape and the title bar's close button press it, as they do nothing in one without (the close
/// button is greyed out). Return presses the default button (<see cref="DefaultButton"/>): the first, unless it destroys
/// something.
/// </para>
/// <para>
/// Given up as it appears, the dialog presses a button itself as it is created (<c>TDN_CREATED</c>), the user seeing it
/// for no more than a frame; up already, it is sent the press of one (<see cref="WinDialog.Abandon"/> posts
/// <c>TDM_CLICK_BUTTON</c>). Either way the answer is the one for a closed view.
/// </para>
/// </remarks>
internal static unsafe class WinAlert
{
    /// <summary>The id of the button at index 0 that isn't the cancel button; those after it count on from it.</summary>
    private const int FirstButtonId = 100;

    /// <summary>The id the dialog answers for the button at <paramref name="index"/>.</summary>
    internal static int ButtonId(IReadOnlyList<AlertButton> buttons, int index) => buttons[index].IsCancel ? IDCANCEL : FirstButtonId + index;

    /// <summary>The index of the button the dialog answered with <paramref name="id"/>; -1 for none of them (cancelled without a cancel button, as the system's shutting down does).</summary>
    internal static int ButtonIndex(IReadOnlyList<AlertButton> buttons, int id)
    {
        for (var i = 0; i < buttons.Count; i++)
        {
            if (ButtonId(buttons, i) == id) return i;
        }
        return -1;
    }

    /// <summary>
    /// The index of the button Return presses: the first, unless it destroys something; then the cancel button, else the
    /// first that destroys nothing. Only where every button destroys something and none cancels is it the first after
    /// all: a task dialog always has a button with the keyboard.
    /// </summary>
    internal static int DefaultButton(IReadOnlyList<AlertButton> buttons)
    {
        if (!buttons[0].IsDestructive) return 0;
        for (var i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].IsCancel) return i;
        }
        for (var i = 0; i < buttons.Count; i++)
        {
            if (!buttons[i].IsDestructive) return i;
        }
        return 0;
    }

    /// <summary>
    /// Shows <paramref name="options"/> on the dialog's thread, captioned <paramref name="caption"/>, owned by the dialog's
    /// owner (none for the app's), until the user answers. With no dialog, on the calling thread, owned by no window: a
    /// run with no platform running (the uninstall's, <see cref="WinUninstall"/>), whose thread activates the common
    /// controls' context itself.
    /// </summary>
    /// <exception cref="InvalidOperationException">The common controls loaded have no task dialog (version 6 isn't asked for).</exception>
    /// <param name="closing">Runs on the dialog's thread as a button is pressed, before the dialog's window goes.</param>
    public static AlertResult Show(WinDialog? dialog, AlertOptions options, string caption, Action? closing = null)
    {
        var show = TaskDialogIndirect();
        if (show is null) throw new InvalidOperationException("The common controls loaded are older than version 6, which has the task dialog: the app's manifest asks for none.");
        var buttons = options.Buttons;
        var strings = new List<nint>(buttons.Count + 4);
        var state = GCHandle.Alloc(new Shown(dialog, ButtonId(buttons, 0), closing));
        try
        {
            var specs = stackalloc TASKDIALOG_BUTTON[buttons.Count];
            for (var i = 0; i < buttons.Count; i++)
            {
                specs[i] = new TASKDIALOG_BUTTON { nButtonID = ButtonId(buttons, i), pszButtonText = String(strings, buttons[i].Text) };
            }
            var config = new TASKDIALOGCONFIG
            {
                cbSize = (uint)sizeof(TASKDIALOGCONFIG),
                hwndParent = dialog?.Owner ?? 0,
                dwFlags = (dialog is { Owner: not 0 } ? TDF_POSITION_RELATIVE_TO_WINDOW : 0) | (buttons.Any(b => b.IsCancel) ? TDF_ALLOW_DIALOG_CANCELLATION : 0),
                pszWindowTitle = String(strings, caption),
                pszMainIcon = options.Style switch
                {
                    AlertStyle.Warning => TD_WARNING_ICON,
                    AlertStyle.Critical => TD_ERROR_ICON,
                    _ => TD_INFORMATION_ICON,
                },
                pszMainInstruction = String(strings, options.Title),
                pszContent = options.Message is { Length: > 0 } message ? String(strings, message) : null,
                cButtons = (uint)buttons.Count,
                pButtons = specs,
                nDefaultButton = ButtonId(buttons, DefaultButton(buttons)),
                pszVerificationText = options.SuppressionText is { Length: > 0 } suppression ? String(strings, suppression) : null,
                pfCallback = &Callback,
                lpCallbackData = GCHandle.ToIntPtr(state),
            };
            int pressed, radio, verified;
            var hr = show(&config, &pressed, &radio, &verified);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return new AlertResult(ButtonIndex(buttons, pressed), verified != 0);
        }
        finally
        {
            state.Free();
            foreach (var chars in strings) Marshal.FreeHGlobal(chars);
        }
    }

    private static char* String(List<nint> strings, string text)
    {
        var chars = Marshal.StringToHGlobalUni(text);
        strings.Add(chars);
        return (char*)chars;
    }

    /// <summary>What the dialog's callback needs: the dialog it is, the button that gives it up, and what runs as it closes.</summary>
    private sealed record Shown(WinDialog? Dialog, int CloseButton, Action? Closing);

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int Callback(nint window, uint notification, nuint wParam, nint lParam, nint data)
    {
        try
        {
            var shown = (Shown)GCHandle.FromIntPtr(data).Target!;
            if (notification == TDN_CREATED)
            {
                shown.Dialog?.Appeared(window);
                if (shown.Dialog is { Abandoned: true }) _ = User32.PostMessageW(window, TDM_CLICK_BUTTON, (nuint)shown.CloseButton, 0);
            }
            // Pressed, by the user or for them: the dialog closes after this returns.
            else if (notification == TDN_BUTTON_CLICKED)
            {
                shown.Closing?.Invoke();
            }
        }
        catch (Exception ex)
        {
            WinPlatform.ReportFailure(ex);
        }
        return Ole32.NOERROR;
    }
}
