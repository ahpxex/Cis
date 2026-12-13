using System.Runtime.CompilerServices;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The gallery's window: a bar with the theme's choice, a sidebar finding and listing the pages by group, and the page
/// chosen beside it. Each page is a component in its own file under Pages/ (<see cref="Catalog"/>); only the page shown
/// exists, and switching disposes the one before with everything it made.
/// </summary>
public static class GalleryWindow
{
    /// <summary>The sidebar's width.</summary>
    public const float SidebarWidth = 208;

    private static readonly bool[] s_themes = [false, true];

    /// <summary>Each open gallery window's element holding the page shown, for <see cref="PageOf"/>.</summary>
    private static readonly ConditionalWeakTable<Window, Element> s_pageHosts = new();

    /// <summary>A gallery window showing <paramref name="state"/> (a fresh one, on the text page, without one).</summary>
    /// <param name="topmost">Whether the window stays above other apps' windows.</param>
    public static Window Create(GalleryState? state = null, string title = "Cis Gallery", Size? size = null, bool topmost = false)
    {
        state ??= new GalleryState();
        return Window(title, size: size ?? new Size(1000, 680), topmost: topmost,
            theme: Bind(() => state.Dark.Value ? Theme.Dark : Theme.Light),
            content: () => Shell(state));
    }

    /// <summary>
    /// The element holding the page <paramref name="window"/> shows, where a scripted run or a test looks for what the
    /// page made (rather than in the sidebar, whose search field holds a text box too); null for a window that isn't a
    /// gallery's.
    /// </summary>
    public static Element? PageOf(Window window) => s_pageHosts.TryGetValue(window, out var host) ? host : null;

    private static void Shell(GalleryState state) =>
        Grid(rows: [Auto, Auto, Fill()], content: () =>
        {
            Header(state);
            Separator(row: 1);
            Grid(row: 2, columns: [Auto, Auto, Fill()], content: () =>
            {
                Sidebar(state);
                Separator(Orientation.Vertical, column: 1);
                // Each page fills what is left; those taller than it scroll themselves (the list page mustn't: in
                // unlimited height a list makes every row).
                var host = Box(column: 2, content: () => Switch(() => state.Page.Value, page => Catalog.Build(page, state)));
                s_pageHosts.AddOrUpdate(UseWindow(), host);
            });
        });

    private static void Header(GalleryState state) =>
        Flex(alignItems: Alignment.Center, spacing: 12, padding: new Thickness(20, 10), background: Themed(t => t.Surface), content: () =>
        {
            Label("Cis Gallery", fontSize: 20, fontWeight: 700, shrink: 1, minWidth: 0, maxLines: 1);
            Spacer();
            SegmentedControl(state.Dark, s_themes, itemText: dark => dark ? "Dark" : "Light", width: 140, shrink: 0, accessibilityLabel: "Theme");
        });

    /// <summary>
    /// The pages by group, under a field that finds them by title, group or the controls they show; a group with none
    /// found hides its heading. In a window too short for them all, they scroll.
    /// </summary>
    private static void Sidebar(GalleryState state) =>
        Grid(rows: [Auto, Fill()], width: SidebarWidth, background: Themed(t => t.Surface), content: () =>
        {
            SearchBox(state.Search, placeholder: "Find a control", margin: new Thickness(12, 12, 12, 8), accessibilityLabel: "Find a control");
            Box(row: 1, content: () =>
            {
                ScrollView(content: () =>
                    NavigationList(margin: new Thickness(8, 0, 8, 12), accessibilityLabel: "Pages", content: () =>
                    {
                        foreach (var group in Catalog.Groups)
                        {
                            var pages = Catalog.Pages.Where(info => info.Group == group).ToArray();
                            NavigationHeader(group, visible: Bind(() => pages.Any(info => Catalog.Matches(info, state.Search.Value))));
                            foreach (var info in pages)
                            {
                                NavigationItem(state.Page, info.Page, info.Title, visible: Bind(() => Catalog.Matches(info, state.Search.Value)));
                            }
                        }
                    }));
                Label("No controls match.", style: LabelStyle.Secondary, margin: new Thickness(20, 4), horizontalAlignment: Alignment.Start,
                    verticalAlignment: Alignment.Start, visible: Bind(() => !Catalog.Pages.Any(info => Catalog.Matches(info, state.Search.Value))));
            });
        });
}
