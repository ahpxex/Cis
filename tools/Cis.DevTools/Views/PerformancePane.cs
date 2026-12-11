using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The app's process over the last two minutes, a card for each measure: CPU, memory, allocation and collections, how
/// long work posted to the UI thread waits, the inspected window's frames a second and GPU memory, and threads. Each
/// card has the latest value in large, a line of what goes with it, and a chart of the samples, the newest at the right.
/// </summary>
public static class PerformancePane
{
    /// <summary>The span of the charts, in samples (seconds).</summary>
    public const int Span = 120;

    /// <summary>A UI thread wait longer than this (in milliseconds) is shown in red: the app is slow to answer input.</summary>
    public const double SlowWait = 100;

    public static void Actions(Inspector inspector) =>
        Button("Clear", style: ButtonStyle.Borderless, onClick: () => inspector.Process.Clear());

    public static void Build(Inspector inspector)
    {
        var history = inspector.Process;
        Show(() => !inspector.AppReportsProcess.Value,
            then: () => Message("This app's Cis is older than DevTools and doesn't report its process: rebuild it to see it here."),
            otherwise: () =>
                Show(() => history.Count > 0,
                    then: () => Cards(inspector),
                    otherwise: () => Message("Waiting for the app's first sample: it sends one a second while DevTools is connected.")));
    }

    // Scrolls in a pane too short for it.
    private static void Message(string text) =>
        ScrollView(content: () => Label(text, wrapping: TextWrapping.Wrap, foreground: Themed(t => t.SecondaryForeground), margin: 16));

    private static void Cards(Inspector inspector)
    {
        var history = inspector.Process;
        // Tiles of one width, as many to a row as fit: the cards line up whatever their words.
        VirtualList(6, itemWidth: 230, rowHeight: 142, columnSpacing: 10, padding: new Thickness(10, 10, 10, 0), accessibilityLabel: "Performance",
            template: index => Box(content: () => Switch(() => index.Value, i =>
            {
                switch (i)
                {
                    case 0:
                        Card("CPU", Palette.CpuSeries,
                            value: () => history.Latest is { } s ? $"{Number(s.Cpu)} %" : "",
                            note: () => history.Latest is { } s ? $"of one core · {s.Cores} cores" : "",
                            series: [s => s.Cpu], least: 100, inspector);
                        break;
                    case 1:
                        Card("Memory", Palette.MemorySeries,
                            value: () => history.Latest is { } s ? Bytes(s.Resident) : "",
                            note: () => history.Latest is { } s ? $"resident · managed heap {Bytes(s.Heap)}" : "",
                            series: [s => s.Resident, s => s.Heap], least: 0, inspector, second: Palette.HeapSeries);
                        break;
                    case 2:
                        Card("Allocation", Palette.AllocationSeries,
                            value: () => history.Latest is { } s ? $"{Bytes((long)s.AllocationRate)}/s" : "",
                            note: () => Collections(history),
                            series: [s => s.AllocationRate], least: 1024, inspector);
                        break;
                    case 3:
                        Card("UI Thread", Palette.WaitSeries,
                            value: () => history.Latest is { } s ? $"{Number(s.UiWait)} ms" : "",
                            note: () => history.Latest is { UiWait: >= SlowWait } ? "busy or stuck: posted work waits" : "how long posted work waits",
                            series: [s => s.UiWait], least: 20, inspector, warn: () => history.Latest is { UiWait: >= SlowWait });
                        break;
                    case 4:
                        Card("Frames", Palette.FpsSeries,
                            value: () => history.Latest is { } s ? $"{Number(s.FpsOf(inspector.WindowId.Value))} fps" : "",
                            note: () => history.Latest is { } s ? GpuNote(s, inspector.WindowId.Value) : "",
                            series: [s => s.FpsOf(inspector.WindowId.Peek())], least: 60, inspector);
                        break;
                    default:
                        Card("Threads", Palette.ThreadSeries,
                            value: () => history.Latest is { } s ? s.Threads.ToString(CultureInfo.InvariantCulture) : "",
                            note: () => "the process's threads",
                            series: [s => s.Threads], least: 10, inspector);
                        break;
                }
            })));
    }

    /// <summary>
    /// A card: its title, the latest value, a line about it, and a chart of the last <see cref="Span"/> samples of
    /// each series (the first filled, a second drawn as a line over it), scaled to the largest value shown or
    /// <paramref name="least"/>, whichever is more.
    /// </summary>
    private static void Card(string title, Color color, Func<string> value, Func<string> note, Func<ProcessSample, double>[] series,
        double least, Inspector inspector, Color? second = null, Func<bool>? warn = null)
    {
        var theme = UseTheme();
        var history = inspector.Process;
        StackPanel(spacing: 2, padding: new Thickness(12, 10), margin: new Thickness(0, 0, 0, 10), cornerRadius: 8,
            background: Themed(Palette.Card), borderBrush: Themed(Palette.Separator), borderWidth: 1,
            accessibilityRole: AccessibilityRole.Group, accessibilityLabel: title, content: () =>
            {
                Flex(alignItems: Alignment.Center, spacing: 6, content: () =>
                {
                    Box(width: 8, height: 8, cornerRadius: 4, background: color, accessibilityHidden: true);
                    Label(title, fontSize: Palette.SmallSize, fontWeight: 600, foreground: Themed(t => t.SecondaryForeground), maxLines: 1);
                });
                Label(value, fontSize: 20, fontWeight: 600, maxLines: 1,
                    foreground: Themed(t => warn?.Invoke() == true ? Palette.ErrorText(t) : t.Foreground));
                Label(note, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1);
                Paint(height: 44, margin: new Thickness(0, 4, 0, 0), accessibilityHidden: true,
                    draw: (context, size) => DrawChart(context, size, history, series, least, color, second ?? color, theme.Value));
            });
    }

    /// <summary>
    /// The chart: the last <see cref="Span"/> samples across the width, the newest at the right edge; the first series an
    /// area, a second a line over it; broken where the connection was made again.
    /// </summary>
    private static void DrawChart(DrawingContext context, Size size, ProcessHistory history, Func<ProcessSample, double>[] series,
        double least, Color color, Color second, Theme theme)
    {
        var count = history.Count;
        var shown = Math.Min(count, Span);
        var top = least;
        for (var i = count - shown; i < count; i++)
        {
            foreach (var measure in series) top = Math.Max(top, measure(history[i]));
        }
        top *= 1.1;
        var grid = Palette.Grid(theme);
        context.DrawLine(new Point(0, MathF.Round(size.Height / 2) + 0.5f), new Point(size.Width, MathF.Round(size.Height / 2) + 0.5f), 1, grid);
        context.DrawLine(new Point(0, size.Height - 0.5f), new Point(size.Width, size.Height - 0.5f), 1, grid);
        if (shown == 0) return;
        var step = size.Width / (Span - 1);
        for (var s = 0; s < series.Length; s++)
        {
            var measure = series[s];
            var path = new PathBuilder();
            var area = s == 0 ? new PathBuilder() : null;
            var started = false;
            float firstX = 0, lastX = 0;
            for (var i = 0; i < shown; i++)
            {
                var sample = history[count - shown + i];
                var x = size.Width - ((shown - 1 - i) * step);
                var y = size.Height - (float)(measure(sample) / top * size.Height);
                if (started && sample.AfterGap)
                {
                    Close(area, firstX, lastX, size.Height);
                    started = false;
                }
                if (!started)
                {
                    path.MoveTo(new Point(x, y));
                    area?.MoveTo(new Point(x, size.Height));
                    area?.LineTo(new Point(x, y));
                    firstX = x;
                    started = true;
                }
                else
                {
                    path.LineTo(new Point(x, y));
                    area?.LineTo(new Point(x, y));
                }
                lastX = x;
            }
            if (started) Close(area, firstX, lastX, size.Height);
            var line = s == 0 ? color : second;
            if (area is not null) context.FillPath(area.Build(), color.WithAlpha(0.18f));
            context.StrokePath(path.Build(), new StrokeStyle(1.5f, LineCap.Round, LineJoin.Round), line);
        }

        static void Close(PathBuilder? area, float firstX, float lastX, float bottom)
        {
            if (area is null) return;
            area.LineTo(new Point(lastX, bottom));
            area.LineTo(new Point(firstX, bottom));
            area.Close();
        }
    }

    private static string Collections(ProcessHistory history)
    {
        // The last minute's collections of each generation, and the time they paused the app.
        var count = history.Count;
        int gen0 = 0, gen1 = 0, gen2 = 0;
        var pause = 0.0;
        for (var i = Math.Max(0, count - 60); i < count; i++)
        {
            var sample = history[i];
            gen0 += sample.Collections[0];
            gen1 += sample.Collections[1];
            gen2 += sample.Collections[2];
            pause += sample.Pause;
        }
        return $"GCs a minute {gen0}/{gen1}/{gen2} · paused {Number(pause)} ms";
    }

    private static string GpuNote(ProcessSample sample, long? windowId)
    {
        foreach (var window in sample.Windows)
        {
            if (window.WindowId == windowId) return $"{window.Renderer} · GPU {Bytes(window.Gpu)}";
        }
        return $"all windows · GPU {Bytes(sample.Gpu)}";
    }

    private static string Number(double value) =>
        value.ToString(value >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture);

    /// <summary>A count of bytes in the unit that suits it: 812 B, 16 KB, 11.7 MB, 1.2 GB.</summary>
    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{Number(bytes / 1024.0)} KB",
        < 1024L * 1024 * 1024 => $"{Number(bytes / (1024.0 * 1024))} MB",
        _ => $"{(bytes / (1024.0 * 1024 * 1024)).ToString("0.0#", CultureInfo.InvariantCulture)} GB",
    };
}
