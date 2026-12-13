using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// DevTools' window: the toolbar (picking, paint flashing, the window inspected, the connection) over the element tree
/// beside the details of the element selected, over the drawer across the window: the app's console, events, frames
/// and process, which are the app's as a whole rather than an element's. The details and the drawer keep their sizes as
/// the window grows, the tree taking the room; the drawer closes to its tabs.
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
                DrawerView.Build(inspector, view, row: 1, content: () =>
                    SplitView(position: view.DetailsWidth, fixedPane: SplitPane.Second, minFirst: 240, minSecond: 300,
                        accessibilityLabel: "Elements and details",
                        first: () => ElementsPane.Build(inspector, view),
                        second: () => DetailsPane.Build(inspector, view)));
            }));
    }
}
