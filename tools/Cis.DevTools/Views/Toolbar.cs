using System.Globalization;
using Cis.Graphics;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The toolbar: picking an element in the app's window, paint flashing there, the app's windows (the one inspected
/// chosen), and the connection.
/// </summary>
public static class Toolbar
{
    public static void Build(Inspector inspector, int row)
    {
        StackPanel(row: row, content: () =>
        {
            Flex(alignItems: Alignment.Center, spacing: 6, padding: new Thickness(8, 0, 12, 0), height: Palette.ToolbarHeight,
                background: Themed(Palette.Bar), content: () =>
                {
                    PickButton(inspector);
                    CheckBox(new Binding<bool>(() => inspector.Flashing.Value, inspector.Flash), text: "Flash Repaints", shrink: 0,
                        margin: new Thickness(4, 0, 0, 0), enabled: Bind(() => inspector.Connection.Value == ConnectionState.Connected));
                    PaneHeader.VerticalRule(margin: new Thickness(6, 0), visible: Bind(() => inspector.Windows.Value.Count > 0));
                    Label("Window", fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), shrink: 0,
                        visible: Bind(() => inspector.Windows.Value.Count > 0));
                    Windows(inspector);
                    Spacer();
                    Vitals(inspector);
                    Status(inspector);
                });
            PaneHeader.Rule();
        });
    }

    /// <summary>Picking an element in the app's window: a toggle, tinted in the accent while the app waits for the click.</summary>
    private static void PickButton(Inspector inspector)
    {
        var picking = Bind(() => inspector.Picking.Value);
        var enabled = Bind(() => inspector.Connection.Value == ConnectionState.Connected && inspector.WindowId.Value is not null);
        // Its words and glyph are colored here, so they show its state here too: the accent while picking, dimmed while disabled.
        Func<Theme, Color> ink = t => !enabled.Value ? t.DisabledForeground : picking.Value ? t.Accent : t.Foreground;
        Button(style: ButtonStyle.Borderless, shrink: 0, cornerRadius: 5,
            background: Themed(t => picking.Value ? Palette.Toggled(t) : Colors.Transparent),
            enabled: enabled,
            accessibilityLabel: Bind(() => picking.Value ? "Cancel Pick" : "Pick Element"),
            onClick: inspector.Pick, content: () =>
                Flex(alignItems: Alignment.Center, spacing: 5, content: () =>
                {
                    Icons.Pick(ink);
                    Label(() => picking.Value ? "Cancel Pick" : "Pick Element", maxLines: 1, foreground: Themed(ink));
                }));
    }

    /// <summary>
    /// The app's windows as a segmented control, the one inspected raised in its well: a few windows at most, cut at the
    /// end when the toolbar is narrow.
    /// </summary>
    private static void Windows(Inspector inspector)
    {
        Flex(spacing: 2, padding: 2, shrink: 1, minWidth: 0, clipToBounds: true, cornerRadius: 6, background: Themed(Palette.Well),
            visible: Bind(() => inspector.Windows.Value.Count > 0), content: () =>
            For(() => inspector.Windows.Value, window =>
            {
                var chosen = Bind(() => inspector.WindowId.Value == window.Id);
                Button(window.Title.Length > 0 ? window.Title : $"Window {window.Id}", style: ButtonStyle.Borderless, shrink: 0,
                    padding: new Thickness(10, 2), cornerRadius: 4,
                    background: Themed(t => chosen.Value ? Palette.ChosenSegment(t) : Colors.Transparent),
                    shadow: Bind(() => chosen.Value ? new BoxShadow(new Color(0, 0, 0, 0.2f), 0, 0.5f, 1.5f) : default),
                    accessibilitySelected: chosen,
                    onClick: () => inspector.InspectWindow(window.Id));
            }, key: window => window.Id));
    }

    /// <summary>The app's CPU and memory as last sampled, always in view; the Performance tab charts them.</summary>
    private static void Vitals(Inspector inspector)
    {
        var history = inspector.Process;
        Label(() => history.Latest is { } s ? $"CPU {s.Cpu.ToString("0", CultureInfo.InvariantCulture)}%   MEM {PerformancePane.Bytes(s.Resident)}" : "",
            font: Palette.Code, fontSize: Palette.SmallSize, maxLines: 1, shrink: 0, foreground: Themed(t => t.SecondaryForeground),
            margin: new Thickness(0, 0, 14, 0),
            visible: Bind(() => inspector.Connection.Value == ConnectionState.Connected && history.Count > 0),
            accessibilityLabel: Bind(() => history.Latest is { } s ? $"The app uses {s.Cpu.ToString("0", CultureInfo.InvariantCulture)} percent of a core and {PerformancePane.Bytes(s.Resident)} of memory" : ""));
    }

    private static void Status(Inspector inspector)
    {
        Flex(alignItems: Alignment.Center, spacing: 6, shrink: 1, minWidth: 0, content: () =>
        {
            Paint(width: 8, height: 8, accessibilityHidden: true, draw: (context, size) =>
                context.FillCircle(new Point(size.Width / 2, size.Height / 2), 4,
                    inspector.Connection.Value == ConnectionState.Connected ? Palette.Connected : Palette.Waiting));
            Label(() => inspector.Connection.Value == ConnectionState.Connected
                    ? Reloads(inspector.Reloads.Value) is { } reloads ? $"Connected to {Socket(inspector)} · {reloads}" : $"Connected to {Socket(inspector)}"
                    : $"Waiting for {Socket(inspector)}…",
                fontSize: Palette.SmallSize, maxLines: 1, shrink: 1, minWidth: 0, foreground: Themed(t => t.SecondaryForeground));
        });
    }

    /// <summary>The app's socket by its name: the folder it is in is the user's own and says little.</summary>
    private static string Socket(Inspector inspector) => System.IO.Path.GetFileName(inspector.SocketPath);

    private static string? Reloads(int count) => count switch
    {
        0 => null,
        1 => "1 hot reload",
        _ => $"{count} hot reloads",
    };
}
