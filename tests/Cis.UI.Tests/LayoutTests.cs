using Cis.Platform;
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
    public void Margins_wider_than_the_slot_leave_an_empty_element_at_the_inner_edge()
    {
        // Margins of 60 on each side of a 100 wide slot: nothing is left, at 60 whatever the alignment.
        foreach (var alignment in (ReadOnlySpan<Alignment>)[Alignment.Start, Alignment.Center, Alignment.End, Alignment.Stretch])
        {
            var box = new TestBox(20, 10) { Margin = new Thickness(60, 0), HorizontalAlignment = alignment, VerticalAlignment = Alignment.Start };
            Assert.Equal(new Rect(60, 0, 0, 10), Arrange(box, new Size(100, 50)));
        }
    }

    [Fact]
    public void Content_is_measured_in_what_the_margin_leaves()
    {
        // Text that wraps is measured in the slot less the margin, so it wraps there and is as tall as that makes it.
        const string Text = "Words that wrap differently in a narrower width than in a wider one.";
        var label = new Label(Text) { Margin = new Thickness(50, 0) };
        var narrow = new Label(Text) { Width = 100, HorizontalAlignment = Alignment.Start };
        using var ui = new UIHarness(new StackPanel { label, narrow }, new Size(200, 300));
        ui.Frames();
        Assert.True(narrow.Layout!.Lines.Length > 1);
        Assert.Equal(narrow.DesiredSize.Height, label.DesiredSize.Height);
        Assert.Equal(new Rect(50, 0, 100, narrow.Bounds.Height), label.Bounds);
        foreach (var line in label.Layout!.Lines) Assert.True(line.Width <= 100, $"A line is {line.Width} wide.");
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

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Elements_are_placed_on_device_pixels_and_neighbors_still_meet(float scale)
    {
        // Odd sizes centered, fractional margins and safe area: every edge lands on a device pixel anyway.
        var centered = new TestBox(25.3f, 11.7f) { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };
        var left = new TestBox { Width = 33.4f, HorizontalAlignment = Alignment.Start, Margin = new Thickness(0.3f, 1.1f, 0, 0) };
        var right = new TestBox { Margin = new Thickness(33.7f, 1.1f, 0, 0) };
        var nested = new TestBox(7.5f, 7.5f) { Margin = new Thickness(2.2f), HorizontalAlignment = Alignment.End, VerticalAlignment = Alignment.End };
        right.AddChild(nested);
        var root = new TestBox { Padding = new Thickness(0.4f) };
        root.AddChild(centered);
        root.AddChild(left);
        root.AddChild(right);
        using var ui = new UIHarness(root, new Size(101, 77), new Platform.Headless.HeadlessOptions { Scale = scale, SafeArea = new Thickness(0, 0.6f, 0, 0) });
        ui.Frames();

        foreach (var element in new Element[] { root, centered, left, right, nested })
        {
            var b = element.BoundsInWindow;
            foreach (var edge in new[] { b.Left, b.Top, b.Right, b.Bottom })
            {
                Assert.Equal(MathF.Round(edge * scale), edge * scale, 3);
            }
        }
        // What an element asks for is rounded up, so its content gets all it measured.
        Assert.True(centered.Bounds.Width >= 25.3f && centered.Bounds.Height >= 11.7f, centered.Bounds.ToString());
        // The left one ends where the right one starts, before rounding (0.3 + 33.4 = 33.7) and after.
        Assert.Equal(left.BoundsInWindow.Right, right.BoundsInWindow.Left, 4);
    }

    [Fact]
    public void A_new_scale_places_every_element_on_the_new_pixels()
    {
        var inner = new TestBox(10, 10) { Margin = new Thickness(10.4f), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var outer = new TestBox();
        outer.AddChild(inner);
        using var ui = new UIHarness(outer);
        ui.Frames();
        Assert.Equal(10, inner.Bounds.X);
        ui.View.SetMetrics(ui.View.Metrics with { Scale = 2 });
        ui.Frames();
        Assert.Equal(10.5f, inner.Bounds.X);
    }

    [Fact]
    public void A_new_scale_measures_every_element_again_in_the_new_pixels()
    {
        // Measured lengths are rounded up to whole device pixels: 10.3 is 11 at scale 1, 10.5 at scale 2.
        var inner = new TestBox(10.3f, 10.3f) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var outer = new TestBox { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        outer.AddChild(inner);
        using var ui = new UIHarness(outer);
        ui.Frames();
        Assert.Equal(new Size(11, 11), outer.DesiredSize);
        ui.View.SetMetrics(ui.View.Metrics with { Scale = 2 });
        ui.Frames();
        Assert.Equal(new Size(10.5f, 10.5f), inner.DesiredSize);
        Assert.Equal(new Size(10.5f, 10.5f), outer.Bounds.Size);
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
    public void The_windows_scale_is_the_views_and_tracked_when_it_moves_to_another_display()
    {
        var window = new Window { InitialSize = new Size(200, 100), Content = new TestBox(10, 10) };
        Assert.Equal(1, window.Scale);
        using var ui = new UIHarness(window, new Platform.Headless.HeadlessOptions { Scale = 2 });
        ui.Frames();
        Assert.Equal(2, window.Scale);

        var heard = new List<float>();
        using var watch = new Effect(() => heard.Add(window.Scale));
        ui.View.SetMetrics(ui.View.Metrics with { SafeArea = new Thickness(0, 10, 0, 0) });
        ui.View.SetMetrics(ui.View.Metrics with { Scale = 1.5f });
        ui.Frames();
        Assert.Equal([2f, 1.5f], heard);
    }

    [Fact]
    public void Content_extending_into_the_safe_area_fills_the_window_and_pads_itself_by_the_tracked_safe_area()
    {
        var content = new TestBox(10, 10);
        var window = new Window { InitialSize = new Size(200, 100), Content = content, TitleBar = TitleBarStyle.Overlay };
        using var ui = new UIHarness(window, new Platform.Headless.HeadlessOptions { SafeArea = new Thickness(5, 0, 5, 10) });
        ui.Frames();
        Assert.Equal(TitleBarStyle.Overlay, ui.View.TitleBar);
        // Inside the safe area by default, which the overlaid title bar's strip is part of.
        Assert.Equal(new Thickness(5, 28, 5, 10), window.SafeArea);
        Assert.Equal(new Rect(5, 28, 190, 62), content.Bounds);

        var heard = new List<Thickness>();
        using var watch = new Effect(() => heard.Add(window.SafeArea));
        window.ExtendsIntoSafeArea = true;
        Assert.True(ui.View.IsFrameRequested);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 200, 100), content.Bounds);

        // An on-screen keyboard is kept clear of all the same; the safe area is told to those reading it.
        ui.View.SetMetrics(ui.View.Metrics with { SafeArea = new Thickness(0, 30, 0, 0), Keyboard = new Thickness(0, 0, 0, 40) });
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 200, 60), content.Bounds);
        Assert.Equal([new Thickness(5, 28, 5, 10), new Thickness(0, 30, 0, 0)], heard);
    }

    [Fact]
    public void Presses_in_an_overlaid_title_bar_move_the_window_where_nothing_there_uses_them()
    {
        var clicks = 0;
        var button = new Button("Go") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        button.Click += () => clicks++;
        var disabled = new Button("Off") { HorizontalAlignment = Alignment.End, VerticalAlignment = Alignment.Start, IsEnabled = false };
        var pressed = 0;
        var handled = new TestBox(30, 10) { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Start };
        handled.PointerDown += _ => pressed++;
        // A background takes the pointer, but doesn't use a press: under the title bar, it is title bar. Nor does following
        // the pointer as it moves over (to show a toolbar again, say) or comes and goes: hover isn't a press.
        var root = new Grid { button, disabled, handled };
        root.Background = Colors.Gray;
        root.PointerMove += _ => { };
        root.PointerEnter += () => { };
        var window = new Window { InitialSize = new Size(300, 100), Content = root, TitleBar = TitleBarStyle.Overlay, ExtendsIntoSafeArea = true };
        using var ui = new UIHarness(window);
        ui.Frames();
        IViewHandler handler = window;
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(100, 20)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(100, 40)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(button.Bounds.X + 2, 5)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(handled.Bounds.X + 2, 5)));
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(disabled.Bounds.X + 2, 5)));

        ui.Click(100, 20);
        Assert.Equal(1, ui.View.TitleBarPresses);
        ui.Click(button.Bounds.X + 2, 5);
        ui.Click(handled.Bounds.X + 2, 5);
        Assert.Equal((1, 1, 1), (clicks, pressed, ui.View.TitleBarPresses));

        // Content kept inside the safe area leaves the whole strip to the title bar.
        window.ExtendsIntoSafeArea = false;
        ui.Frames();
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(button.Bounds.X + 2, 5)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(button.Bounds.X + 2, window.SafeArea.Top + 2)));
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
    public void Frames_that_lay_out_compose_and_route_input_without_drawing_anything_new_allocate_nothing()
    {
        var root = new TestBox { ClipToBounds = true };
        for (var i = 0; i < 20; i++)
        {
            var child = new TestBox(10, 10, Colors.Red) { Margin = new Thickness(i * 3, i * 2, 0, 0), HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
            child.AddChild(new TestBox(4, 4, Colors.Blue) { Opacity = 0.5f });
            child.PointerMove += _ => { };
            root.AddChild(child);
        }
        // Damage checking draws every frame twice; the window's own work is what is measured here.
        using var ui = new UIHarness(root, checkFrames: false);
        ui.Frames();
        var moving = (TestBox)root.GetChild(3);
        var x = 9f;

        void Frames()
        {
            for (var i = 0; i < 5; i++)
            {
                // A frame with nothing changed.
                ui.Window.RequestFrame();
                ui.Platform.RenderFrames();
                // An element moves: laid out and composed again, its display list kept.
                x = x == 9 ? 11 : 9;
                moving.Margin = new Thickness(x, 6, 0, 0);
                ui.Platform.RenderFrames();
                // A pointer crosses elements: hover and routing, with nothing drawn differently.
                ui.Move(5 + i * 3, 3 + i * 2);
                ui.Move(40, 40);
                ui.Platform.RenderFrames();
            }
        }

        Frames();
        Assert.Equal(0, Allocations.Measure(Frames));
    }
}
