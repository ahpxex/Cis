using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The drawer across the bottom of the window: the app's console, the events log, the frames the app makes, or its
/// process over time; under tabs that stay when it is closed. Closing it keeps what it holds (the console's scroll,
/// the filter), out of sight.
/// </summary>
public static class DrawerView
{
    /// <summary>How tall the drawer is closed: its tabs and the line under them.</summary>
    public const float ClosedHeight = Palette.HeaderHeight + 1;

    public static void Build(Inspector inspector, ViewState view)
    {
        Grid(rows: [Auto, Fill()], content: () =>
        {
            StackPanel(row: 0, content: () =>
            {
                Flex(alignItems: Alignment.Center, spacing: 2, padding: new Thickness(4, 0, 4, 0), height: Palette.HeaderHeight,
                    background: Themed(Palette.Bar), content: () =>
                {
                    Tab(view, DrawerTab.Console, "Console", () => view.UnseenErrors.Value);
                    Tab(view, DrawerTab.Events, "Events");
                    Tab(view, DrawerTab.Frames, "Frames");
                    Tab(view, DrawerTab.Performance, "Performance");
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
                    PaneHeader.VerticalRule(margin: new Thickness(4, 0), visible: Bind(() => view.DrawerOpen.Value));
                    Button(style: ButtonStyle.Borderless, shrink: 0, padding: new Thickness(6, 4), onClick: view.ToggleDrawer,
                        accessibilityLabel: Bind(() => view.DrawerOpen.Value ? "Close Drawer" : "Open Drawer"),
                        content: () => Icons.Drawer(() => view.DrawerOpen.Value));
                });
                PaneHeader.Rule();
            });
            Box(row: 1, visible: Bind(() => view.DrawerOpen.Value), content: () =>
                Switch(() => view.Tab.Value, tab =>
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
                }));
        });
    }

    /// <summary>
    /// A tab: its name, in the foreground and underlined in the accent while it shows, and how many of what it holds
    /// came while it didn't show and need a look (the console's lines to standard error) in a badge.
    /// </summary>
    private static void Tab(ViewState view, DrawerTab tab, string text, Func<int>? count = null)
    {
        var chosen = Bind(() => view.Tab.Value == tab && view.DrawerOpen.Value);
        var badge = Bind(() => count?.Invoke() ?? 0);
        // The button reads as one: its name says what the badge counts, after the tab's.
        var name = Bind(() => badge.Value switch
        {
            0 => text,
            1 => $"{text}, 1 new line to standard error",
            var n => $"{text}, {n} new lines to standard error",
        });
        Button(style: ButtonStyle.Plain, shrink: 0, height: Palette.HeaderHeight, accessibilityLabel: name, accessibilitySelected: chosen,
            onClick: () => view.Show(tab), content: () =>
                Grid(rows: [Fill(), GridLength.Pixels(2)], padding: new Thickness(10, 0), content: () =>
                {
                    Flex(alignItems: Alignment.Center, spacing: 5, row: 0, content: () =>
                    {
                        Label(text, maxLines: 1, foreground: Themed(t => chosen.Value ? t.Foreground : t.SecondaryForeground));
                        Label(() => badge.Value > 999 ? "999+" : badge.Value.ToString(CultureInfo.InvariantCulture), fontSize: 10, maxLines: 1,
                            padding: new Thickness(5, 0), cornerRadius: 7, visible: Bind(() => badge.Value > 0),
                            background: Themed(t => Palette.ErrorText(t).WithAlpha(0.14f)), foreground: Themed(Palette.ErrorText));
                    });
                    Box(row: 1, cornerRadius: 1, background: Themed(t => chosen.Value ? t.Accent : Colors.Transparent), accessibilityHidden: true);
                }));
    }

    // ---- Events ------------------------------------------------------------------------------------------------

    /// <summary>The log, the newest first, so what just happened is at the top without scrolling.</summary>
    private static void Events(Inspector inspector)
    {
        var log = inspector.Log;
        Show(() => log.Value.Count > 0,
            then: () => VirtualList(Bind(() => log.Value.Count), template: index =>
            {
                var entry = Bind(() => log.Value is var entries && index.Value < entries.Count ? entries[entries.Count - 1 - index.Value] : null);
                Grid(columns: [GridLength.Pixels(88), GridLength.Pixels(78), Fill()], columnSpacing: 8, padding: new Thickness(10, 3),
                    background: Themed(t => entry.Value?.Kind == LogKind.Error ? Palette.ErrorRow(t) : Colors.Transparent), content: () =>
                {
                    Label(() => entry.Value?.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "", font: Palette.Code,
                        fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1, column: 0,
                        verticalAlignment: Alignment.Center);
                    // The kind as a badge, at the start of its column.
                    Label(() => entry.Value?.Kind.ToString() ?? "", fontSize: 10, maxLines: 1, column: 1, horizontalAlignment: Alignment.Start,
                        verticalAlignment: Alignment.Center, padding: new Thickness(5, 0), cornerRadius: 3,
                        background: Themed(t => entry.Value?.Kind == LogKind.Error ? Palette.ErrorText(t).WithAlpha(0.14f) : Palette.Badge(t)),
                        foreground: Themed(t => entry.Value?.Kind == LogKind.Error ? Palette.ErrorText(t) : Palette.BadgeText(t)));
                    Label(() => entry.Value?.Text ?? "", maxLines: 2, column: 2, verticalAlignment: Alignment.Center);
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
                    foreground: Themed(t => t.SecondaryForeground), maxLines: 1, visible: Bind(() => frames.Count > 0));
                // Frames the app left out of its batches (DevTools didn't read them in time): the timeline has gaps.
                Label(() => $"{frames.LeftOut} left out", fontSize: Palette.SmallSize, maxLines: 1,
                    foreground: Palette.Budget, visible: Bind(() => frames.LeftOut > 0));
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

    private static void Legend(string text, Color color)
    {
        Flex(alignItems: Alignment.Center, spacing: 4, content: () =>
        {
            Box(width: 8, height: 8, background: color, cornerRadius: 2, accessibilityHidden: true);
            Label(text, fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1);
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
        var rest = Palette.Rest(theme);
        for (var i = 0; i < shown; i++)
        {
            var frame = frames[count - shown + i];
            var x = size.Width - ((shown - i) * (BarWidth + BarGap)) + BarGap;
            var bottom = size.Height;
            bottom = Segment(context, x, bottom, frame.Before * scale, Palette.Before);
            bottom = Segment(context, x, bottom, frame.Layout * scale, Palette.Layout);
            bottom = Segment(context, x, bottom, frame.Compose * scale, Palette.Compose);
            _ = Segment(context, x, bottom, Math.Max(0, frame.Total - frame.Before - frame.Layout - frame.Compose) * scale, rest);
        }
        if (Budget < full)
        {
            var budget = MathF.Round(size.Height - (float)(Budget * scale)) + 0.5f;
            context.DrawLine(new Point(0, budget), new Point(size.Width, budget), 1, Palette.Budget);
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
