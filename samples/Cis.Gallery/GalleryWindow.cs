using System.Runtime.CompilerServices;
using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The gallery's window: a sidebar finding and listing the pages by group, and beside it the page chosen under a bar
/// saying where it is and holding the theme's choice. The title bar is overlaid: the sidebar's tone runs up behind the
/// window's buttons. Each page is a component in its own file under Pages/ (<see cref="Catalog"/>); only the page shown
/// exists, and switching disposes the one before with everything it made.
/// </summary>
public static class GalleryWindow
{
    /// <summary>The sidebar's width.</summary>
    public const float SidebarWidth = 224;

    private static readonly bool[] s_themes = [false, true];

    /// <summary>Each open gallery window's element holding the page shown, for <see cref="PageOf"/>.</summary>
    private static readonly ConditionalWeakTable<Window, Element> s_pageHosts = new();

    /// <summary>A gallery window showing <paramref name="state"/> (a fresh one, on the text page, without one).</summary>
    /// <param name="topmost">Whether the window stays above other apps' windows.</param>
    public static Window Create(GalleryState? state = null, string title = "Cis Gallery", Size? size = null, bool topmost = false)
    {
        state ??= new GalleryState();
        return Window(title, size: size ?? new Size(1000, 680), topmost: topmost, titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true,
            // The light or dark theme chosen in the top bar, in the contrast the user asks the system for (more, or a
            // high contrast theme's colors, which then are the whole look).
            theme: (_, contrast) => (state.Dark.Value ? Theme.Dark : Theme.Light).WithContrast(contrast),
            content: () => Shell(state));
    }

    /// <summary>
    /// The element holding the page <paramref name="window"/> shows, where a scripted run or a test looks for what the
    /// page made (rather than in the sidebar, whose search field holds a text box too); null for a window that isn't a
    /// gallery's.
    /// </summary>
    public static Element? PageOf(Window window) => s_pageHosts.TryGetValue(window, out var host) ? host : null;

    private static void Shell(GalleryState state) =>
        Grid(columns: [GridLength.Pixels(SidebarWidth), Auto, Fill()], content: () =>
        {
            Sidebar(state);
            Separator(Orientation.Vertical, column: 1);
            Grid(column: 2, rows: [Auto, Fill()], content: () =>
            {
                TopBar(state);
                // Each page fills what is left; those taller than it scroll themselves (the list page mustn't: in
                // unlimited height a list makes every row).
                var host = Box(row: 1, content: () => Switch(() => state.Page.Value, page => Catalog.Build(page, state)));
                s_pageHosts.AddOrUpdate(UseWindow(), host);
            });
        });

    /// <summary>
    /// Above the page, in the strip the window's title bar overlays: where the page sits in the catalogue, and the
    /// theme's choice.
    /// </summary>
    private static void TopBar(GalleryState state)
    {
        var window = UseWindow();
        Flex(alignItems: Alignment.Center, spacing: 6, padding: Bind(() => new Thickness(32, MathF.Max(10, window.SafeArea.Top + 4), 16, 4)), content: () =>
        {
            // In a narrow window the group and title end in ellipses before the theme's choice runs out of room.
            Label(() => Catalog.Of(state.Page.Value).Group, style: LabelStyle.Secondary, maxLines: 1, shrink: 1, minWidth: 0);
            Icon(Icons.ChevronRight, size: 12, foreground: Themed(t => t.DisabledForeground));
            Label(() => Catalog.Of(state.Page.Value).Title, fontWeight: 550, maxLines: 1, shrink: 1, minWidth: 0);
            Spacer();
            SegmentedControl(state.Dark, s_themes, itemText: dark => dark ? "Dark" : "Light", itemIcon: dark => dark ? Icons.Moon : Icons.Sun,
                iconsOnly: true, shrink: 0, accessibilityLabel: "Theme");
        });
    }

    /// <summary>
    /// The gallery's name and the pages by group, under a field that finds them by title, group or the controls they
    /// show; a group with none found hides its heading. In a window too short for them all, they scroll. Its tone runs
    /// up behind the window's buttons.
    /// </summary>
    private static void Sidebar(GalleryState state)
    {
        var window = UseWindow();
        Grid(rows: [Auto, Auto, Fill()], background: Themed(t => t.Muted), content: () =>
        {
            Label("Cis Gallery", fontSize: 15, fontWeight: 650, maxLines: 1,
                margin: Bind(() => new Thickness(20, MathF.Max(16, window.SafeArea.Top + 12), 16, 10)));
            SearchBox(state.Search, placeholder: "Find a control", row: 1, margin: new Thickness(12, 0, 12, 8), accessibilityLabel: "Find a control");
            Box(row: 2, content: () =>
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
}
