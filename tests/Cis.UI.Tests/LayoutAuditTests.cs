using System.Globalization;
using System.Text.RegularExpressions;

namespace Cis.UI.Tests;

/// <summary>What the layout audit reports, what it leaves alone, and how the window describes itself.</summary>
public class LayoutAuditTests
{
    private static TestBox Box(float width, float height) => new(width, height);

    [Fact]
    public void A_stack_that_puts_children_past_its_end_is_reported_once_with_how_far_the_furthest_goes()
    {
        var stack = new StackPanel { Box(10, 40), Box(10, 40), Box(10, 40), Box(10, 40) };
        using var ui = new UIHarness(stack, new Size(100, 100), auditLayout: false);
        ui.Frames();

        var problem = Assert.Single(ui.Window.AuditLayout());
        Assert.Equal((LayoutProblemKind.ChildrenOutside, stack), (problem.Kind, problem.Element));
        Assert.Equal(new Rect(0, 0, 100, 100), problem.Limit);
        Assert.Equal(new Rect(0, 80, 100, 80), problem.Bounds);
        Assert.Equal("StackPanel", problem.Path);
        Assert.Equal("is 100×100 and puts 2 of its children, the first TestBox, outside itself, as far as 60 below it; it is smaller than " +
            "what it holds and doesn't clip: give it room, or let its content scroll, wrap or end in an ellipsis", problem.Detail);
    }

    [Fact]
    public void An_element_whose_fixed_or_least_size_is_more_than_its_room_is_reported()
    {
        var wide = new TestBox(10, 10) { Width = 300, HorizontalAlignment = Alignment.Start };
        var tall = new TestBox(10, 10) { MinHeight = 60, VerticalAlignment = Alignment.Start };
        var grid = new Grid { Columns = [GridLength.Fill(), GridLength.Fill()], Rows = [GridLength.Pixels(40)] };
        grid.Add(wide, 0, 0);
        grid.Add(tall, 0, 1);
        using var ui = new UIHarness(grid, new Size(200, 150), auditLayout: false);
        ui.Frames();

        var problems = ui.Window.AuditLayout();
        Assert.Equal([(LayoutProblemKind.LargerThanSlot, wide), (LayoutProblemKind.LargerThanSlot, tall)], problems.Select(p => (p.Kind, p.Element)));
        Assert.Equal("Grid > TestBox[0]", problems[0].Path);
        Assert.Equal("is 300×40 but was given 100×40, so it runs 200 right of its slot: its fixed or least size is more than the room there", problems[0].Detail);
        Assert.Equal("is 100×60 but was given 100×40, so it runs 20 below its slot: its fixed or least size is more than the room there", problems[1].Detail);
        Assert.Equal(new Rect(100, 0, 100, 40), problems[1].Limit);
    }

    [Fact]
    public void A_parent_that_clips_or_scrolls_and_a_child_meant_to_overflow_are_not_reported()
    {
        var clipped = new TestBox { ClipToBounds = true, Height = 40, VerticalAlignment = Alignment.Start };
        clipped.AddChild(Box(10, 100));
        var badge = new TestBox(30, 30) { Margin = new Thickness(-10, -10, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, MayOverflow = true };
        var holder = new TestBox { Height = 20, VerticalAlignment = Alignment.Start };
        holder.AddChild(badge);
        // A parent may say it puts its children outside itself, as a menu hanging below its button does.
        var hanging = new StackPanel { Box(10, 20), Box(10, 20) };
        hanging.Height = 20;
        hanging.MayOverflow = true;
        var scroll = new ScrollView(new StackPanel { Box(10, 400), Box(10, 400) }) { Height = 40 };
        using var ui = new UIHarness(new StackPanel { clipped, holder, hanging, scroll }, new Size(200, 150));
        ui.Frames();

        Assert.Empty(ui.Window.AuditLayout());
        Assert.Contains("TestBox (-10,30 30×30) given (-10,30 210×30) may-overflow\n", ui.Window.DescribeLayout(), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_that_runs_past_its_label_is_reported_and_text_cut_short_with_an_ellipsis_is_not()
    {
        var unwrapped = new Label("The quick brown fox jumps over the lazy dog") { Wrapping = TextWrapping.NoWrap };
        var squeezed = new Label("The quick brown fox jumps over the lazy dog") { Height = 20, VerticalAlignment = Alignment.Start };
        var cut = new Label("The quick brown fox jumps over the lazy dog") { MaxLines = 1 };
        using var ui = new UIHarness(new StackPanel { unwrapped, squeezed, cut }, new Size(100, 150), auditLayout: false);
        ui.Frames();

        var problems = ui.Window.AuditLayout();
        Assert.Equal([(LayoutProblemKind.ContentOverflow, (Element)unwrapped), (LayoutProblemKind.ContentOverflow, squeezed)],
            problems.Select(p => (p.Kind, p.Element)));
        Assert.EndsWith("right of it; it doesn't wrap: give it room, let it wrap, or end it in an ellipsis (MaxLines)", problems[0].Detail, StringComparison.Ordinal);
        Assert.StartsWith("its text needs ", problems[1].Detail, StringComparison.Ordinal);
        // Wrapped at the width it is drawn at, it takes lines that its fixed height cuts off.
        Assert.EndsWith("below it; give it room, or keep it to fewer lines with an ellipsis (MaxLines)", problems[1].Detail, StringComparison.Ordinal);
        Assert.True(cut.IsTruncated);
        var description = ui.Window.DescribeLayout();
        // The label that doesn't wrap wants its whole line; the one cut short is listed with its whole text.
        var wants = Regex.Match(description, @"\n├ Label ""The quick brown fox jumps over the lazy dog"" \(0,0 100×[0-9.]+\) wants ([0-9.]+)×");
        Assert.True(wants.Success, description);
        Assert.True(float.Parse(wants.Groups[1].Value, CultureInfo.InvariantCulture) > 200, "its whole line, twice the window's width and more");
        Assert.Contains(" truncated\n", description, StringComparison.Ordinal);
        Assert.Contains("\n1 label cut short with an ellipsis:\n- StackPanel > Label \"The quick brown fox jumps over the lazy dog\"[2]: " +
            "\"The quick brown fox jumps over the lazy dog\"\n", description, StringComparison.Ordinal);
    }

    [Fact]
    public void Edges_rounded_to_device_pixels_are_not_reported()
    {
        foreach (var scale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var stack = new StackPanel { Box(10, 10.33f), Box(10, 20.17f), Box(10, 23.4f), new Label("Text") { FontSize = 13.3f } };
            using var ui = new UIHarness(stack, new Size(155.79291f, 77.7497f), new Platform.Headless.HeadlessOptions { Scale = scale });
            ui.Frames();
            Assert.Empty(ui.Window.AuditLayout());
        }
    }

    [Fact]
    public void A_layout_out_of_date_is_not_audited_or_described()
    {
        var box = Box(10, 10);
        using var ui = new UIHarness(box);
        ui.Frames();
        box.ContentSize = new Size(20, 20);

        Assert.Throws<InvalidOperationException>(() => ui.Window.AuditLayout());
        Assert.Throws<InvalidOperationException>(() => ui.Window.DescribeLayout());
        ui.Frames();
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void The_description_puts_each_element_on_a_line_under_its_parent_with_its_bounds_and_state_and_the_problems_found()
    {
        var root = new TestBox { ClipToBounds = true };
        root.AddChild(new TestBox(20, 10) { Margin = new Thickness(5), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, AccessibilityLabel = "Badge" });
        var inner = new TestBox(10, 10) { Width = 300, Height = 10, VerticalAlignment = Alignment.End };
        var holder = new TestBox { IsEnabled = false };
        holder.AddChild(inner);
        root.AddChild(holder);
        var hidden = new TestBox(10, 10) { IsVisible = false };
        hidden.AddChild(Box(5, 5));
        root.AddChild(hidden);
        using var ui = new UIHarness(root, new Size(200, 150), auditLayout: false);
        ui.Frames();

        Assert.Equal("""
            Window 200×150
            TestBox (0,0 200×150) clips
            ├ TestBox "Badge" (5,5 20×10) given (5,5 190×140)
            ├ TestBox (0,0 200×150) disabled
            │ └ TestBox (-50,140 300×10) given (0,0 200×150)
            │     !! is 300×10 but was given 200×150, so it runs 50 left of and 50 right of its slot: its fixed or least size is more than the room there
            └ TestBox (0,0 0×0) hidden

            1 layout problem:
            - TestBox > TestBox[1] > TestBox[0]: is 300×10 but was given 200×150, so it runs 50 left of and 50 right of its slot: its fixed or least size is more than the room there

            """.ReplaceLineEndings("\n"), ui.Window.DescribeLayout());
    }
}
