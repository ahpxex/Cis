namespace Cis.UI.Tests;

/// <summary>How a grid sizes its rows and columns and places children in their cells.</summary>
public class GridTests
{
    private static TestBox Box(float width, float height) => new(width, height);

    private static (UIHarness Ui, Grid Grid) Open(Grid grid, Size size)
    {
        var ui = new UIHarness(grid, size);
        ui.Frames();
        return (ui, grid);
    }

    [Fact]
    public void Fixed_auto_and_star_columns_share_the_width_and_children_fill_their_cells()
    {
        var fixedCell = Box(5, 5);
        var autoCell = Box(30, 5);
        var star1 = Box(5, 5);
        var star2 = Box(5, 5);
        var grid = new Grid
        {
            Columns = [40, GridLength.Auto, GridLength.Fill(), GridLength.Fill(2)],
            ColumnSpacing = 10,
        };
        grid.Add(fixedCell, 0, 0);
        grid.Add(autoCell, 0, 1);
        grid.Add(star1, 0, 2);
        grid.Add(star2, 0, 3);
        var (ui, _) = Open(grid, new Size(200, 50));
        using var _ = ui;

        // 200 - 40 - 30 - 3 * 10 = 100 left: 1/3 and 2/3 of it.
        Assert.Equal(new Rect(0, 0, 40, 50), fixedCell.Bounds);
        Assert.Equal(new Rect(50, 0, 30, 50), autoCell.Bounds);
        Assert.Equal(33, star1.Bounds.X + star1.Bounds.Width - 90, 0);
        Assert.Equal(90, star1.Bounds.X);
        Assert.Equal(200, star2.Bounds.Right);
        Assert.InRange(star2.Bounds.Width, 66, 67);
    }

    [Fact]
    public void Rows_size_the_same_way_and_a_child_spanning_auto_tracks_spreads_what_it_needs_over_them()
    {
        var top = Box(10, 20);
        var wide = Box(100, 10);
        var tall = Box(10, 60);
        var grid = new Grid
        {
            Rows = [GridLength.Auto, GridLength.Auto, GridLength.Fill()],
            Columns = [GridLength.Auto, GridLength.Auto],
        };
        grid.Add(top, 0, 0);
        grid.Add(wide, 1, 0, columnSpan: 2);
        grid.Add(tall, 0, 1, rowSpan: 2);
        grid.HorizontalAlignment = Alignment.Start;
        var (ui, _) = Open(grid, new Size(300, 200));
        using var _ = ui;

        // Columns 0 and 1 are 10 each for the top and tall children; the wide child needs 100 over both, so each
        // grows by 40.
        Assert.Equal(new Rect(0, 0, 50, 35), top.Bounds);
        // Rows 0 and 1 are 20 and 10 for the top and wide children; the tall one needs 60 over both: 15 more each.
        Assert.Equal(new Rect(50, 0, 50, 60), tall.Bounds);
        Assert.Equal(new Rect(0, 35, 100, 25), wide.Bounds);
        Assert.Equal(100, grid.DesiredSize.Width);
    }

    [Fact]
    public void With_unlimited_space_star_tracks_are_sized_to_their_content()
    {
        var a = Box(30, 10);
        var b = Box(50, 10);
        var grid = new Grid { Columns = [GridLength.Fill(), GridLength.Fill()] };
        grid.Add(a, 0, 0);
        grid.Add(b, 0, 1);
        grid.Measure(new Size(float.PositiveInfinity, 100));
        Assert.Equal(new Size(80, 10), grid.DesiredSize);
    }

    [Fact]
    public void A_wrapping_label_in_a_star_column_sizes_its_auto_row_by_the_width_it_gets()
    {
        var label = new Label("Text in a narrow star column wraps onto several lines, and its row grows to hold them.");
        var below = Box(10, 10);
        var grid = new Grid { Columns = [100, GridLength.Fill()], Rows = [GridLength.Auto, GridLength.Auto] };
        grid.Add(label, 0, 1);
        grid.Add(below, 1, 1);
        grid.VerticalAlignment = Alignment.Start;
        var (ui, _) = Open(grid, new Size(220, 300));
        using var _ = ui;

        Assert.True(label.Layout!.Lines.Length > 2);
        Assert.Equal(120, label.Bounds.Width);
        Assert.Equal(label.Bounds.Bottom, below.Bounds.Y);
        Assert.Equal(label.DesiredSize.Height, label.Bounds.Height);
    }

    [Fact]
    public void A_child_in_a_star_row_that_widens_an_auto_column_narrows_the_star_columns_before_they_are_measured_for_good()
    {
        // The wide box is in a star row, so it is measured with the star children, and only then widens its auto
        // column: the label beside it must be measured again in what is left.
        var wide = Box(120, 10);
        var label = new Label("Words that wrap differently at different widths.");
        var grid = new Grid { Columns = [GridLength.Auto, GridLength.Fill()], Rows = [GridLength.Fill()] };
        grid.Add(wide, 0, 0);
        grid.Add(label, 0, 1);
        var (ui, _) = Open(grid, new Size(250, 200));
        using var _ = ui;
        Assert.Equal(130, label.Bounds.Width);
        Assert.True(label.DesiredSize.Width <= label.Bounds.Width, $"{label.DesiredSize} in {label.Bounds}");
    }

    [Fact]
    public void Cells_follow_their_children_as_others_are_inserted_and_removed_and_can_be_moved()
    {
        var a = Box(10, 10);
        var b = Box(10, 10);
        var c = Box(10, 10);
        var grid = new Grid { { a, 0, 0 }, { b, 1, 1 }, { c, 2, 0, 1, 2 } };
        grid.Rows = [20, 20, 20];
        grid.Columns = [30, 30];
        Assert.Equal(new GridCell(1, 1), grid.GetCell(b));
        grid.Remove(a);
        Assert.Equal(new GridCell(1, 1), grid.GetCell(b));
        Assert.Equal(new GridCell(2, 0, 1, 2), grid.GetCell(c));
        grid.Insert(0, a);
        Assert.Equal(new GridCell(0, 0), grid.GetCell(a));
        Assert.Equal(new GridCell(1, 1), grid.GetCell(b));

        var (ui, _) = Open(grid, new Size(100, 100));
        using var _ = ui;
        Assert.Equal(new Rect(30, 20, 30, 20), b.Bounds);
        grid.SetCell(b, 0, 0);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 30, 20), b.Bounds);
        // Past the last row or column: in the last.
        grid.SetCell(b, 9, 9);
        ui.Frames();
        Assert.Equal(new Rect(30, 40, 30, 20), b.Bounds);
        Assert.Throws<ArgumentException>(() => grid.SetCell(Box(1, 1), 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.SetCell(b, 0, 0, rowSpan: 0));
    }

    [Fact]
    public void A_grid_with_no_tracks_has_one_star_cell_and_hidden_children_take_no_space()
    {
        var hidden = Box(500, 500);
        hidden.IsVisible = false;
        var shown = Box(10, 10);
        var grid = new Grid { Columns = [GridLength.Auto, GridLength.Auto], ColumnSpacing = 5 };
        grid.Add(hidden, 0, 0);
        grid.Add(shown, 0, 1);
        grid.HorizontalAlignment = Alignment.Start;
        var (ui, _) = Open(grid, new Size(100, 100));
        using var _ = ui;
        Assert.Equal(15, grid.DesiredSize.Width);

        var single = new Grid { Box(10, 10) };
        single.Measure(new Size(50, 50));
        single.Arrange(new Rect(0, 0, 50, 50));
        Assert.Equal(new Rect(0, 0, 50, 50), single.GetChild(0).Bounds);
    }

    [Fact]
    public void A_grid_spanning_a_fill_and_an_auto_column_fills_the_span_and_shares_its_own_fill()
    {
        var left = Box(20, 10);
        var right = Box(30, 10);
        var inner = new Grid { Columns = [GridLength.Auto, GridLength.Fill(), GridLength.Auto] };
        inner.Add(left, 0, 0);
        inner.Add(right, 0, 2);
        var count = Box(15, 10);
        var grid = new Grid { Columns = [GridLength.Fill(), GridLength.Auto], Rows = [GridLength.Auto, GridLength.Auto] };
        grid.Add(count, 0, 1);
        grid.Add(inner, 1, 0, columnSpan: 2);
        var (ui, _) = Open(grid, new Size(200, 50));
        using var _ = ui;

        Assert.Equal(new Rect(0, 10, 200, 10), inner.Bounds);
        Assert.Equal(new Rect(0, 0, 20, 10), left.Bounds);
        Assert.Equal(new Rect(170, 0, 30, 10), right.Bounds);
    }

    /// <summary>
    /// A child spanning a fill row and an auto row below it, as a side panel beside a page and its footer: measured in
    /// the height those rows have, so a scroll view there scrolls, and the auto row keeps the size its own child asks for.
    /// </summary>
    [Fact]
    public void A_child_spanning_a_fill_row_and_an_auto_row_is_given_their_height_and_leaves_the_auto_row_be()
    {
        var side = new ScrollView(Box(50, 300));
        var footer = Box(10, 20);
        var grid = new Grid { Rows = [GridLength.Fill(), GridLength.Auto], Columns = [GridLength.Auto, GridLength.Fill()] };
        grid.Add(side, 0, 0, rowSpan: 2);
        grid.Add(footer, 1, 1);
        var (ui, _) = Open(grid, new Size(200, 100));
        using var _ = ui;

        Assert.Equal(new Rect(0, 0, 50, 100), side.Bounds);
        Assert.Equal(new Rect(50, 80, 150, 20), footer.Bounds);
        Assert.Equal(new Point(0, 200), side.MaxOffset);
    }

    [Fact]
    public void Measured_with_unlimited_space_fill_tracks_share_what_they_are_given_but_keep_their_content()
    {
        var wide = Box(60, 10);
        var narrow = Box(10, 10);
        var grid = new Grid { Columns = [GridLength.Fill(), GridLength.Fill()] };
        grid.Add(wide, 0, 0);
        grid.Add(narrow, 0, 1);
        grid.Measure(new Size(float.PositiveInfinity, 10));
        Assert.Equal(new Size(70, 10), grid.DesiredSize);

        // Given what it asked for, each column keeps its content's width.
        grid.Arrange(new Rect(0, 0, 70, 10));
        Assert.Equal(new Rect(60, 0, 10, 10), narrow.Bounds);
        // Given more, half each would cut the wide one: it keeps 60, the other takes the rest.
        grid.Arrange(new Rect(0, 0, 100, 10));
        Assert.Equal(new Rect(0, 0, 60, 10), wide.Bounds);
        Assert.Equal(new Rect(60, 0, 40, 10), narrow.Bounds);
        // Given plenty, they share it evenly; and arranging smaller again goes back, without measuring.
        grid.Arrange(new Rect(0, 0, 200, 10));
        Assert.Equal(new Rect(100, 0, 100, 10), narrow.Bounds);
        grid.Arrange(new Rect(0, 0, 70, 10));
        Assert.Equal(new Rect(60, 0, 10, 10), narrow.Bounds);
    }
}
