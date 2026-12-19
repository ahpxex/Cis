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
        StackPanel(row: row, content: () =>
        {
            Flex(alignItems: Alignment.Center, spacing: 6, padding: new Thickness(8, 0, 12, 0), height: Palette.ToolbarHeight,
                background: Themed(Palette.Bar), content: () =>
                {
                    PickButton(inspector);
                    CheckBox(new Binding<bool>(() => inspector.Flashing.Value, inspector.Flash), text: "Flash Repaints", shrink: 0,
                        margin: new Thickness(4, 0, 0, 0), enabled: Bind(() => inspector.Connection.Value == ConnectionState.Connected));
                    Separator(Orientation.Vertical, height: 16, margin: new Thickness(6, 0), shrink: 0, visible: Bind(() => inspector.Windows.Value.Count > 0));
                    Label("Window", fontSize: Palette.SmallSize, style: LabelStyle.Secondary, shrink: 0,
                        visible: Bind(() => inspector.Windows.Value.Count > 0));
                    Windows(inspector);
                    Spacer();
                    Vitals(inspector);
                    Status(inspector);
                });
            PaneHeader.Rule();
        });
    }

    /// <summary>Picking an element in the app's window: a toggle, in while the app waits for the click.</summary>
    private static void PickButton(Inspector inspector)
    {
        var picking = Bind(() => inspector.Picking.Value);
        ToggleButton(new Binding<bool>(() => picking.Value, _ => inspector.Pick()), style: ButtonStyle.Borderless, shrink: 0,
            enabled: Bind(() => inspector.Connection.Value == ConnectionState.Connected && inspector.WindowId.Value is not null),
            accessibilityLabel: Bind(() => picking.Value ? "Cancel Pick" : "Pick Element"), content: () =>
                Flex(alignItems: Alignment.Center, spacing: 5, content: () =>
                {
                    DevToolsIcons.Pick();
                    Label(() => picking.Value ? "Cancel Pick" : "Pick Element", maxLines: 1);
                }));
    }

    /// <summary>The app's windows, the one inspected chosen: a few at most, cut at the end when the toolbar is narrow.</summary>
    private static void Windows(Inspector inspector) =>
        SegmentedControl(new Binding<long?>(() => inspector.WindowId.Value, id =>
            {
                if (id is { } chosen) inspector.InspectWindow(chosen);
            }), new WindowIds(inspector), itemText: id => TitleOf(inspector, id),
            shrink: 1, minWidth: 0, clipToBounds: true, visible: Bind(() => inspector.Windows.Value.Count > 0), accessibilityLabel: "Window");

    /// <summary>A window's title, or its number for one without.</summary>
    private static string TitleOf(Inspector inspector, long? id)
    {
        foreach (var window in inspector.Windows.Peek())
        {
            if (window.Id == id) return window.Title.Length > 0 ? window.Title : $"Window {window.Id}";
        }
        return "";
    }

    /// <summary>The app's windows by their ids, read through the signal that holds them, so the control follows them.</summary>
    private sealed class WindowIds(Inspector inspector) : IReadOnlyList<long?>
    {
        public long? this[int index] => inspector.Windows.Value[index].Id;

        public int Count => inspector.Windows.Value.Count;

        public IEnumerator<long?> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The app's CPU and memory as last sampled, always in view; the Performance tab charts them.</summary>
    private static void Vitals(Inspector inspector)
    {
        var history = inspector.Process;
        Label(() => history.Latest is { } s ? $"CPU {s.Cpu.ToString("0", CultureInfo.InvariantCulture)}%   MEM {PerformancePane.Bytes(s.Resident)}" : "",
            font: Palette.Code, fontSize: Palette.SmallSize, maxLines: 1, shrink: 0, style: LabelStyle.Secondary,
            margin: new Thickness(0, 0, 14, 0),
            visible: Bind(() => inspector.Connection.Value == ConnectionState.Connected && history.Count > 0),
            accessibilityLabel: Bind(() => history.Latest is { } s ? $"The app uses {s.Cpu.ToString("0", CultureInfo.InvariantCulture)} percent of a core and {PerformancePane.Bytes(s.Resident)} of memory" : ""));
    }

    private static void Status(Inspector inspector)
    {
        var theme = UseTheme();
        Flex(alignItems: Alignment.Center, spacing: 6, shrink: 1, minWidth: 0, content: () =>
        {
            Paint(width: 8, height: 8, accessibilityHidden: true, draw: (context, size) =>
                context.FillCircle(new Point(size.Width / 2, size.Height / 2), 4,
                    inspector.Connection.Value == ConnectionState.Connected ? Palette.Connected(theme.Value) : Palette.Waiting(theme.Value)));
            Label(() => inspector.Connection.Value == ConnectionState.Connected
                    ? Reloads(inspector.Reloads.Value) is { } reloads ? $"Connected to {Socket(inspector)} · {reloads}" : $"Connected to {Socket(inspector)}"
                    : $"Waiting for {Socket(inspector)}…",
                fontSize: Palette.SmallSize, maxLines: 1, shrink: 1, minWidth: 0, style: LabelStyle.Secondary);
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
