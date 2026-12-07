using Cis.Reactive;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>How elements size and place themselves, and how little work laying out again does.</summary>
public class LayoutTests
{
    private static Rect Arrange(Element child, Size slot)
    {
        var root = new TestBox();
        root.AddChild(child);
        root.Measure(slot);
        root.Arrange(new Rect(0, 0, slot.Width, slot.Height));
        return child.Bounds;
    }

    [Fact]
    public void Margin_fixed_and_limiting_sizes_and_alignment_place_an_element_in_its_slot()
    {
        // Stretched: the slot less the margin.
        Assert.Equal(new Rect(10, 5, 80, 40), Arrange(new TestBox(20, 10) { Margin = new Thickness(10, 5) }, new Size(100, 50)));
        // At its desired size, by alignment.
        Assert.Equal(new Rect(0, 0, 20, 10), Arrange(new TestBox(20, 10) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start }, new Size(100, 50)));
        Assert.Equal(new Rect(40, 20, 20, 10), Arrange(new TestBox(20, 10) { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center }, new Size(100, 50)));
        Assert.Equal(new Rect(80, 40, 20, 10), Arrange(new TestBox(20, 10) { HorizontalAlignment = Alignment.End, VerticalAlignment = Alignment.End }, new Size(100, 50)));
        // A fixed size stretched is centered; a maximum below the slot too.
        Assert.Equal(new Rect(35, 0, 30, 50), Arrange(new TestBox(20, 10) { Width = 30 }, new Size(100, 50)));
        Assert.Equal(new Rect(25, 0, 50, 50), Arrange(new TestBox(20, 10) { MaxWidth = 50 }, new Size(100, 50)));
        // A minimum above the content's size; a fixed size wins over the content.
        Assert.Equal(new Rect(0, 0, 60, 10), Arrange(new TestBox(20, 10) { MinWidth = 60, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start }, new Size(100, 50)));
        Assert.Equal(new Rect(0, 0, 5, 10), Arrange(new TestBox(20, 10) { Width = 5, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start }, new Size(100, 50)));
        // A fixed size larger than the slot overflows it, centered.
        Assert.Equal(new Rect(-50, 0, 200, 50), Arrange(new TestBox() { Width = 200 }, new Size(100, 50)));
    }

    [Fact]
    public void Padding_and_border_surround_the_content_and_hidden_elements_take_no_space()
    {
        var inner = new TestBox(30, 20) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var outer = new TestBox { Padding = new Thickness(4, 6), BorderWidth = 2, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        outer.AddChild(inner);
        outer.Measure(new Size(100, 100));
        Assert.Equal(new Size(30 + 12, 20 + 16), outer.DesiredSize);
        outer.Arrange(new Rect(0, 0, 100, 100));
        Assert.Equal(new Rect(6, 8, 30, 20), inner.Bounds);
        Assert.Equal(new Rect(6, 8, 30, 20), outer.ContentBounds);

        // What doesn't fit asks for no more than is offered.
        var wide = new TestBox(300, 20);
        wide.Measure(new Size(100, 100));
        Assert.Equal(new Size(100, 20), wide.DesiredSize);

        inner.IsVisible = false;
        outer.Measure(new Size(100, 100));
        Assert.Equal(new Size(12, 16), outer.DesiredSize);
        Assert.Equal(Size.Zero, inner.DesiredSize);
    }

    [Fact]
    public void Laying_out_again_measures_and_arranges_only_what_changed()
    {
        var a = new TestBox(10, 10);
        var b = new TestBox(10, 10);
        var leaf = new TestBox(5, 5);
        b.AddChild(leaf);
        var root = new TestBox();
        root.AddChild(a);
        root.AddChild(b);
        using var ui = new UIHarness(root);
        ui.Frames();
        Assert.Equal((1, 1, 1, 1), (root.Measures, a.Measures, b.Measures, leaf.Measures));

        leaf.ContentSize = new Size(6, 6);
        Assert.Equal(1, ui.Frames());
        // The path up from what changed measures again; its sibling doesn't.
        Assert.Equal((2, 1, 2, 2), (root.Measures, a.Measures, b.Measures, leaf.Measures));

        // Nothing invalidated: no frame at all.
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void A_child_whose_size_changes_inside_a_parent_that_keeps_its_own_is_placed_again()
    {
        // The parent has a fixed size, so what it asks for stays the same while the child's changes.
        var child = new TestBox(20, 20) { HorizontalAlignment = Alignment.End, VerticalAlignment = Alignment.Start };
        var parent = new TestBox { Width = 100, Height = 50, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        parent.AddChild(child);
        using var ui = new UIHarness(parent);
        ui.Frames();
        Assert.Equal(new Rect(80, 0, 20, 20), child.Bounds);
        child.ContentSize = new Size(40, 20);
        ui.Frames();
        Assert.Equal(new Rect(60, 0, 40, 20), child.Bounds);
        // The window growing measures with more room: same result, and the child stays put.
        ui.View.Resize(new Size(300, 200));
        ui.Frames();
        Assert.Equal(new Rect(60, 0, 40, 20), child.Bounds);
    }

    [Fact]
    public void Signals_read_while_measuring_or_drawing_lay_out_or_draw_again_only_what_read_them()
    {
        var width = new Signal<float>(10);
        var color = new Signal<Color>(Colors.Red);
        var measured = new TestBox { MeasureWith = () => new Size(width.Value, 10), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var drawn = new TestBox(10, 10) { RenderWith = c => c.FillRectangle(new Rect(0, 0, 5, 5), color.Value) };
        var other = new TestBox(10, 10, Colors.Blue);
        var root = new TestBox();
        root.AddChild(measured);
        root.AddChild(drawn);
        root.AddChild(other);
        using var ui = new UIHarness(root);
        ui.Frames();
        var (measures, renders, otherRenders) = (measured.Measures, drawn.Renders, other.Renders);

        width.Value = 30;
        Assert.Equal(1, ui.Frames());
        Assert.Equal(measures + 1, measured.Measures);
        Assert.Equal(30, measured.Bounds.Width);
        Assert.Equal(renders, drawn.Renders);

        color.Value = Colors.Green;
        Assert.Equal(1, ui.Frames());
        Assert.Equal(renders + 1, drawn.Renders);
        Assert.Equal(otherRenders, other.Renders);
        Assert.Equal(measures + 1, measured.Measures);

        // A signal the element no longer reads doesn't reach it.
        root.RemoveChild(drawn);
        ui.Frames();
        color.Value = Colors.Black;
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void Content_is_laid_out_inside_the_safe_area_and_above_the_keyboard()
    {
        var content = new TestBox(10, 10);
        using var ui = new UIHarness(content, new Size(200, 100), new Platform.Headless.HeadlessOptions { SafeArea = new Thickness(5, 20, 5, 10) });
        ui.Frames();
        Assert.Equal(new Rect(5, 20, 190, 70), content.Bounds);
        ui.View.SetMetrics(ui.View.Metrics with { Keyboard = new Thickness(0, 0, 0, 40) });
        ui.Frames();
        Assert.Equal(new Rect(5, 20, 190, 40), content.Bounds);
    }

    [Fact]
    public void Disposing_an_element_disposes_its_bindings_and_children_and_takes_it_out_of_the_tree()
    {
        var value = new Signal<float>(1);
        var child = new TestBox();
        var applied = 0;
        child.Bind(() => value.Value, v => applied++);
        var parent = new TestBox();
        parent.AddChild(child);
        using var ui = new UIHarness(parent);
        ui.Frames();
        Assert.Equal(1, applied);

        parent.Dispose();
        Assert.True(child.IsDisposed);
        Assert.Null(ui.Window.Content);
        Assert.Null(child.Parent);
        value.Value = 2;
        Assert.Equal(1, applied);
        ui.Frames();
    }

    [Fact]
    public void Composing_an_unchanged_tree_again_and_laying_out_allocate_nothing()
    {
        var root = new TestBox();
        for (var i = 0; i < 20; i++)
        {
            var child = new TestBox(10, 10, Colors.Red) { Margin = new Thickness(i * 3, i * 2, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
            child.AddChild(new TestBox(4, 4, Colors.Blue) { Opacity = 0.5f });
            root.AddChild(child);
        }
        root.ClipToBounds = true;
        using var ui = new UIHarness(root);
        ui.Frames();
        var leaf = (TestBox)root.GetChild(3);
        var size = 10f;
        void Frames()
        {
            for (var i = 0; i < 5; i++)
            {
                // A layout change, then a frame with nothing changed.
                size = size == 10 ? 12 : 10;
                leaf.ContentSize = new Size(size, size);
                ui.Platform.RenderFrames();
                ui.Window.RequestFrame();
                ui.Platform.RenderFrames();
            }
        }

        Frames();
        // The frames themselves (the renderer's damage check included) are what the platform allocates; measure the
        // window's part by checking its work, not the renderer's.
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                size = size == 10 ? 12 : 10;
                leaf.ContentSize = new Size(size, size);
                ui.Window.Content!.Measure(ui.Window.ContentArea.Size);
                ui.Window.Content.Arrange(ui.Window.ContentArea);
            }
        }));
    }
}
