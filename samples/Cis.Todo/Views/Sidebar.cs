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

    public static void Build(TodoView view, int column)
    {
        var theme = UseTheme();
        var window = UseWindow();
        // Below the window's buttons, where the title bar is overlaid.
        Grid(column: column, rows: [Auto, Auto, Auto, Fill(), Auto], rowSpacing: 12,
            padding: Bind(() => new Thickness(12, MathF.Max(16, window.SafeArea.Top + 8), 12, 10)),
            background: Bind(() => Palette.Sidebar(theme.Value)), content: () =>
            {
                SearchBox(view);
                SmartTiles(view, row: 1);
                Label("My Lists", row: 2, fontSize: 12, fontWeight: 600, margin: new Thickness(6, 6, 0, 0),
                    foreground: Bind(() => theme.Value.SecondaryForeground));
                ScrollView(row: 3, content: () =>
                    StackPanel(spacing: 2, content: () =>
                        For(() => view.Store.Lists.Value, list => ListRow(view, list), key: list => list.Id)));
                Button(row: 4, style: ButtonStyle.Borderless, horizontalAlignment: Alignment.Start, accessibilityLabel: "Add List",
                    onClick: () =>
                    {
                        var list = view.Store.AddList("New List");
                        view.Show(new Showing.Custom(list), renameList: true);
                    },
                    content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
                    {
                        Icons.Draw(Icon.Plus, 14);
                        Label("Add List", verticalAlignment: Alignment.Center);
                    }));
            });
    }

    /// <summary>The search box: what is typed in it filters every list at once; Escape clears it.</summary>
    private static void SearchBox(TodoView view)
    {
        var theme = UseTheme();
        Grid(columns: [Auto, Fill()], columnSpacing: 6, padding: new Thickness(8, 5), cornerRadius: 7,
            background: Bind(() => Palette.Tile(theme.Value)), content: () =>
            {
                Icons.Draw(Icon.Search, 14, () => theme.Value.SecondaryForeground);
                var box = TextBox(view.Search, placeholder: "Search", style: TextBoxStyle.Plain, column: 1,
                    onCancel: () => view.Search.Value = "", accessibilityLabel: "Search");
                view.SearchBox = box;
            });
    }

    /// <summary>The smart lists as tiles, two to a row: the one shown is filled with its color.</summary>
    private static void SmartTiles(TodoView view, int row)
    {
        var lists = Enum.GetValues<SmartList>();
        Grid(row: row, columns: [Fill(), Fill()], rows: [Auto, Auto, Auto], columnSpacing: 8, rowSpacing: 8, content: () =>
        {
            for (var i = 0; i < lists.Length; i++) SmartTile(view, lists[i], row: i / 2, column: i % 2);
        });
    }

    private static void SmartTile(TodoView view, SmartList list, int row, int column)
    {
        var theme = UseTheme();
        var color = Palette.Of(list);
        var shown = Bind(() => !view.IsSearching && view.Shown.Value is Showing.Smart smart && smart.List == list);
        Button(row: row, column: column, style: ButtonStyle.Plain, cornerRadius: 10, accessibilityLabel: Palette.NameOf(list),
            background: Bind(() => shown.Value ? color : Palette.Tile(theme.Value)),
            onClick: () => view.Show(new Showing.Smart(list)),
            content: () => Grid(columns: [Fill(), Auto], rows: [Auto, Auto], rowSpacing: 6, padding: new Thickness(9, 8, 10, 7), content: () =>
            {
                Icons.Disc(Palette.IconOf(list), 26, disc: () => shown.Value ? Colors.White : color,
                    glyph: () => shown.Value ? color : Colors.White, horizontalAlignment: Alignment.Start);
                Label(() => view.Store.Count(list).ToString(System.Globalization.CultureInfo.InvariantCulture), column: 1,
                    fontSize: 22, fontWeight: 700, verticalAlignment: Alignment.Center,
                    foreground: Bind(() => shown.Value ? Colors.White : theme.Value.Foreground));
                Label(Palette.NameOf(list), row: 1, columnSpan: 2, fontWeight: 600,
                    foreground: Bind(() => shown.Value ? Colors.White : theme.Value.SecondaryForeground));
            }));
    }

    /// <summary>A list the user made: its icon in its color, its name and how many are left in it.</summary>
    private static void ListRow(TodoView view, ReminderList list)
    {
        var theme = UseTheme();
        var shown = Bind(() => !view.IsSearching && view.Shown.Value is Showing.Custom custom && custom.List == list);
        Button(style: ButtonStyle.Plain, cornerRadius: 7, accessibilityLabel: Bind(() => list.Name.Value),
            background: Bind(() => shown.Value ? Palette.SidebarSelection(theme.Value) : Colors.Transparent),
            onClick: () => view.Show(new Showing.Custom(list)),
            content: () => Grid(columns: [Auto, Fill(), Auto], columnSpacing: 8, padding: new Thickness(6, 5, 8, 5), content: () =>
            {
                Icons.Disc(Icon.List, 24, disc: () => Palette.Of(list.Color.Value));
                Label(() => list.Name.Value, column: 1, verticalAlignment: Alignment.Center,
                    foreground: Bind(() => theme.Value.Foreground));
                Label(() => view.Store.Count(list).ToString(System.Globalization.CultureInfo.InvariantCulture), column: 2,
                    verticalAlignment: Alignment.Center, foreground: Bind(() => theme.Value.SecondaryForeground));
            }));
    }
}
