using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The column on the left: a search box, a tile for each smart list with how many reminders are in it, the lists the
/// user made, and a button that makes another.
/// </summary>
public static class Sidebar
{
    public const float Width = 260;

    public static void Build(ViewState view, int column)
    {
        var window = UseWindow();
        // Below the window's buttons, where the title bar is overlaid.
        Grid(column: column, rows: [Auto, Auto, Fill(), Auto], rowSpacing: 12,
            padding: Bind(() => new Thickness(12, MathF.Max(16, window.SafeArea.Top + 8), 12, 10)),
            background: Themed(Palette.Sidebar), content: () =>
            {
                SearchBox(view.Search, selectAllOnFocus: true, focused: view.Focus.Is(new Focus.SearchBox()), accessibilityLabel: "Search");
                SmartTiles(view, row: 1);
                ScrollView(row: 2, content: () => Lists(view));
                Button(row: 3, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Start, accessibilityLabel: "Add List",
                    onClick: view.AddList, content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
                    {
                        Icon(Icons.Plus, size: 14, verticalAlignment: Alignment.Center);
                        Label("Add List", verticalAlignment: Alignment.Center);
                    }));
            });
    }

    /// <summary>The smart lists as tiles, two to a row: the one shown is filled with its color.</summary>
    private static void SmartTiles(ViewState view, int row)
    {
        var lists = Enum.GetValues<SmartList>();
        Grid(row: row, columns: [Fill(), Fill()], rows: [Auto, Auto, Auto], columnSpacing: 8, rowSpacing: 8, content: () =>
        {
            for (var i = 0; i < lists.Length; i++) SmartTile(view, lists[i], row: i / 2, column: i % 2);
        });
    }

    private static void SmartTile(ViewState view, SmartList list, int row, int column)
    {
        var color = Palette.Of(list);
        var shown = Bind(() => view.IsShowing(list));
        Button(row: row, column: column, style: ButtonStyle.Plain, cornerRadius: 10, accessibilityLabel: list.ToString(), accessibilitySelected: shown,
            background: Themed(t => shown.Value ? color : Palette.Tile(t)), onClick: () => view.Show(list),
            content: () => Grid(columns: [Fill(), Auto], rows: [Auto, Auto], rowSpacing: 6, padding: new Thickness(9, 8, 10, 7), content: () =>
            {
                TodoIcons.Disc(Palette.IconOf(list), 26, disc: Bind(() => shown.Value ? Colors.White : color),
                    glyph: Bind(() => shown.Value ? color : Colors.White), horizontalAlignment: Alignment.Start);
                Label(() => $"{view.Store.Count(list)}", column: 1, fontSize: 22, fontWeight: 700, verticalAlignment: Alignment.Center,
                    foreground: Themed(t => shown.Value ? Colors.White : t.Foreground));
                Label(list.ToString(), row: 1, columnSpan: 2, fontWeight: 600,
                    foreground: Themed(t => shown.Value ? Colors.White : t.SecondaryForeground));
            }));
    }

    /// <summary>
    /// The lists the user made, under their heading: each its icon in its color, its name and how many are left in it.
    /// One stop for Tab, the arrow keys showing another; none is chosen during a search, and showing one ends it.
    /// </summary>
    private static void Lists(ViewState view)
    {
        var chosen = new Binding<Showing?>(() => view.Chosen, showing => view.Show(showing!));
        NavigationList(accessibilityLabel: "My Lists", content: () =>
        {
            NavigationHeader("My Lists");
            For(view.Store.Lists, list =>
                NavigationItem(chosen, new Showing.Custom(list), Bind(() => list.Name.Value), count: Bind<int?>(() => view.Store.Count(list)),
                    content: () => TodoIcons.Disc(TodoIcons.List, 24, disc: Bind(() => Palette.Of(list.Color.Value)))),
                key: list => list.Id);
        });
    }
}
