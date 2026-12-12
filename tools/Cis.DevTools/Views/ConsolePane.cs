using System.Globalization;
using System.Text;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// What the app wrote to its console: a line a row, the newest at the bottom, followed as lines come while the list is
/// at the bottom; what went to standard error tinted and marked. Lines can be filtered by words and to standard error
/// only; the line clicked shows in full under the list, to read or copy.
/// </summary>
public static class ConsolePane
{
    /// <summary>Copy and clear: on the lower pane's strip while the console shows.</summary>
    public static void Actions(Inspector inspector, ViewState view)
    {
        var window = UseWindow();
        Button("Copy Lines", style: ButtonStyle.Borderless, enabled: Bind(() => view.ShownConsoleCount > 0),
            onClick: () => window.Clipboard?.SetText(Text(view.PeekShownConsole())));
        Button("Clear", style: ButtonStyle.Borderless, onClick: () =>
        {
            inspector.Console.Clear();
            view.ConsoleLine.Value = null;
        });
    }

    public static void Build(Inspector inspector, ViewState view)
    {
        var log = inspector.Console;
        Show(() => !inspector.AppReportsProcess.Value,
            then: () => Message("This app's Cis is older than DevTools and doesn't send its console output: rebuild it to see it here."),
            otherwise: () => Grid(rows: [Auto, Fill()], content: () =>
            {
                // Wraps in a narrow pane: the filter, the switch and the count each keep their words whole.
                StackPanel(row: 0, content: () =>
                {
                    Flex(alignItems: Alignment.Center, spacing: 10, lineSpacing: 4, wrap: true, padding: new Thickness(8, 5, 10, 5), content: () =>
                    {
                        PaneHeader.SearchField(view.ConsoleFilter, "Filter", "Filter the console", () => true, width: 220);
                        CheckBox(view.ConsoleErrorsOnly, text: "Standard error only", shrink: 0);
                        Spacer();
                        Label(() => Summary(log, view.ShownConsoleCount), fontSize: Palette.SmallSize, maxLines: 1,
                            foreground: Themed(t => t.SecondaryForeground));
                    });
                    PaneHeader.Rule();
                });
                Box(row: 1, content: () =>
                    Show(() => log.Count > 0,
                        then: () => Lines(log, view),
                        otherwise: () => Message(
                            "Nothing yet: what the app writes with Console.Write and Console.Error shows here, starting with what it wrote before DevTools connected.")));
            }));
    }

    private static string Summary(ConsoleLog log, int shown)
    {
        var count = log.Count;
        var lines = count == 1 ? "1 line" : $"{count} lines";
        var errors = log.Errors == 0 ? "" : $", {log.Errors} to standard error";
        return shown == count ? lines + errors : $"{shown} of {lines}{errors}";
    }

    private static void Message(string text) => PaneHeader.EmptyMessage(text);

    private static void Lines(ConsoleLog log, ViewState view)
    {
        var window = UseWindow();
        var filtered = view.FilteredConsole;
        Grid(rows: [Fill(), Auto], content: () =>
        {
            // Every line, followed change by change as lines come and the oldest go; or the lines matching the filter,
            // worked out afresh as they change.
            Box(row: 0, content: () => Show(() => filtered.Value is null,
                then: () => VirtualList(log.Lines, template: line => Row(view, line), followEnd: true, accessibilityLabel: "Console"),
                otherwise: () => Show(() => filtered.Value?.Count > 0,
                    then: () => VirtualList(Bind(() => filtered.Value?.Count ?? 0), template: index =>
                        Row(view, Bind(() => filtered.Value is { } lines && index.Value < lines.Count ? lines[index.Value] : null)),
                        followEnd: true, accessibilityLabel: "Console"),
                    otherwise: () => Message("No line matches the filter."))));
            // The line clicked, in full: the list cuts each to one row. A line parts it from the list.
            StackPanel(row: 1, background: Themed(Palette.Bar), visible: Bind(() => view.ConsoleLine.Value is not null), content: () =>
            {
                PaneHeader.Rule();
                Grid(columns: [Fill(), Auto], columnSpacing: 8, padding: new Thickness(10, 6), content: () =>
                {
                    Label(() => view.ConsoleLine.Value is { } line ? $"{Time(line)}  {line.Text}" : "", font: Palette.Code,
                        fontSize: Palette.SmallSize, wrapping: TextWrapping.Wrap, maxLines: 8, column: 0,
                        foreground: Themed(t => t.Foreground));
                    Flex(spacing: 4, column: 1, alignItems: Alignment.Start, content: () =>
                    {
                        Button("Copy Line", style: ButtonStyle.Borderless, onClick: () =>
                        {
                            if (view.ConsoleLine.Peek() is { } line) window.Clipboard?.SetText(line.Text);
                        });
                        Button("Close", style: ButtonStyle.Borderless, onClick: () => view.ConsoleLine.Value = null);
                    });
                });
            });
        });
    }

    private static void Row(ViewState view, IReadOnlySignal<ConsoleEntry?> entry)
    {
        Grid(columns: [GridLength.Pixels(86), GridLength.Pixels(28), Fill()], columnSpacing: 6, padding: new Thickness(10, 2),
            background: Themed(t => entry.Value switch
            {
                { } line when ReferenceEquals(line, view.ConsoleLine.Value) => Palette.Selection(t),
                { Kind: ConsoleKind.Error } => Palette.ErrorRow(t),
                _ => Colors.Transparent,
            }),
            onPointerDown: _ =>
            {
                if (entry.Peek() is { } line) view.ConsoleLine.Value = line;
            },
            content: () =>
            {
                Label(() => entry.Value is { } line ? Time(line) : "", font: Palette.Code, fontSize: Palette.SmallSize,
                    foreground: Themed(t => t.SecondaryForeground), maxLines: 1, column: 0);
                // Standard error is often a log, not a failure: marked, not alarming.
                Label(() => entry.Value?.Kind == ConsoleKind.Error ? "err" : "", font: Palette.Code, fontSize: 10, maxLines: 1,
                    column: 1, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Center, padding: new Thickness(4, 0), cornerRadius: 3,
                    background: Themed(t => entry.Value?.Kind == ConsoleKind.Error ? Palette.ErrorText(t).WithAlpha(0.14f) : Colors.Transparent),
                    foreground: Themed(Palette.ErrorText), accessibilityLabel: Bind(() => entry.Value?.Kind == ConsoleKind.Error ? "standard error" : ""));
                Label(() => entry.Value?.Text ?? "", font: Palette.Code, fontSize: Palette.SmallSize, maxLines: 1, column: 2,
                    foreground: Themed(t => entry.Value?.Kind == ConsoleKind.Note ? t.SecondaryForeground : t.Foreground));
            });
    }

    private static string Time(ConsoleEntry line) => line.Time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>The lines as text, for the clipboard: each with its time, and a "!" for standard error.</summary>
    public static string Text(IReadOnlyList<ConsoleEntry> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(Time(line)).Append(line.Kind == ConsoleKind.Error ? " ! " : "   ").AppendLine(line.Text);
        return text.ToString();
    }
}
