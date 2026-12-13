using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Icons: vector icons drawn at their size in the text color around them, read only when they are named.</summary>
public class IconTests
{
    private static List<IAccessibilityNode> Nodes(IAccessibilityTree tree)
    {
        var found = new List<IAccessibilityNode>();
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var pending = new Stack<IAccessibilityNode>(children);
        while (pending.TryPop(out var node))
        {
            found.Add(node);
            children.Clear();
            node.GetChildren(children);
            foreach (var child in children) pending.Push(child);
        }
        return found;
    }

    /// <summary>Every built-in icon at the size it sits beside text and at twice that, in both themes, at 2×; a tile and a disabled one.</summary>
    [Fact]
    public void Every_icon_draws_crisply_at_its_sizes_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(spacing: 10, padding: 12, background: theme.Background, theme: theme, content: () =>
        {
            Flex(wrap: true, spacing: 10, lineSpacing: 10, width: 400, content: () =>
            {
                foreach (var (_, icon) in Icons.All) Icon(icon);
            });
            Flex(wrap: true, spacing: 8, lineSpacing: 8, width: 400, content: () =>
            {
                foreach (var (_, icon) in Icons.All) Icon(icon, size: 32);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 10, content: () =>
            {
                Icon(Icons.Settings, padding: 5, background: Color.FromRgb(142, 142, 147), cornerRadius: 7, foreground: Colors.White);
                Icon(Icons.Bell, padding: 5, background: Color.FromRgb(255, 59, 48), cornerRadius: 7, foreground: Colors.White);
                Icon(Icons.Star, foreground: theme.Accent);
                Icon(Icons.Trash, enabled: false);
                Button(content: () => Icon(Icons.Plus), enabled: false, accessibilityLabel: "Add");
            });
        });
        using var ui = new UIHarness(Window("Icons", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(width: 424, content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), new HeadlessOptions { Scale = 2 });
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "icons");
    }

    [Fact]
    public void An_icon_is_its_size_inside_its_padding_and_shrinks_to_the_room_it_is_given_staying_centered()
    {
        Icon? alone = null;
        Icon? tile = null;
        Icon? squeezed = null;
        using var ui = new UIHarness(Window("Icons", size: new Size(200, 100), content: () => StackPanel(orientation: Orientation.Horizontal, content: () =>
        {
            alone = Icon(Icons.Plus, size: 20, verticalAlignment: Alignment.Start);
            tile = Icon(Icons.Plus, padding: 4, verticalAlignment: Alignment.Start);
            squeezed = Icon(Icons.Plus, size: 40, width: 30, height: 30, verticalAlignment: Alignment.Start);
        })));
        ui.Frames();
        Assert.Equal(new Size(20, 20), alone!.Bounds.Size);
        Assert.Equal(new Size(24, 24), tile!.Bounds.Size);
        Assert.Equal(new Size(30, 30), squeezed!.Bounds.Size);
    }

    [Fact]
    public void An_icon_draws_in_the_text_color_around_it_its_own_and_the_disabled_color_while_disabled()
    {
        var enabled = new Signal<bool>(true);
        Icon? inherited = null;
        Icon? own = null;
        using var ui = new UIHarness(Window("Icons", content: () => StackPanel(foreground: Color.FromRgb(10, 20, 30), enabled: enabled, content: () =>
        {
            inherited = Icon(Icons.Check);
            own = Icon(Icons.Check, foreground: Color.FromRgb(200, 0, 0));
        })));
        ui.Frames();
        Assert.Equal((Brush)Color.FromRgb(10, 20, 30), inherited!.IconBrush);
        Assert.Equal((Brush)Color.FromRgb(200, 0, 0), own!.IconBrush);
        enabled.Value = false;
        ui.Frames();
        Assert.Equal((Brush)inherited.Theme.DisabledForeground, inherited.IconBrush);
        // A color of its own stays, as a label's does.
        Assert.Equal((Brush)Color.FromRgb(200, 0, 0), own.IconBrush);
    }

    [Fact]
    public void An_icon_only_decorates_until_it_is_named_and_then_reads_as_an_image()
    {
        var label = new Signal<string?>(null);
        using var ui = new UIHarness(Window("Icons", content: () => StackPanel(content: () =>
        {
            Label("Search");
            Icon(Icons.Search, accessibilityLabel: Bind(() => label.Value!));
        })));
        ui.Frames();
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Image);
        label.Value = "Find";
        ui.Frames();
        var image = Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Image);
        Assert.Equal("Find", image.Label);
        label.Value = null;
        ui.Frames();
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Image);
    }

    [Fact]
    public void An_apps_own_icon_is_drawn_from_path_data_on_its_grid()
    {
        var mine = new VectorIcon(24, IconPart.Stroke("M4 12H20"), IconPart.Fill("M10 10H14V14H10Z"));
        Assert.Equal(24, mine.GridSize);
        Assert.Equal(2, mine.Parts.Length);
        Assert.False(mine.Parts[0].IsFilled);
        Assert.True(mine.Parts[1].IsFilled);
        Assert.Throws<ArgumentOutOfRangeException>(() => new VectorIcon(0, IconPart.Stroke("M0 0H1")));
        Assert.Throws<ArgumentOutOfRangeException>(() => IconPart.Stroke("M0 0H1", weight: 0));
        Assert.Throws<FormatException>(() => VectorIcon.Stroked("Q"));
        Assert.Throws<ArgumentException>(() => new VectorIcon(default(IconPart)));
    }

    [Fact]
    public void Showing_an_icon_again_allocates_nothing()
    {
        var shown = new Signal<VectorIcon>(Icons.Plus);
        using var ui = new UIHarness(Window("Icons", content: () => Icon(shown, size: 24)), checkFrames: false);
        ui.Frames();
        Allocations.SkipUnlessOptimized();
        var allocated = Allocations.Measure(() =>
        {
            shown.Value = shown.Peek() == Icons.Plus ? Icons.Minus : Icons.Plus;
            ui.Frames();
        }, attempts: 20);
        Assert.Equal(0, allocated);
    }
}
