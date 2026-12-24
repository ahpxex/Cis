using Cis.Platform;
using Cis.Text;

namespace Cis.UI.Tests;

/// <summary>
/// Links in the text: followed by a click or with assistive technology, which reads each as a link inside the reader,
/// wherever it is in the document, made only once something reads the reader's children and ended with the links,
/// the document, or the reader's node.
/// </summary>
public sealed partial class FlowDocumentReaderTests
{
    private static readonly ImageSource s_plate = new("images/plate.png", 12, 12, "the plate");

    /// <summary>A short book, and after it a paragraph with a picture in its line.</summary>
    private static FlowDocument BookWithPicture() =>
        new([.. Book(paragraphs: 12).Blocks, new TextBlock("Turn to ￼ for the lamps.", images: [new InlineImage(8, s_plate)])], "en");

    private static IAccessibilityNode ReaderNode(UIHarness ui)
    {
        var top = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(top);
        return Assert.Single(top);
    }

    private static List<IAccessibilityNode> ChildrenOf(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    [Fact]
    public void Links_read_as_children_of_the_text_and_are_followed_by_a_click_or_a_press()
    {
        var (ui, reader) = Open(new Size(400, 300), BookWithPicture());
        using var _ = ui;
        var document = reader.Layout!.Document;
        var start = document.BlockStart(1);
        var picture = document.Text.IndexOf('￼', StringComparison.Ordinal);
        var near = new TextLink(new TextRange(start, start + 25));
        var far = new TextLink(new TextRange(picture, picture + 1));
        var named = new TextLink(new TextRange(start + 30, start + 40), "Notes");
        // Empty, and past the end: left out.
        reader.Links = [near, far, named, new TextLink(new TextRange(start, start)), new TextLink(new TextRange(document.Text.Length - 2, document.Text.Length + 4))];
        var followed = new List<TextLink>();
        var clicked = new List<int>();
        reader.LinkActivated += followed.Add;
        reader.TextClicked += clicked.Add;
        ui.Settle();

        var area = ReaderNode(ui);
        var links = ChildrenOf(area);
        Assert.Equal(3, links.Count);
        Assert.All(links, link =>
        {
            Assert.Equal(AccessibilityRole.Link, link.Role);
            Assert.Same(area, link.Parent);
            Assert.Equal(AccessibilityActions.Press | AccessibilityActions.ScrollIntoView, link.Actions);
            Assert.Empty(ChildrenOf(link));
        });
        // Read by its words, white space made single; a picture by its description; or by the label given.
        Assert.Equal(string.Join(' ', document.Text.Substring(start, 25).Split(' ', StringSplitOptions.RemoveEmptyEntries)), links[0].Label);
        Assert.Equal("the plate", links[1].Label);
        Assert.Equal("Notes", links[2].Label);

        // Where its first line's words are drawn, and found there.
        var bounds = links[0].Bounds;
        Assert.Equal(area.Text!.GetBounds(near.Range), bounds);
        Assert.True(bounds.Width > 0 && bounds.X >= 0 && bounds.Right <= 400 && bounds.Bottom <= 300, $"{bounds}");
        Assert.Same(links[0], ui.View.Accessibility!.NodeAt(bounds.Center));
        // Text that isn't a link is the reader's.
        var plain = area.Text.GetBounds(new TextRange(start + 26, start + 28));
        Assert.Same(area, ui.View.Accessibility.NodeAt(plain.Center));

        // The pointer over a link is the pointing hand; over the rest of the text the I-beam; in the margin the arrow.
        ui.Move(bounds.Center.X, bounds.Center.Y);
        Assert.Equal(PointerCursor.PointingHand, ui.View.Cursor);
        ui.Move(plain.Center.X, plain.Center.Y);
        Assert.Equal(PointerCursor.Text, ui.View.Cursor);
        ui.Move(399, 299);
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);

        // Pressed, and clicked: the link is followed, and the click isn't the text's.
        Assert.True(links[0].Perform(AccessibilityActions.Press));
        ui.Click(bounds.Center.X, bounds.Center.Y);
        ui.Settle();
        Assert.Equal([near, near], followed);
        Assert.Empty(clicked);
        ui.Click(plain.Center.X, plain.Center.Y);
        ui.Settle();
        Assert.Single(clicked);
        Assert.Equal(2, followed.Count);

        // A link on a later page lies beside the pages shown; scrolled to, its page is turned to and it lies in view.
        Assert.False(new Rect(0, 0, 400, 300).Contains(links[1].Bounds.Center));
        Assert.True(links[1].Perform(AccessibilityActions.ScrollIntoView));
        ui.Settle();
        Assert.Equal(reader.Layout!.PageOf(picture), reader.Page.Value);
        Assert.True(new Rect(0, 0, 400, 300).Contains(links[1].Bounds.Center), $"{links[1].Bounds}");
        Assert.Same(links[1], ui.View.Accessibility.NodeAt(links[1].Bounds.Center));
        Assert.True(links[1].Perform(AccessibilityActions.Press));
        Assert.Equal(far, followed[^1]);

        // Disabled, the links take no presses.
        reader.IsEnabled = false;
        ui.Settle();
        Assert.Equal(AccessibilityStates.Disabled, links[0].States & AccessibilityStates.Disabled);
        Assert.False(links[0].Perform(AccessibilityActions.Press));
        Assert.Equal(3, followed.Count);

        // A link inside another: its words follow it, the rest the outer one's.
        var outer = new TextLink(new TextRange(start, start + 25));
        var inner = new TextLink(new TextRange(start + 6, start + 12));
        reader.IsEnabled = true;
        reader.Links = [outer, inner];
        reader.Position = start;
        ui.Settle();
        followed.Clear();
        var innerBounds = area.Text.GetBounds(inner.Range);
        Assert.Same(ChildrenOf(area)[1], ui.View.Accessibility.NodeAt(innerBounds.Center));
        ui.Click(innerBounds.Center.X, innerBounds.Center.Y);
        var outerOnly = area.Text.GetBounds(new TextRange(start, start + 3));
        ui.Click(outerOnly.Center.X, outerOnly.Center.Y);
        ui.Settle();
        Assert.Equal([inner, outer], followed);
    }

    [Fact]
    public void Links_offer_the_readers_context_menu_shown_below_them_once_it_has_one()
    {
        var (ui, reader) = Open(new Size(400, 300), BookWithPicture());
        using var _ = ui;
        var start = reader.Layout!.Document.BlockStart(1);
        reader.Links = [new TextLink(new TextRange(start, start + 25))];
        ui.Settle();
        var link = Assert.Single(ChildrenOf(ReaderNode(ui)));
        Assert.Equal(AccessibilityActions.None, link.Actions & AccessibilityActions.ShowMenu);
        Assert.False(link.Perform(AccessibilityActions.ShowMenu));
        // Given one, the reader's node and its links offer it, as the harness checks they were told.
        reader.ContextMenu = () => new Menu { new MenuItem { Text = "Copy" } };
        ui.Settle();
        Assert.Equal(AccessibilityActions.ShowMenu, link.Actions & AccessibilityActions.ShowMenu);
        Assert.Equal(AccessibilityActions.ShowMenu, ReaderNode(ui).Actions & AccessibilityActions.ShowMenu);
        var bounds = link.Bounds;
        Assert.True(link.Perform(AccessibilityActions.ShowMenu));
        ui.Settle();
        var menu = Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        Assert.Equal(bounds.X, menu.BoundsInWindow.X, 0.5f);
        Assert.Equal(bounds.Bottom, menu.BoundsInWindow.Y, 0.5f);
        Assert.Equal("Copy", menu.Highlighted?.Text);
        Assert.True(ui.Press(Key.Escape));
        ui.Settle();
        reader.ContextMenu = null;
        ui.Settle();
        Assert.Equal(AccessibilityActions.None, link.Actions & AccessibilityActions.ShowMenu);
    }

    [Fact]
    public void Link_nodes_end_with_the_links_the_document_or_the_reader_and_are_made_only_when_read()
    {
        var (ui, reader) = Open(new Size(400, 300), BookWithPicture());
        using var _ = ui;
        var start = reader.Layout!.Document.BlockStart(1);
        reader.Links = [new TextLink(new TextRange(start, start + 10))];
        ui.Settle();
        var area = ReaderNode(ui);
        var first = Assert.Single(ChildrenOf(area));
        Assert.True(first.IsAlive);
        // The same list again changes nothing; so does the document laid out again, at another width.
        reader.Links = reader.Links;
        reader.Layout = new FlowDocumentLayout(reader.Layout.Document, ui.Fonts, s_settings, 280, 300);
        ui.Settle();
        Assert.Same(first, Assert.Single(ChildrenOf(area)));

        // Other links: another node for the same words.
        reader.Links = [new TextLink(new TextRange(start, start + 10))];
        ui.Settle();
        Assert.False(first.IsAlive);
        Assert.Null(first.Label);
        Assert.False(first.Perform(AccessibilityActions.Press));
        var second = Assert.Single(ChildrenOf(area));
        Assert.NotSame(first, second);

        // Another document: links of the old one go.
        reader.Layout = new FlowDocumentLayout(Book(paragraphs: 12), ui.Fonts, s_settings, 300, 300);
        ui.Settle();
        Assert.False(second.IsAlive);
        var third = Assert.Single(ChildrenOf(area));

        // Hidden, the reader's node ends and its links with it.
        reader.IsVisible = false;
        ui.Settle();
        Assert.False(area.IsAlive);
        Assert.False(third.IsAlive);
        Assert.Equal(default, third.Bounds);
    }

    [Fact]
    public void Link_bounds_follow_turns_and_scrolling_while_assistive_technology_reads_them()
    {
        foreach (var mode in new[] { ReadingMode.Paged, ReadingMode.Scroll })
        {
            var (ui, reader) = Open(new Size(400, 300), Book(paragraphs: 30), mode: mode);
            using var _ = ui;
            var layout = reader.Layout!;
            // A link at the top of each of the first pages.
            reader.Links = [.. Enumerable.Range(0, 4).Select(p => new TextLink(new TextRange(layout.Pages[p].Start, layout.Pages[p].Start + 3)))];
            ui.Settle();
            var links = ChildrenOf(ReaderNode(ui));
            Assert.Equal(4, links.Count);
            for (var turn = 0; turn < 3; turn++)
            {
                // Every frame the harness compares what it was told with what it reads: bounds moved by a turn or a
                // scroll were told.
                ui.Press(Key.PageDown);
                ui.Settle();
                var shown = links.Where(link => new Rect(0, 0, 400, 300).Contains(link.Bounds.Center)).ToList();
                Assert.NotEmpty(shown);
                Assert.All(shown, link => Assert.Same(link, ui.View.Accessibility!.NodeAt(link.Bounds.Center)));
            }
        }
    }
}
