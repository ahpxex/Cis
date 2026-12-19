using System.Text;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// What the window says as it opens after a run that ended badly (<see cref="Application.CrashReports"/>): that the app
/// quit unexpectedly, with a way to see the report and copy it (for a bug report), or to dismiss it. Either way the
/// reports are handled then, and don't come again (nor as hot reload builds the window again); closing the window with
/// the question open leaves them for next time.
/// </summary>
public static class CrashReportDialogs
{
    /// <summary>The question's title.</summary>
    public const string Title = "Reminders quit unexpectedly last time";

    /// <summary>The report's dialog title.</summary>
    public const string ReportTitle = "Crash Report";

    /// <summary>
    /// Builds the dialogs in the window's content block, shown at once if there are reports among
    /// <paramref name="pending"/> (the app's <see cref="Application.CrashReports"/>), which are those it tells of; the
    /// message says the report stays on the computer by <paramref name="names"/>' name for it.
    /// </summary>
    public static void Build(IReadOnlyList<CrashReport> pending, SystemNames names)
    {
        // Those there as the window is built: read once, as a block reads.
        var reports = Reactive.Reactive.Untracked(pending.ToArray);
        if (reports.Length == 0) return;
        var window = UseWindow();
        var asking = new Signal<bool>(true);
        var showing = new Signal<bool>(false);
        var copy = new Signal<string>("Copy");
        var text = Text(reports);
        void Handled()
        {
            foreach (var report in reports) report.MarkHandled();
        }

        Dialog(asking, Title, message: Message(reports, names), confirm: "Show Report", onConfirm: () => showing.Value = true, cancel: "Dismiss", onCancel: Handled);
        Dialog(showing, ReportTitle, cancel: "Done", onCancel: Handled,
            message: "Nothing is sent: copy it to include in a bug report.",
            content: () => ScrollView(height: 280, content: () =>
            {
                // Focus starts in the report, with the caret at its start: it shows from the top.
                var box = TextBox(text, multiline: true, readOnly: true, accessibilityLabel: "Report");
                box.Selection = new TextRange(0, 0);
            }),
            buttons: () => Button(copy, onClick: () =>
            {
                if (window.Clipboard is not { } clipboard) return;
                clipboard.SetText(text);
                copy.Value = "Copied";
            }));
    }

    private static string Message(CrashReport[] reports, SystemNames names)
    {
        var newest = reports[^1];
        var what = newest.Kind == CrashReportKind.Failed
            ? $"It stopped on an error: {newest.Summary}"
            : "It was ended from outside (by the user, another app or the system), or crashed outside its own code.";
        var earlier = reports.Length switch
        {
            1 => "",
            2 => " It had quit unexpectedly once before too.",
            _ => $" It had quit unexpectedly {reports.Length - 1} times before too.",
        };
        return $"{what}{earlier} The report stays on this {names.Device}.";
    }

    /// <summary>The reports' text, the newest first.</summary>
    internal static string Text(IReadOnlyList<CrashReport> reports)
    {
        var text = new StringBuilder();
        for (var i = reports.Count - 1; i >= 0; i--)
        {
            if (text.Length > 0) text.Append("\n\n");
            text.Append(reports[i].Text.TrimEnd());
        }
        return text.ToString();
    }
}
