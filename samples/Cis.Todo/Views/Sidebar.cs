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
        Grid(column: column, rows: [Auto, Auto, Auto, Fill(), Auto], rowSpacing: 12,
            padding: Bind(() => new Thickness(12, MathF.Max(16, window.SafeArea.Top + 8), 12, 10)),
            background: Themed(Palette.Sidebar), content: () =>
            {
                SearchBox(view);
                SmartTiles(view, row: 1);
                Label("My Lists", row: 2, fontSize: 12, fontWeight: 600, margin: new Thickness(6, 6, 0, 0), foreground: Themed(Palette.Secondary));
                ScrollView(row: 3, content: () => StackPanel(spacing: 2, content: () =>
                    For(view.Store.Lists, list => ListRow(view, list), key: list => list.Id)));
                Button(row: 4, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Start, accessibilityLabel: "Add List",
                    onClick: view.AddList, content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
                    {
                        Icon(Icons.Plus, size: 14, verticalAlignment: Alignment.Center);
                        Label("Add List", verticalAlignment: Alignment.Center);
                    }));
            });
    }

    /// <summary>The search box: what is typed in it filters every list at once; Escape clears it.</summary>
    private static void SearchBox(ViewState view)
    {
        Grid(columns: [Auto, Fill()], columnSpacing: 6, padding: new Thickness(8, 5), cornerRadius: 7, background: Themed(Palette.Tile), content: () =>
        {
            Icon(Icons.Search, size: 14, foreground: Themed(Palette.Secondary), verticalAlignment: Alignment.Center);
            TextBox(view.Search, placeholder: "Search", style: TextBoxStyle.Plain, column: 1, selectAllOnFocus: true,
                focused: view.Focus.Is(new Focus.SearchBox()), onCancel: () => view.Search.Value = "", accessibilityLabel: "Search");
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

    /// <summary>A list the user made: its icon in its color, its name and how many are left in it.</summary>
    private static void ListRow(ViewState view, ReminderList list)
    {
        var shown = Bind(() => view.IsShowing(list));
        Button(style: ButtonStyle.Plain, cornerRadius: 7, accessibilityLabel: list.Name, accessibilitySelected: shown,
            background: Themed(t => shown.Value ? Palette.SidebarSelection(t) : Colors.Transparent), onClick: () => view.Show(list),
            content: () => Grid(columns: [Auto, Fill(), Auto], columnSpacing: 8, padding: new Thickness(6, 5, 8, 5), content: () =>
            {
                TodoIcons.Disc(TodoIcons.List, 24, disc: Bind(() => Palette.Of(list.Color.Value)));
                Label(() => list.Name.Value, column: 1, verticalAlignment: Alignment.Center, foreground: Themed(t => t.Foreground));
                Label(() => $"{view.Store.Count(list)}", column: 2, verticalAlignment: Alignment.Center, foreground: Themed(Palette.Secondary));
            }));
    }
}
