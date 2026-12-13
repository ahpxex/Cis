using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Tables: list boxes whose rows are cells under column headings that resize their columns and sort the rows.</summary>
public class TableTests
{
    private sealed record FileItem(int Id, string Name, string Kind, long Size);

    private static ReactiveList<FileItem> Files(int count) =>
        new(Enumerable.Range(0, count).Select(i => new FileItem(i, $"File {i:D3}.txt", i % 2 == 0 ? "Text" : "Picture", (i * 37 % 100) + 1)));

    /// <summary>What a selected signal holds while the table has none of its items chosen.</summary>
    private static readonly FileItem s_none = new(-1, "", "", 0);

    private static string SizeText(FileItem file) => $"{file.Size} KB";

    /// <summary>Name (filling the room left, sortable), kind, and size (at its end, sortable): 160, 100 and 80 wide.</summary>
    private static TableColumn<FileItem>[] Columns(Signal<float>? nameWidth = null) =>
    [
        Column<FileItem>("Name", text: f => f.Name, width: nameWidth is null ? 160 : (Binding<float>)nameWidth, fill: true, sortable: true),
        Column<FileItem>("Kind", text: f => f.Kind, width: 100),
        Column<FileItem>("Size", text: SizeText, width: 80, align: Alignment.End, sortable: true),
    ];

    private static Table<FileItem>? s_built;

    /// <summary>A window 400×300 holding, 10 in from its edges, a table 280 tall of 28-tall rows.</summary>
    private static UIHarness Open(ReactiveList<FileItem> files, TableColumn<FileItem>[]? columns = null, Signal<FileItem>? selected = null,
        Signal<TableSort?>? sort = null, float width = 380, bool multiple = false, bool checkFrames = true)
    {
        Binding<TableSort?>? sorted = null;
        if (sort is not null) sorted = sort;
        var ui = new UIHarness(Window("Table", size: new Size(400, 300), content: () => StackPanel(padding: 10, content: () =>
            s_built = Table(files, columns ?? Columns(), selected: selected, sort: sorted, multiple: multiple, rowHeight: 28, width: width, height: 280,
                horizontalAlignment: Alignment.Start, accessibilityLabel: "Files"))), checkFrames: checkFrames);
        ui.Frames();
        return ui;
    }

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var each in Descendants(child)) yield return each;
        }
    }

    /// <summary>The cell in <paramref name="column"/> of the row showing <paramref name="name"/>.</summary>
    private static IAccessibilityNode CellOf(UIHarness ui, string name, int column)
    {
        var row = ui.Driver.Find(name, AccessibilityRole.Text).Parent!.Parent!;
        Assert.Equal(AccessibilityRole.TableRow, row.Role);
        var cells = new List<IAccessibilityNode>();
        row.GetChildren(cells);
        return cells.Single(c => c.ColumnIndex == column);
    }

    private static List<IAccessibilityNode> ChildrenOf(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    /// <summary>The heading's text element of <paramref name="header"/>.</summary>
    private static Label HeadingText(Table<FileItem> table, string header) =>
        Descendants(table).OfType<Label>().Single(l => l.Text == header);

    /// <summary>
    /// A table focused from the keyboard with a row selected, sorted by its size (a column aligned to its end, whose
    /// arrow comes before its heading's text), and one scrolled across, narrower than its columns, many selected and
    /// sorted by name: in each theme at 2×.
    /// </summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Tables_draw_their_headings_rows_and_selection_in_both_themes(string scheme)
    {
        var files = Files(12);
        var theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        using var ui = new UIHarness(Window("Tables", size: new Size(620, 186), theme: theme, content: () =>
            StackPanel(orientation: Orientation.Horizontal, spacing: 12, padding: 12, background: theme.Background, content: () =>
            {
                Card(padding: 0, width: 360, content: () =>
                    Table(files, Columns(), selected: new Signal<FileItem>(files[2]), sort: new Signal<TableSort?>(new TableSort("Size", SortDirection.Ascending)),
                        rowHeight: 28, height: 150, accessibilityLabel: "Focused"));
                Card(padding: 0, width: 220, content: () =>
                    Table(files, Columns(), selection: new ReactiveList<FileItem>([files[1], files[2]]), multiple: true,
                        sort: new Signal<TableSort?>(new TableSort("Name", SortDirection.Descending)), rowHeight: 28, height: 150,
                        accessibilityLabel: "Scrolled"));
            })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Descendants(ui.Window.Content!).OfType<Table<FileItem>>().Single(t => t.AccessibilityLabel == "Scrolled").Offset = new Point(60, 0);
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        Assert.Equal("Focused", ui.Window.FocusedElement?.AccessibilityLabel);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"tables-{scheme}");
    }

    [Fact]
    public void Columns_lie_side_by_side_at_their_widths_the_filling_one_taking_the_room_left_and_headings_over_their_cells()
    {
        var files = Files(30);
        using var ui = Open(files);
        var table = s_built!;
        var left = table.BoundsInWindow.X;
        // 160 + 100 + 80 is 340: the name takes the 40 left of 380.
        Assert.Equal(new Size(380, 30 * 28), table.Extent);
        Assert.Equal(0, table.MaxOffset.X);
        var name = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader);
        var kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        var size = ui.Driver.Find("Size", AccessibilityRole.ColumnHeader);
        Assert.Equal((left, 200f), (name.Bounds.X, name.Bounds.Width));
        Assert.Equal((left + 200, 100f), (kind.Bounds.X, kind.Bounds.Width));
        Assert.Equal((left + 300, 80f), (size.Bounds.X, size.Bounds.Width));
        // Each cell lies under its heading, its text where the heading's is.
        foreach (var (header, column) in new[] { (name, 0), (kind, 1), (size, 2) })
        {
            var cell = CellOf(ui, "File 004.txt", column);
            Assert.Equal((header.Bounds.X, header.Bounds.Width), (cell.Bounds.X, cell.Bounds.Width));
        }
        Rect TextIn(int column) => Assert.Single(ChildrenOf(CellOf(ui, "File 004.txt", column))).Bounds;
        Assert.Equal(HeadingText(table, "Name").BoundsInWindow.X, TextIn(0).X);
        Assert.Equal(HeadingText(table, "Kind").BoundsInWindow.X, TextIn(1).X);
        // At the end of the size column, both.
        Assert.Equal(HeadingText(table, "Size").BoundsInWindow.Right, TextIn(2).Right, 0.5f);
        // The rows are under the headings.
        Assert.True(CellOf(ui, "File 000.txt", 0).Bounds.Y >= name.Bounds.Bottom);
    }

    [Fact]
    public void Columns_wider_than_the_table_scroll_across_the_headings_with_the_rows_and_not_down()
    {
        var files = Files(100);
        using var ui = Open(files, width: 250);
        var table = s_built!;
        var left = table.BoundsInWindow.X;
        Assert.Equal(340, table.Extent.Width);
        Assert.Equal(90, table.MaxOffset.X);
        table.ScrollBy(70, 200);
        ui.Frames();
        var kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        Assert.Equal(left + 160 - 70, kind.Bounds.X);
        // Scrolled down, the headings stay at the top.
        Assert.Equal(table.BoundsInWindow.Y, kind.Bounds.Y);
        var row = ui.Driver.FindAll(null, AccessibilityRole.TableRow).OrderBy(r => r.ItemIndex).First();
        var cells = ChildrenOf(row);
        Assert.Equal(kind.Bounds.X, cells[1].Bounds.X);
        // Left and Right in the rows scroll across.
        table.Focus();
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal(90, table.Offset.X);
        Assert.False(ui.Press(Key.ArrowRight));
        Assert.True(ui.Press(Key.ArrowLeft));
        Assert.Equal(90 - Scroller.LineHeight, table.Offset.X);
    }

    [Fact]
    public void Dragging_the_divider_after_a_heading_resizes_its_column_and_every_cell_follows()
    {
        var files = Files(30);
        var nameWidth = new Signal<float>(160);
        using var ui = Open(files, Columns(nameWidth));
        var table = s_built!;
        var left = table.BoundsInWindow.X;
        var kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        var divider = new Point(kind.Bounds.Right, kind.Bounds.Y + (kind.Bounds.Height / 2));
        // Over the divider, the pointer says it resizes.
        ui.Driver.MoveTo(divider);
        Assert.Equal(PointerCursor.ResizeLeftRight, ui.View.Cursor);

        // Kind 100 → 130: the name, filling, gives up the 30 it took over its width, and the rows stay as wide.
        ui.Driver.Drag(divider, new Point(divider.X + 30, divider.Y));
        ui.Frames();
        var kindColumn = table.TableColumns[1];
        Assert.Equal(130, kindColumn.Width);
        Assert.Equal(380, table.Extent.Width);
        var name = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader);
        Assert.Equal(170, name.Bounds.Width);
        foreach (var file in new[] { "File 000.txt", "File 005.txt" })
        {
            Assert.Equal((left + 170, 130f), (CellOf(ui, file, 1).Bounds.X, CellOf(ui, file, 1).Bounds.Width));
            Assert.Equal(left + 300, CellOf(ui, file, 2).Bounds.X);
        }

        // Narrower than its least width, it stops there.
        kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        divider = new Point(kind.Bounds.Right, divider.Y);
        ui.Driver.Drag(divider, new Point(divider.X - 200, divider.Y));
        ui.Frames();
        Assert.Equal(TableColumn<FileItem>.DefaultMinWidth, kindColumn.Width);

        // The name's divider: it widens from what it shows (the room it fills first), and the width signal follows.
        name = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader);
        Assert.Equal(380 - 40 - 80, name.Bounds.Width);
        var nameDivider = new Point(name.Bounds.Right, divider.Y);
        ui.Driver.Drag(nameDivider, new Point(nameDivider.X + 50, divider.Y));
        ui.Frames();
        Assert.Equal(310, table.TableColumns[0].Width);
        Assert.Equal(310, nameWidth.Value);
        Assert.Equal(310 + 40 + 80, table.Extent.Width);
        Assert.Equal(left + 310, CellOf(ui, "File 000.txt", 1).Bounds.X);
        // And the app's width shows.
        nameWidth.Value = 150;
        ui.Frames();
        Assert.Equal(150, table.TableColumns[0].Width);
        Assert.Equal(380 - 40 - 80, ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds.Width);

        // A drag cancelled puts the width back.
        kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        divider = new Point(kind.Bounds.Right, divider.Y);
        ui.Driver.Down(divider);
        ui.Driver.MoveTo(new Point(divider.X + 25, divider.Y));
        Assert.Equal(TableColumn<FileItem>.DefaultMinWidth + 25, kindColumn.Width);
        ui.View.SendPointer(new PointerEvent(PointerEventKind.Cancel, PointerType.Mouse, 1, new Point(divider.X + 25, divider.Y), PointerButtons.None,
            PointerButtons.None, KeyModifiers.None, 0, TimeSpan.Zero, 0));
        ui.Frames();
        Assert.Equal(TableColumn<FileItem>.DefaultMinWidth, kindColumn.Width);
    }

    /// <summary>
    /// With two columns filling, each shows half the room left; dragged or stepped, a column shows just as much wider
    /// or narrower as the pointer moved or the step, the other filling column taking up the difference until no room
    /// is left (the first column's edge follows the pointer).
    /// </summary>
    [Fact]
    public void With_two_columns_filling_a_dragged_or_stepped_column_shows_as_much_wider_as_the_pointer_moved_or_the_step()
    {
        var files = Files(10);
        TableColumn<FileItem>[] columns =
        [
            Column<FileItem>("Name", text: f => f.Name, width: 100, fill: true),
            Column<FileItem>("Kind", text: f => f.Kind, width: 60, fill: true),
            Column<FileItem>("Size", text: SizeText, width: 80, align: Alignment.End),
        ];
        using var ui = Open(files, columns);
        var table = s_built!;
        // 380 - 240 = 140 left: 70 each.
        var name = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds;
        Assert.Equal(170, name.Width);
        foreach (var moved in new[] { 10f, -30f, 25f, 100f, 200f })
        {
            name = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds;
            var edge = new Point(name.Right, name.Y + (name.Height / 2));
            ui.Driver.Drag(edge, new Point(edge.X + moved, edge.Y));
            ui.Frames();
            var after = ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds;
            // Wider than the room, the name's edge goes past the table's, which scrolls across.
            Assert.Equal(name.Right + moved, after.Right, 0.01f);
            Assert.Equal(after.Width, CellOf(ui, "File 000.txt", 0).Bounds.Width, 0.01f);
        }
        Assert.Equal(170 + 10 - 30 + 25 + 100 + 200, table.TableColumns[0].Width, 0.01f);

        // Back to sharing room, then the keyboard: Option with Right on the kind heading shows it a step wider, the name
        // (filling before it) giving up the step, and Left narrower.
        table.TableColumns[0].Width = 100;
        ui.Frames();
        table.Focus();
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal("Kind", ui.Driver.Focused()?.Label);
        Assert.Equal(130, ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader).Bounds.Width, 0.01f);
        Assert.True(ui.Press(Key.ArrowRight, KeyModifiers.Alt));
        ui.Frames();
        Assert.Equal(130 + Step, ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader).Bounds.Width, 0.01f);
        Assert.Equal(170 - Step, ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds.Width, 0.01f);
        Assert.True(ui.Press(Key.ArrowLeft, KeyModifiers.Alt));
        Assert.True(ui.Press(Key.ArrowLeft, KeyModifiers.Alt));
        ui.Frames();
        Assert.Equal(130 - Step, ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader).Bounds.Width, 0.01f);
        Assert.Equal(170 + Step, ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).Bounds.Width, 0.01f);
    }

    /// <summary>How far Option with an arrow changes a column's width.</summary>
    private const float Step = 10;

    [Fact]
    public void Pressing_a_sortable_heading_sorts_by_it_one_way_then_the_other_and_the_app_reorders_keeping_the_selection()
    {
        var files = Files(20);
        var sort = new Signal<TableSort?>(null);
        var selected = new Signal<FileItem>(s_none);
        // The app sorts the items as the table says.
        var app = new Effect(() =>
        {
            if (sort.Value is not { } by) return;
            IEnumerable<FileItem> sorted = by.Column == "Size" ? files.Peek().OrderBy(f => f.Size).ThenBy(f => f.Id) : files.Peek().OrderBy(f => f.Name);
            if (by.Direction == SortDirection.Descending) sorted = sorted.Reverse();
            files.Reset([.. sorted]);
        });
        using var _ = app;
        using var ui = Open(files, selected: selected, sort: sort);
        var table = s_built!;
        ui.Driver.Click(CellOf(ui, "File 003.txt", 0));
        Assert.Equal(files.Peek()[3], selected.Value);

        ui.Driver.Click("Size", AccessibilityRole.ColumnHeader);
        ui.Frames();
        Assert.Equal(new TableSort("Size", SortDirection.Ascending), sort.Value);
        Assert.Equal(AccessibilitySortDirection.Ascending, ui.Driver.Find("Size", AccessibilityRole.ColumnHeader).SortDirection);
        Assert.Equal(files.Peek().OrderBy(f => f.Size).ThenBy(f => f.Id).Select(f => f.Id), files.Peek().Select(f => f.Id));
        // The selection is kept by item through the reorder.
        Assert.Equal(3, selected.Value!.Id);
        Assert.Equal([3], table.SelectedItems.Select(f => f.Id));

        ui.Driver.Click("Size", AccessibilityRole.ColumnHeader);
        ui.Frames();
        Assert.Equal(new TableSort("Size", SortDirection.Descending), sort.Value);
        Assert.Equal(AccessibilitySortDirection.Descending, ui.Driver.Find("Size", AccessibilityRole.ColumnHeader).SortDirection);
        Assert.Equal(3, table.SelectedItems.Single().Id);

        // Another column: ascending by it, and the size heading shows no sort.
        ui.Driver.Click("Name", AccessibilityRole.ColumnHeader);
        ui.Frames();
        Assert.Equal(new TableSort("Name", SortDirection.Ascending), sort.Value);
        Assert.Equal(AccessibilitySortDirection.None, ui.Driver.Find("Size", AccessibilityRole.ColumnHeader).SortDirection);
        // A heading that doesn't sort does nothing pressed, and offers no press.
        var kind = ui.Driver.Find("Kind", AccessibilityRole.ColumnHeader);
        Assert.False(kind.Actions.HasFlag(AccessibilityActions.Press));
        ui.Driver.Click(kind);
        Assert.Equal(new TableSort("Name", SortDirection.Ascending), sort.Value);
        // The app's sort shows; one naming no column is refused.
        sort.Value = new TableSort("Size", SortDirection.Ascending);
        ui.Frames();
        Assert.Equal(AccessibilitySortDirection.Ascending, ui.Driver.Find("Size", AccessibilityRole.ColumnHeader).SortDirection);
        Assert.Equal(AccessibilitySortDirection.None, ui.Driver.Find("Name", AccessibilityRole.ColumnHeader).SortDirection);
        Assert.Throws<ArgumentException>(() => table.Sort = new TableSort("Date", SortDirection.Ascending));
        // Pressing a heading left the keyboard in the rows, where the press on a row put it.
        Assert.Same(table, ui.Window.FocusedElement);
    }

    [Fact]
    public void The_headings_are_a_stop_for_Tab_after_the_rows_moved_among_with_the_arrows_that_sort_resize_and_go_down_to_the_rows()
    {
        var files = Files(20);
        var sort = new Signal<TableSort?>(null);
        var selected = new Signal<FileItem>(s_none);
        using var ui = new UIHarness(Window("Table", size: new Size(400, 380), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Button("Before");
            s_built = Table(files, Columns(), selected: selected, sort: sort, rowHeight: 28, width: 380, height: 260, accessibilityLabel: "Files");
            Button("After");
        })));
        ui.Frames();
        var table = s_built!;
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(table, ui.Window.FocusedElement);
        Assert.Equal(AccessibilityRole.Table, ui.Driver.Focused()?.Role);
        // Then the headings, the first of them, read as what has focus.
        Assert.True(ui.Press(Key.Tab));
        Assert.Equal("Name", ui.Driver.Focused()?.Label);
        Assert.Equal(AccessibilityRole.ColumnHeader, ui.Driver.Focused()?.Role);
        Assert.True(ui.Press(Key.Tab));
        Assert.Equal("After", ui.Driver.Focused()?.Label);
        Assert.True(ui.Press(Key.Tab, KeyModifiers.Shift));
        Assert.Equal("Name", ui.Driver.Focused()?.Label);

        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal("Kind", ui.Driver.Focused()?.Label);
        Assert.True(ui.Press(Key.End));
        Assert.Equal("Size", ui.Driver.Focused()?.Label);
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal("Size", ui.Driver.Focused()?.Label);
        Assert.True(ui.Press(Key.Space));
        Assert.Equal(new TableSort("Size", SortDirection.Ascending), sort.Value);
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(new TableSort("Size", SortDirection.Descending), sort.Value);
        // Option with Left and Right narrows and widens the column.
        Assert.True(ui.Press(Key.ArrowRight, KeyModifiers.Alt));
        Assert.Equal(90, table.TableColumns[2].Width);
        Assert.True(ui.Press(Key.ArrowLeft, KeyModifiers.Alt));
        Assert.True(ui.Press(Key.ArrowLeft, KeyModifiers.Alt));
        Assert.Equal(70, table.TableColumns[2].Width);
        // The stop stays where it was left: Shift+Tab back to the rows, Tab again to the size heading.
        Assert.True(ui.Press(Key.Tab, KeyModifiers.Shift));
        Assert.Same(table, ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.Tab));
        Assert.Equal("Size", ui.Driver.Focused()?.Label);
        Assert.True(ui.Press(Key.Home));
        Assert.Equal("Name", ui.Driver.Focused()?.Label);

        // Down goes to the rows; Up from the first row comes back.
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Same(table, ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Equal(files.Peek()[0], selected.Value);
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Equal(files.Peek()[1], selected.Value);
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.Equal(files.Peek()[0], selected.Value);
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.Equal("Name", ui.Driver.Focused()?.Label);
        Assert.Equal(files.Peek()[0], selected.Value);
    }

    [Fact]
    public void It_reads_as_a_table_of_column_headers_then_rows_of_cells_each_knowing_its_column()
    {
        var files = Files(50);
        var selected = new Signal<FileItem>(s_none);
        using var ui = Open(files, selected: selected, sort: new Signal<TableSort?>(new TableSort("Name", SortDirection.Descending)));
        var table = ui.Driver.Find("Files", AccessibilityRole.Table);
        Assert.Equal(50, table.ItemCount);
        Assert.Equal(3, table.ColumnCount);
        var children = ChildrenOf(table);
        Assert.Equal(["Name", "Kind", "Size"], children.Take(3).Select(c => c.Label));
        Assert.All(children.Take(3), (c, i) =>
        {
            Assert.Equal(AccessibilityRole.ColumnHeader, c.Role);
            Assert.Equal(i, c.ColumnIndex);
        });
        Assert.Equal(AccessibilitySortDirection.Descending, children[0].SortDirection);
        var rows = children.Skip(3).ToList();
        Assert.All(rows, r => Assert.Equal(AccessibilityRole.TableRow, r.Role));
        Assert.Equal(Enumerable.Range(0, rows.Count), rows.Select(r => r.ItemIndex).Order());
        var cells = ChildrenOf(rows.Single(r => r.ItemIndex == 7));
        Assert.Equal([0, 1, 2], cells.Select(c => c.ColumnIndex));
        Assert.All(cells, c => Assert.Equal(AccessibilityRole.Cell, c.Role));
        Assert.Equal(["File 007.txt", "Picture", "60 KB"], cells.Select(c => Assert.Single(ChildrenOf(c)).Label));

        // A row pressed by assistive technology is selected; a heading pressed sorts.
        Assert.True(rows.Single(r => r.ItemIndex == 4).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(4, selected.Value!.Id);
        Assert.True(ChildrenOf(table).First(r => r.ItemIndex == 4).States.HasFlag(AccessibilityStates.Selected));
        Assert.True(children[0].Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(AccessibilitySortDirection.Ascending, children[0].SortDirection);
    }

    [Fact]
    public void Cells_made_by_the_app_show_what_it_builds_and_text_cells_follow_their_item()
    {
        var files = Files(5);
        TableColumn<FileItem>[] columns =
        [
            Column<FileItem>("Done", template: item => CheckBox(false, accessibilityLabel: $"Done {item.Peek().Id}"), width: 60),
            Column<FileItem>("Name", text: f => f.Name, width: 200),
        ];
        using var ui = Open(files, columns);
        var check = ui.Driver.Find("Done 2", AccessibilityRole.CheckBox);
        Assert.Equal(AccessibilityRole.Cell, check.Parent?.Role);
        Assert.Equal(0, check.Parent?.ColumnIndex);
        files[2] = files[2] with { Name = "Renamed.txt" };
        ui.Frames();
        Assert.True(ui.Driver.Has("Renamed.txt", AccessibilityRole.Text));
    }

    [Fact]
    public void A_table_is_made_of_one_column_or_more_with_their_own_keys_each_in_one_table()
    {
        var files = Files(3);
        Assert.Throws<ArgumentException>(() => new Table<FileItem>(files, []));
        Assert.Throws<ArgumentException>(() => new Table<FileItem>(files,
            [new TableColumn<FileItem>("Name", f => f.Name), new TableColumn<FileItem>("Name", f => f.Kind)]));
        var shared = new TableColumn<FileItem>("Name", f => f.Name);
        using var table = new Table<FileItem>(files, [shared]);
        Assert.Throws<ArgumentException>(() => new Table<FileItem>(files, [shared]));
        Assert.Throws<ArgumentOutOfRangeException>(() => shared.Width = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableColumn<FileItem>("Name", f => f.Name) { Alignment = Alignment.Stretch });
        Assert.Throws<ArgumentException>(() => Column<FileItem>("Name"));
        // Its least width holds whatever width is given.
        var narrow = new TableColumn<FileItem>("Kind", f => f.Kind) { Width = 10, MinWidth = 30 };
        Assert.Equal(30, narrow.Width);
        // Disposed, the table lets go of its columns.
        table.Dispose();
        using var again = new Table<FileItem>(files, [shared]);
    }

    /// <summary>Scrolling down and across a table with rows selected, and resizing a column, allocate nothing.</summary>
    [Fact]
    public void Scrolling_and_resizing_a_column_allocate_nothing()
    {
        var files = Files(10_000);
        TableColumn<FileItem>[] columns =
        [
            Column<FileItem>("A", template: _ => Box(width: 20, height: 16), width: 200),
            Column<FileItem>("B", template: _ => Box(width: 20, height: 16), width: 200, fill: true),
            Column<FileItem>("C", template: _ => Box(width: 20, height: 16), width: 120),
        ];
        using var ui = Open(files, columns, width: 300, multiple: true, checkFrames: false);
        var table = s_built!;
        table.SetSelection(files.Peek().Where(f => f.Id % 3 == 0));
        ui.Frames();
        void Scroll()
        {
            for (var i = 0; i < 120; i++)
            {
                table.ScrollBy(i % 2 == 0 ? 11 : -7, i % 2 == 0 ? 47 : -13);
                ui.Platform.RenderFrames();
            }
        }
        void Resize()
        {
            for (var i = 0; i < 60; i++)
            {
                table.TableColumns[0].Width = 200 + (i % 10);
                ui.Platform.RenderFrames();
            }
        }
        Scroll();
        Resize();
        Assert.Equal(0, Allocations.Measure(Scroll));
        Assert.Equal(0, Allocations.Measure(Resize));
    }
}
