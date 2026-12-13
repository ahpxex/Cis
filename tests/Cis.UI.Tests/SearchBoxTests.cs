using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Search boxes: a text box with a glass, a clear button while there is text, and Escape that clears it.</summary>
public class SearchBoxTests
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

    private static void Type(UIHarness ui, string text)
    {
        foreach (var c in text) ui.View.SendText(c.ToString());
    }

    /// <summary>Empty, with text, focused, disabled, and with more text than fits: in both themes at 2×.</summary>
    [Fact]
    public void Search_boxes_draw_in_both_themes()
    {
        void Sheet(Theme theme, bool focus) => StackPanel(spacing: 12, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            SearchBox("");
            SearchBox("milk", autoFocus: focus);
            SearchBox("", placeholder: "Search books");
            SearchBox("eggs", enabled: false);
            SearchBox("a search for something much longer than the box is wide", width: 220, horizontalAlignment: Alignment.Start);
            SearchBox("small", fontSize: 11, width: 160, horizontalAlignment: Alignment.Start);
        });
        using var ui = new UIHarness(Window("Search", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(width: 300, content: () =>
        {
            Sheet(Theme.Light, focus: true);
            Sheet(Theme.Dark, focus: false);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "search-boxes");
    }

    [Fact]
    public void Typing_shows_the_clear_button_whose_press_empties_the_box_and_keeps_the_keyboard_in_it()
    {
        var text = new Signal<string>("");
        SearchBox? box = null;
        using var ui = new UIHarness(Window("Search", size: new Size(300, 120), content: () => StackPanel(padding: 10, content: () =>
            box = SearchBox(text, autoFocus: true))));
        ui.Frames();
        Assert.True(box!.IsFocused);
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Button);
        var field = Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.TextField);
        Assert.Equal("Search", field.Label);

        Type(ui, "milk");
        ui.Frames();
        Assert.Equal("milk", text.Value);
        var clear = box.Children[1];
        Assert.True(clear.IsVisible);
        var at = clear.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.Equal("", text.Value);
        Assert.Equal("", box.Text);
        Assert.False(clear.IsVisible);
        Assert.True(box.IsFocused);

        // The app's text shows the button too, and a read-only box has none.
        text.Value = "eggs";
        ui.Frames();
        Assert.True(clear.IsVisible);
        box.IsReadOnly = true;
        ui.Frames();
        Assert.False(clear.IsVisible);
    }

    [Fact]
    public void Escape_clears_what_was_typed_and_with_nothing_typed_goes_on_to_what_holds_the_box()
    {
        var text = new Signal<string>("milk");
        var escapes = 0;
        using var ui = new UIHarness(Window("Search", size: new Size(300, 120), content: () => StackPanel(padding: 10,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                escapes++;
                e.Handled = true;
            },
            content: () => SearchBox(text, autoFocus: true))));
        ui.Frames();
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal("", text.Value);
        Assert.Equal(0, escapes);
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal(1, escapes);
    }

    [Fact]
    public void The_clear_button_is_not_a_tab_stop()
    {
        SearchBox? box = null;
        Button? next = null;
        using var ui = new UIHarness(Window("Search", size: new Size(300, 120), content: () => StackPanel(padding: 10, spacing: 8, content: () =>
        {
            box = SearchBox("milk", autoFocus: true);
            next = Button("Next");
        })));
        ui.Frames();
        Assert.True(box!.IsFocused);
        ui.Press(Key.Tab);
        Assert.True(next!.IsFocused);
    }

    [Fact]
    public void Text_scrolled_past_the_glass_is_cut_off_before_it()
    {
        SearchBox? box = null;
        using var ui = new UIHarness(Window("Search", size: new Size(200, 80), content: () => StackPanel(padding: 10, content: () =>
            box = SearchBox("a search for something much longer than the box is wide", autoFocus: true))));
        ui.Frames();
        var glass = box!.Children[0].Bounds;
        Assert.True(box.TextArea.X >= glass.Right, $"The text shows from {box.TextArea.X}, past the glass ending at {glass.Right}.");
        Assert.True(box.TextArea.Right <= box.Children[1].Bounds.X + 2, "The text stops before the clear button.");
    }
}
