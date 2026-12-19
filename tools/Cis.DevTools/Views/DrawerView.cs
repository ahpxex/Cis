using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The drawer across the bottom of the window, under what <c>content</c> builds: the app's console, the events log, the
/// frames the app makes, or its process over time; under tabs that stay when it is closed, with the shown tab's actions
/// beside them. Closing it keeps what it holds (the console's scroll, the filter), out of sight; it keeps its height as
/// the window grows, the elements taking the room.
/// </summary>
public static class DrawerView
{
    public static void Build(Inspector inspector, ViewState view, int row, Content content) =>
        // Closed, the drawer is as tall as its tabs; dragged down to them it closes, up from them it opens.
        Drawer(view.DrawerOpen, length: view.DrawerHeight, minLength: ViewState.LeastOpenHeight, minContentLength: 160,
            headerLength: Palette.HeaderHeight, headerBackground: Themed(Palette.Bar), headerPadding: new Thickness(4, 0, 4, 0),
            row: row, accessibilityLabel: "Drawer",
            header: () =>
            {
                // The tabs as compact as the panes' headers: the strip without its top inset, each tab a little less tall,
                // the chosen one's underline on the header's own line rather than on one of the bar's.
                TabBar(showsSelection: Bind(() => view.DrawerOpen.Value), showsRule: false, shrink: 0, padding: new Thickness(2, 0, 2, 0),
                    accessibilityLabel: "Drawer tabs", content: () =>
                {
                    Tab(view, DrawerTab.Console, "Console", () => view.UnseenErrors.Value);
                    Tab(view, DrawerTab.Events, "Events");
                    Tab(view, DrawerTab.Frames, "Frames");
                    Tab(view, DrawerTab.Performance, "Performance");
                });
                Spacer();
                // The tab's actions, while it shows; cut at the end in a window too narrow for all of them.
                Flex(alignItems: Alignment.Center, spacing: 2, shrink: 1, minWidth: 0, clipToBounds: true,
                    visible: Bind(() => view.DrawerOpen.Value), content: () =>
                    Switch(() => view.Tab.Value, tab =>
                    {
                        switch (tab)
                        {
                            case DrawerTab.Console:
                                ConsolePane.Actions(inspector, view);
                                break;
                            case DrawerTab.Events:
                                Button("Clear Log", style: ButtonStyle.Borderless, onClick: inspector.ClearLog);
                                break;
                            case DrawerTab.Frames:
                                FrameActions(inspector);
                                break;
                            default:
                                PerformancePane.Actions(inspector);
                                break;
                        }
                    }));
                Separator(Orientation.Vertical, height: 16, margin: new Thickness(4, 0), shrink: 0, visible: Bind(() => view.DrawerOpen.Value));
            },
            drawer: () => Switch(() => view.Tab.Value, tab =>
            {
                switch (tab)
                {
                    case DrawerTab.Console:
                        ConsolePane.Build(inspector, view);
                        break;
                    case DrawerTab.Events:
                        Events(inspector);
                        break;
                    case DrawerTab.Frames:
                        Frames(inspector);
                        break;
                    default:
                        PerformancePane.Build(inspector);
                        break;
                }
            }),
            content: content);

    /// <summary>
    /// A tab: choosing it shows what it holds, opening the drawer; and how many of what it holds came while it didn't
    /// show and need a look (the console's lines to standard error) counted after its name.
    /// </summary>
    private static void Tab(ViewState view, DrawerTab tab, string text, Func<int>? count = null)
    {
        var unseen = Bind(() => count?.Invoke() ?? 0);
        // Its name says what the count counts, after the tab's.
        TabItem(view.Tab, tab, text, count: Bind<int?>(() => unseen.Value > 0 ? unseen.Value : null), onChosen: () => view.Show(tab),
            padding: new Thickness(10, 5, 6, 8), accessibilityLabel: Bind(() => unseen.Value switch
            {
                0 => text,
                1 => $"{text}, 1 new line to standard error",
                var n => $"{text}, {n} new lines to standard error",
            }));
    }

    // ---- Events ------------------------------------------------------------------------------------------------

    /// <summary>The log, the newest first, so what just happened is at the top without scrolling.</summary>
    private static void Events(Inspector inspector)
    {
        var log = inspector.Log;
        Show(() => log.Count > 0,
            then: () => VirtualList(log, template: entry =>
            {
                Grid(columns: [GridLength.Pixels(88), GridLength.Pixels(78), Fill()], columnSpacing: 8, padding: new Thickness(10, 3),
                    background: Themed(t => entry.Value.Kind == LogKind.Error ? Palette.ErrorRow(t) : Colors.Transparent), content: () =>
                {
                    Label(() => entry.Value.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), font: Palette.Code,
                        fontSize: Palette.SmallSize, style: LabelStyle.Secondary, maxLines: 1, column: 0,
                        verticalAlignment: Alignment.Center);
                    // The kind as a badge, at the start of its column.
                    Badge(Bind(() => entry.Value.Kind.ToString()), style: Bind(() => entry.Value.Kind == LogKind.Error ? BadgeStyle.Error : BadgeStyle.Neutral),
                        column: 1, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Center);
                    Label(() => entry.Value.Text, maxLines: 2, column: 2, verticalAlignment: Alignment.Center);
                });
            }, accessibilityLabel: "Events"),
            otherwise: () => PaneHeader.EmptyMessage("Nothing yet: connections, focus, windows, hot reloads and picks show here."));
    }

    // ---- Frames ------------------------------------------------------------------------------------------------

    /// <summary>A frame's budget at 60 Hz, in milliseconds: the line across the timeline, when it is in its range.</summary>
    private const double Budget = 1000.0 / 60;

    /// <summary>The least the timeline's full height spans, in milliseconds, so that frames of a few microseconds aren't drawn as if slow.</summary>
    private const double LeastScale = 2;

    private const float BarWidth = 4;

    private const float BarGap = 1;

    private static void FrameActions(Inspector inspector)
    {
        Button("Why Frames?", style: ButtonStyle.Borderless, onClick: inspector.AskFrameReasons);
        Button("Clear", style: ButtonStyle.Borderless, onClick: () => inspector.Frames.Clear());
    }

    private static void Frames(Inspector inspector)
    {
        var frames = inspector.Frames;
        var theme = UseTheme();
        Grid(rows: [Auto, Fill(), Auto], rowSpacing: 6, padding: new Thickness(10, 8), content: () =>
        {
            Flex(spacing: 16, wrap: true, row: 0, content: () =>
            {
                Label(() => frames.Count switch
                {
                    0 => "No frames yet: the app makes them as its window changes.",
                    1 => "1 frame",
                    var n => $"{n} frames",
                }, fontSize: Palette.SmallSize, maxLines: 1);
                Label(() => Slowest(frames) is { } slowest ? $"slowest {slowest.ToString("0.0", CultureInfo.InvariantCulture)} ms" : "",
                    fontSize: Palette.SmallSize, maxLines: 1, visible: Bind(() => frames.Count > 0));
                Label(() => Average(frames) is { } average ? $"average {average.ToString("0.0", CultureInfo.InvariantCulture)} ms" : "",
                    fontSize: Palette.SmallSize, maxLines: 1, visible: Bind(() => frames.Count > 0));
                Label(() => $"full height {Scale(frames).ToString("0.#", CultureInfo.InvariantCulture)} ms", fontSize: Palette.SmallSize,
                    style: LabelStyle.Secondary, maxLines: 1, visible: Bind(() => frames.Count > 0));
                // Frames the app left out of its batches (DevTools didn't read them in time): the timeline has gaps.
                Label(() => $"{frames.LeftOut} left out", fontSize: Palette.SmallSize, maxLines: 1,
                    foreground: Themed(Palette.Budget), visible: Bind(() => frames.LeftOut > 0));
                Legend("before layout", Palette.Before);
                Legend("layout", Palette.Layout);
                Legend("drawing", Palette.Compose);
            });
            // The newest frame at the right; each bar its parts stacked, against the line of a frame at 60 Hz when in range.
            Paint(row: 1, accessibilityRole: AccessibilityRole.Image,
                accessibilityLabel: "Timeline of the frames: how long each took, by its parts",
                draw: (context, size) => DrawTimeline(context, size, frames, theme.Value));
            Label(() => inspector.FrameReasons.Value ?? "", font: Palette.Code, fontSize: Palette.SmallSize, wrapping: TextWrapping.Wrap, row: 2,
                visible: Bind(() => inspector.FrameReasons.Value is not null));
        });
    }

    private static void Legend(string text, Func<Theme, Color> color)
    {
        Flex(alignItems: Alignment.Center, spacing: 4, content: () =>
        {
            Box(width: 8, height: 8, background: Themed(color), cornerRadius: 2, accessibilityHidden: true);
            Label(text, fontSize: Palette.SmallSize, style: LabelStyle.Secondary, maxLines: 1);
        });
    }

    /// <summary>The frames that fit, the newest at the right edge: each a bar of its parts stacked from the bottom.</summary>
    private static void DrawTimeline(DrawingContext context, Size size, FrameHistory frames, Theme theme)
    {
        var count = frames.Count;
        var full = Scale(frames);
        var scale = size.Height / full;
        context.FillRectangle(new Rect(0, 0, size.Width, size.Height), Palette.Bar(theme), new CornerRadius(4));
        var fit = (int)((size.Width + BarGap) / (BarWidth + BarGap));
        var shown = Math.Min(count, fit);
        var (before, layout, compose, rest) = (Palette.Before(theme), Palette.Layout(theme), Palette.Compose(theme), Palette.Rest(theme));
        for (var i = 0; i < shown; i++)
        {
            var frame = frames[count - shown + i];
            var x = size.Width - ((shown - i) * (BarWidth + BarGap)) + BarGap;
            var bottom = size.Height;
            bottom = Segment(context, x, bottom, frame.Before * scale, before);
            bottom = Segment(context, x, bottom, frame.Layout * scale, layout);
            bottom = Segment(context, x, bottom, frame.Compose * scale, compose);
            _ = Segment(context, x, bottom, Math.Max(0, frame.Total - frame.Before - frame.Layout - frame.Compose) * scale, rest);
        }
        if (Budget < full)
        {
            var budget = MathF.Round(size.Height - (float)(Budget * scale)) + 0.5f;
            context.DrawLine(new Point(0, budget), new Point(size.Width, budget), 1, Palette.Budget(theme));
        }

        static float Segment(DrawingContext context, float x, float bottom, double height, Color color)
        {
            // A bar taller than the timeline is cut at its top.
            var top = MathF.Max(0, bottom - (float)height);
            if (bottom - top >= 0.5f) context.FillRectangle(new Rect(x, top, BarWidth, bottom - top), color);
            return top;
        }
    }

    /// <summary>
    /// What the timeline's full height spans, in milliseconds: a little more than the slowest frame kept, so each
    /// shows against the others, and the budget of a frame at 60 Hz when that is within reach.
    /// </summary>
    private static double Scale(FrameHistory frames)
    {
        var slowest = Slowest(frames) ?? 0;
        var full = Math.Max(LeastScale, slowest * 1.2);
        return full < Budget && slowest * 2 > Budget ? Budget * 1.2 : full;
    }

    private static double? Slowest(FrameHistory frames)
    {
        var count = frames.Count;
        if (count == 0) return null;
        var slowest = 0.0;
        for (var i = 0; i < count; i++) slowest = Math.Max(slowest, frames[i].Total);
        return slowest;
    }

    private static double? Average(FrameHistory frames)
    {
        var count = frames.Count;
        if (count == 0) return null;
        var sum = 0.0;
        for (var i = 0; i < count; i++) sum += frames[i].Total;
        return sum / count;
    }
}
