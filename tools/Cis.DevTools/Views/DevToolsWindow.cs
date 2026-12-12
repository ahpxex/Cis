using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// DevTools' window: the toolbar (the window inspected, picking, paint flashing, the connection) over the element tree
/// beside the details of the element selected, over the events log or the frames.
/// </summary>
public static class DevToolsWindow
{
    public static readonly Size DefaultSize = new(1100, 720);

    public static Window Create(Inspector inspector, ViewState view, Size? size = null, Action? onClosed = null) =>
        Window("Cis DevTools", size: size ?? DefaultSize, onClosed: onClosed, content: () => Content(inspector, view));

    private static void Content(Inspector inspector, ViewState view)
    {
        var window = UseWindow();
        // DevTools' own dense theme, light or dark as the system asks; the grid inside is the first to draw with it.
        Box(theme: Bind(() => Palette.ThemeFor(window.ColorScheme)), content: () =>
            Grid(rows: [Auto, Fill()], background: Themed(t => t.Background), content: () =>
            {
                Toolbar.Build(inspector, row: 0);
                SplitView(position: view.TreeWidth, minFirst: 240, minSecond: 360, row: 1, accessibilityLabel: "Elements and details",
                    first: () => ElementsPane.Build(inspector, view),
                    second: () => SplitView(Orientation.Vertical, position: view.DetailsHeight, minFirst: 140, minSecond: 160,
                        accessibilityLabel: "Details and events",
                        first: () => DetailsPane.Build(inspector),
                        second: () => LowerPaneView.Build(inspector, view)));
            }));
    }
}
