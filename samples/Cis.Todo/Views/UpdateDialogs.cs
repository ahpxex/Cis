using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using Cis.Updates;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// What Check for Updates… shows in the window, one dialog for where the app's updates stand
/// (<see cref="Application.Updates"/>): checking; up to date; a newer version, with what's new, to download (or why this
/// copy can't install it); downloading, with how far it has come; ready, to restart into now or to install on quitting;
/// or what went wrong. They show while <c>shown</c> is set (the command sets it), each answer moving on or putting it
/// back; a check or download carries on behind a dialog put away, and the next Check for Updates… shows where it got.
/// </summary>
public static class UpdateDialogs
{
    public const string CheckingTitle = "Checking for Updates…";
    public const string UpToDateTitle = "You're Up to Date";
    public const string AvailableTitle = "A New Version of Reminders Is Available";
    public const string DownloadingTitle = "Downloading Update…";
    public const string ReadyTitle = "Ready to Install";
    public const string FailedTitle = "Couldn't Update Reminders";

    /// <summary>Builds the dialogs in the window's content block, naming the system as <paramref name="names"/> does.</summary>
    public static void Build(UpdateCenter updates, Signal<bool> shown, SystemNames names)
    {
        var window = UseWindow();
        var checking = new Signal<bool>(false);
        var upToDate = new Signal<bool>(false);
        var available = new Signal<bool>(false);
        var downloading = new Signal<bool>(false);
        var ready = new Signal<bool>(false);
        var failed = new Signal<bool>(false);
        void Hide() => shown.Value = false;

        // The dialog for where it stands, while shown; a change of where it stands puts the last one away.
        _ = new Effect(() =>
        {
            var show = shown.Value;
            var status = updates.Status;
            Reactive.Reactive.Untracked(() =>
            {
                checking.Value = show && status == UpdateStatus.Checking;
                upToDate.Value = show && status == UpdateStatus.UpToDate;
                available.Value = show && status == UpdateStatus.Available;
                downloading.Value = show && status == UpdateStatus.Downloading;
                ready.Value = show && status == UpdateStatus.ReadyToInstall;
                failed.Value = show && status == UpdateStatus.Failed;
            });
        });

        var current = updates.Options.CurrentVersion.Text;
        Dialog(checking, CheckingTitle, content: () => ProgressBar(indeterminate: true, accessibilityLabel: "Checking"),
            cancel: "Hide", onCancel: Hide);
        Dialog(upToDate, UpToDateTitle, cancel: "OK", onCancel: Hide, message: Bind(() => updates.SystemNeeded is { } system
            ? $"Reminders {current} is the newest version for this {names.Device}. A newer one needs {names.System} {system} or later."
            : $"Reminders {current} is the newest version."));
        Dialog(available, AvailableTitle,
            message: Bind(() => updates.Update is not { } update ? ""
                : updates.Refusal is { } refusal ? $"Reminders {update.Version} is out; you have {current}. {refusal}"
                : $"Reminders {update.Version} is out; you have {current}. Would you like to download it now?"),
            content: () => ScrollView(height: 140, accessibilityLabel: "What's New", content: () =>
                Label(Bind(() => updates.Update?.Release.Notes is { Length: > 0 } notes ? notes : "No notes came with this version."),
                    wrapping: TextWrapping.Wrap)),
            confirm: "Download", confirmEnabled: Bind(() => updates.Update is not null && updates.CanInstall),
            onConfirm: () => window.Dispatcher.Observe(updates.DownloadAsync()),
            cancel: "Not Now", onCancel: Hide);
        Dialog(downloading, DownloadingTitle,
            content: () =>
            {
                ProgressBar(value: Bind(() => updates.Progress?.Fraction ?? 0), accessibilityLabel: "Downloaded");
                Label(Bind(() => updates.Progress is { } progress ? Megabytes(progress) : ""), style: LabelStyle.Secondary);
            },
            cancel: "Cancel", onCancel: () =>
            {
                updates.CancelDownload();
                Hide();
            });
        Dialog(ready, ReadyTitle,
            message: Bind(() => $"Reminders {updates.Update?.Version} is downloaded. Restart now to use it, or it is installed when you quit Reminders."),
            confirm: "Restart to Install", onConfirm: () =>
            {
                Hide();
                // A window that won't close (none of Reminders' do) leaves the update to install on quitting.
                _ = updates.RestartToInstall();
            },
            cancel: "Later", onCancel: Hide);
        Dialog(failed, FailedTitle, message: Bind(() => updates.Error ?? ""), cancel: "OK", onCancel: Hide);
    }

    private static string Megabytes(UpdateProgress progress) =>
        string.Format(CultureInfo.CurrentCulture, "{0:0.0} of {1:0.0} MB", progress.Received / 1e6, progress.Total / 1e6);
}
