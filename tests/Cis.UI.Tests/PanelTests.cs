
namespace Cis.UI.Tests;

/// <summary>How panels place their children.</summary>
public class PanelTests
{
    private static TestBox Box(float width, float height) => new(width, height);

    [Fact]
    public void A_stack_panel_places_shown_children_one_after_another_with_spacing()
    {
        var a = Box(30, 10);
        var hidden = Box(50, 50);
        hidden.IsVisible = false;
        var b = Box(20, 15);
        b.HorizontalAlignment = Alignment.End;
        var c = Box(40, 5);
        c.Margin = new Thickness(2);
        var stack = new StackPanel { a, hidden, b, c };
        stack.Spacing = 4;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack);
        ui.Frames();

        Assert.Equal(new Size(44, 10 + 4 + 15 + 4 + 9), stack.DesiredSize);
        Assert.Equal(new Rect(0, 0, 44, 10), a.Bounds);
        Assert.Equal(new Rect(24, 14, 20, 15), b.Bounds);
        Assert.Equal(new Rect(2, 35, 40, 5), c.Bounds);

        stack.Orientation = Orientation.Horizontal;
        ui.Frames();
        Assert.Equal(new Size(30 + 4 + 20 + 4 + 44, 15), stack.DesiredSize);
        Assert.Equal(new Rect(0, 0, 30, 15), a.Bounds);
        Assert.Equal(new Rect(34, 0, 20, 15), b.Bounds);
        Assert.Equal(new Rect(60, 2, 40, 11), c.Bounds);
    }

    [Fact]
    public void A_stack_panel_offers_its_children_unlimited_length_so_they_keep_what_they_ask_for()
    {
        var tall = Box(10, 500);
        var stack = new StackPanel { tall };
        using var ui = new UIHarness(stack, new Size(100, 100), auditLayout: false);
        ui.Frames();
        Assert.Equal(500, tall.Bounds.Height);
        // The stack itself is limited by its slot, so the child runs past it, as the layout audit says.
        Assert.Equal(100, stack.Bounds.Height);
        var problem = Assert.Single(ui.Window.AuditLayout());
        Assert.Equal((LayoutProblemKind.ChildrenOutside, stack), (problem.Kind, problem.Element));
    }

    [Fact]
    public void A_panel_takes_children_from_a_collection_initializer_and_gives_them_up()
    {
        var a = Box(1, 1);
        var b = Box(1, 1);
        var c = Box(1, 1);
        var box = new Box { a, c };
        box.Insert(1, b);
        Assert.Equal(new Element[] { a, b, c }, box.ToArray());
        Assert.True(box.Remove(b));
        box.RemoveAt(0);
        Assert.Equal(new Element[] { c }, box.ToArray());
        box.Clear();
        Assert.Empty(box);
        Assert.Null(c.Parent);
        Assert.False(c.IsDisposed);
    }

    /// <summary>
    /// A child whose code throws as it joins the window leaves what its panel keeps for each child agreeing with its
    /// children: the panel lays out and disposes as ever, and the exception is the child's.
    /// </summary>
    [Theory]
    [InlineData("stack")]
    [InlineData("grid")]
    public void A_child_throwing_as_it_joins_the_window_leaves_its_panel_whole(string kind)
    {
        // As many children as the panel keeps room for, so that one it isn't told of overruns what it keeps.
        Panel panel = kind == "stack" ? new StackPanel() : new Grid();
        for (var i = 0; i < 4; i++) panel.Add(Box(10, 10));
        using var ui = new UIHarness(panel);
        ui.Frames();
        var thrower = new Thrower();
        var thrown = Assert.Throws<InvalidOperationException>(() => panel.Insert(0, thrower));
        Assert.Equal(Thrower.Message, thrown.Message);
        ui.Frames();
        panel.Dispose();
        Assert.True(thrower.IsDisposed);
    }

    private sealed class Thrower : Element
    {
        public const string Message = "Thrown as it joined the window";

        protected override void OnAttached()
        {
            base.OnAttached();
            throw new InvalidOperationException(Message);
        }
    }
}
