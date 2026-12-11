using System.Globalization;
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
        Flex(alignItems: Alignment.Center, spacing: 8, padding: new Thickness(10, 8), row: row, background: Themed(Palette.Bar), content: () =>
            {
                Button(() => inspector.Picking.Value ? "Cancel Pick" : "Pick Element",
                    style: Bind(() => inspector.Picking.Value ? ButtonStyle.Accent : ButtonStyle.Standard),
                    enabled: Bind(() => inspector.Connection.Value == ConnectionState.Connected && inspector.WindowId.Value is not null),
                    onClick: inspector.Pick);
                CheckBox(new Binding<bool>(() => inspector.Flashing.Value, inspector.Flash), text: "Flash Repaints",
                    enabled: Bind(() => inspector.Connection.Value == ConnectionState.Connected));
                Label("Window", foreground: Themed(t => t.SecondaryForeground), margin: new Thickness(12, 0, 0, 0), shrink: 0);
                // A few windows at most: a button each, the one inspected chosen.
                Flex(spacing: 4, shrink: 1, minWidth: 0, clipToBounds: true, content: () =>
                    For(() => inspector.Windows.Value, window =>
                        Button(window.Title.Length > 0 ? window.Title : $"Window {window.Id}",
                            style: Bind(() => inspector.WindowId.Value == window.Id ? ButtonStyle.Accent : ButtonStyle.Standard),
                            accessibilitySelected: Bind(() => inspector.WindowId.Value == window.Id),
                            onClick: () => inspector.InspectWindow(window.Id)),
                        key: window => window.Id));
                Spacer();
                Vitals(inspector);
                Status(inspector);
            });
    }

    /// <summary>The app's CPU and memory as last sampled, always in view; the Performance tab charts them.</summary>
    private static void Vitals(Inspector inspector)
    {
        var history = inspector.Process;
        Label(() => history.Latest is { } s ? $"CPU {s.Cpu.ToString("0", CultureInfo.InvariantCulture)} %  ·  {PerformancePane.Bytes(s.Resident)}" : "",
            font: Palette.Code, fontSize: Palette.SmallSize, maxLines: 1, shrink: 0, foreground: Themed(t => t.SecondaryForeground),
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
                maxLines: 1, shrink: 1, foreground: Themed(t => t.SecondaryForeground));
        });
    }

    /// <summary>The app's socket by its name: the folder it is in is the user's own and says little.</summary>
    private static string Socket(Inspector inspector) => Path.GetFileName(inspector.SocketPath);

    private static string? Reloads(int count) => count switch
    {
        0 => null,
        1 => "1 hot reload",
        _ => $"{count} hot reloads",
    };
}
