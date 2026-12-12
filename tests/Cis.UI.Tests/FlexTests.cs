using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a flex panel lays out its children: lengths from what they ask for, grown, shrunk, wrapped and spread.</summary>
public class FlexTests
{
    private static TestBox Fixed(float width, float height) => new(width, height);

    private static UIHarness Open(Element content, Size size)
    {
        var ui = new UIHarness(content, size);
        ui.Frames();
        return ui;
    }

    [Fact]
    public void A_row_puts_its_children_one_after_another_and_asks_for_what_they_do()
    {
        var a = Fixed(30, 10);
        var hidden = Fixed(50, 50);
        hidden.IsVisible = false;
        var b = Fixed(20, 15);
        b.Margin = new Thickness(2);
        var flex = new Flex { a, hidden, b };
        flex.Spacing = 4;
        flex.HorizontalAlignment = Alignment.Start;
        flex.VerticalAlignment = Alignment.Start;
        using var ui = Open(flex, new Size(200, 100));

        Assert.Equal(new Size(30 + 4 + 24, 19), flex.DesiredSize);
        // Across, each stretches to the line, which is the panel's height.
        Assert.Equal(new Rect(0, 0, 30, 19), a.Bounds);
        Assert.Equal(new Rect(36, 2, 20, 15), b.Bounds);
        Assert.Equal(0, hidden.Bounds.Width);

        flex.Orientation = Orientation.Vertical;
        ui.Frames();
        Assert.Equal(new Size(30, 10 + 4 + 19), flex.DesiredSize);
        Assert.Equal(new Rect(0, 0, 30, 10), a.Bounds);
        Assert.Equal(new Rect(2, 16, 26, 15), b.Bounds);
    }

    [Theory]
    [InlineData(FlexJustify.Start, 0, 30, 60)]
    [InlineData(FlexJustify.End, 70, 100, 130)]
    [InlineData(FlexJustify.Center, 35, 65, 95)]
    [InlineData(FlexJustify.SpaceBetween, 0, 65, 130)]
    [InlineData(FlexJustify.SpaceAround, 70f / 6, 30 + (70f / 2), 60 + (70f * 5 / 6))]
    [InlineData(FlexJustify.SpaceEvenly, 17.5f, 65, 112.5f)]
    public void Room_left_on_the_line_goes_where_justify_says(FlexJustify justify, float first, float second, float third)
    {
        var boxes = new[] { Fixed(20, 10), Fixed(20, 10), Fixed(20, 10) };
        var flex = new Flex { boxes[0], boxes[1], boxes[2] };
        flex.Spacing = 10;
        flex.Justify = justify;
        using var ui = Open(flex, new Size(150, 40));
        // Edges land on device pixels (the harness's scale is 1).
        Assert.Equal(MathF.Round(first, MidpointRounding.AwayFromZero), boxes[0].Bounds.X);
        Assert.Equal(MathF.Round(second, MidpointRounding.AwayFromZero), boxes[1].Bounds.X);
        Assert.Equal(MathF.Round(third, MidpointRounding.AwayFromZero), boxes[2].Bounds.X);
    }

    [Fact]
    public void Children_that_grow_share_the_room_over_by_their_factors_up_to_their_own_maximum()
    {
        var a = Fixed(10, 10);
        var b = Fixed(10, 10);
        var c = Fixed(10, 10);
        var flex = new Flex { a, b, c };
        flex.SetGrow(a, 1);
        flex.SetGrow(b, 2);
        using var ui = Open(flex, new Size(130, 40));
        // 100 over: a third to a, two to b, none to c.
        Assert.Equal(new Rect(0, 0, 43, 40), a.Bounds);
        Assert.Equal(new Rect(43, 0, 77, 40), b.Bounds);
        Assert.Equal(new Rect(120, 0, 10, 40), c.Bounds);
        // The panel asks for what its children do; the room over is the slot's.
        Assert.Equal(30, flex.DesiredSize.Width);

        // b stops at its maximum: the rest goes to a.
        b.MaxWidth = 30;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 90, 40), a.Bounds);
        Assert.Equal(new Rect(90, 0, 30, 40), b.Bounds);
        Assert.Equal(120, c.Bounds.X);

        // Factors adding up to less than one take only that part of the room over (as in CSS).
        flex.SetGrow(a, 0.25f);
        flex.SetGrow(b, 0);
        b.MaxWidth = float.PositiveInfinity;
        ui.Frames();
        Assert.Equal(35, a.Bounds.Width);
        Assert.Equal(10, b.Bounds.Width);
    }

    [Fact]
    public void A_spacer_pushes_what_follows_it_to_the_far_end_of_a_row_or_a_column()
    {
        var title = Fixed(40, 10);
        var spacer = new Spacer();
        var button = Fixed(20, 10);
        var flex = new Flex { title, spacer, button };
        Assert.Equal(1, flex.GetGrow(spacer));
        Assert.Equal(0, flex.GetGrow(title));
        using var ui = Open(flex, new Size(200, 150));
        Assert.Equal(0, title.Bounds.X);
        Assert.Equal(new Rect(180, 0, 20, 150), button.Bounds);

        // A card: the footer at the bottom however short the text above it.
        flex.Orientation = Orientation.Vertical;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 200, 10), title.Bounds);
        Assert.Equal(new Rect(0, 140, 200, 10), button.Bounds);
    }

    [Fact]
    public void A_line_too_long_shrinks_its_children_by_their_lengths_but_not_below_the_least_they_can_be()
    {
        // Text of ten words, 10 wide and 10 tall each; and a button that can't be narrower than its 40.
        var text = new Words(10, wordWidth: 10, lineHeight: 10);
        var other = new Words(5, wordWidth: 10, lineHeight: 10);
        var button = Fixed(40, 10);
        var flex = new Flex { text, other, button };
        flex.VerticalAlignment = Alignment.Start;
        // Audited by hand below: kept from shrinking, the line runs past the panel.
        using var ui = new UIHarness(flex, new Size(130, 100), auditLayout: false);
        ui.Frames();
        Assert.Empty(ui.Window.AuditLayout());
        // Asked for 100 + 50 + 40 = 190 in 130: 60 short, shared by lengths 100 : 50 among those that can give way. The
        // button can't: its least is all it asked for.
        Assert.Equal(new Rect(0, 0, 60, 20), text.Bounds);
        Assert.Equal(new Rect(60, 0, 30, 20), other.Bounds);
        Assert.Equal(new Rect(90, 0, 40, 20), button.Bounds);
        Assert.Equal(new Size(130, 20), flex.DesiredSize);

        // Kept from shrinking, the text keeps its length; the other gives way, down to its longest word.
        flex.SetShrink(text, 0);
        ui.Frames();
        Assert.Equal(100, text.Bounds.Width);
        Assert.Equal(new Rect(100, 0, 10, 50), other.Bounds);
        Assert.Equal(110, button.Bounds.X);
        var problem = Assert.Single(ui.Window.AuditLayout());
        Assert.Equal((LayoutProblemKind.ChildrenOutside, (Element)flex), (problem.Kind, problem.Element));
        flex.SetShrink(text, 1);
        ui.Frames();
    }

    [Fact]
    public void Real_controls_shrink_no_further_than_their_longest_word_and_a_button_keeps_its_text_on_one_line()
    {
        // A setting's row: a description that wraps, and a button, in a row too narrow for both on one line.
        Label? description = null;
        Label? title = null;
        Button? button = null;
        StackPanel? text = null;
        // Audited by hand below: made narrower than its words allow, the row runs past the window.
        using var ui = new UIHarness(Window("Flex", size: new Size(300, 200), content: () =>
            Flex(spacing: 16, verticalAlignment: Alignment.Start, content: () =>
            {
                text = StackPanel(content: () =>
                {
                    title = Label("Reset all settings");
                    description = Label("Put every setting back as it was when the app was installed.", wrapping: TextWrapping.Wrap);
                });
                button = Button("Reset…");
            })), auditLayout: false);
        ui.Frames();
        Assert.Empty(ui.Window.AuditLayout());
        var wanted = button!.WantedSize.Width;
        // The button is the length it asks for; the text gives way, wrapping between words.
        Assert.Equal(wanted, button.Bounds.Width);
        Assert.Single(((Label)button.Children[0]).Layout!.Lines.ToArray());
        Assert.True(description!.Layout!.Lines.Length > 1);
        Assert.Equal(300 - 16 - wanted, text!.Bounds.Width, 0.5f);

        // Narrower than the words allow, the text stops at its longest word ("installed." or "settings") and the row
        // runs past the panel, as the layout audit says, rather than any word breaking inside.
        ui.View.Resize(new Size(120, 200));
        ui.Frames();
        Assert.Equal(wanted, button.Bounds.Width);
        Assert.Single(((Label)button.Children[0]).Layout!.Lines.ToArray());
        var longest = MathF.Max(title!.Layout!.Width, LongestWord(description));
        Assert.True(text.Bounds.Width >= longest - 0.5f, $"{text.Bounds.Width} < {longest}");
        foreach (var line in description.Layout!.Lines) Assert.True(line.End == description.Text.Length || description.Text[line.End - 1] == ' ');
        Assert.Contains(ui.Window.AuditLayout(), p => p.Kind == LayoutProblemKind.ChildrenOutside);
    }

    // The widest word of a label's text, set alone.
    private static float LongestWord(Label label)
    {
        var widest = 0f;
        var theme = label.Theme;
        var layout = new Cis.Text.TextLayout(label.Window!.Fonts);
        foreach (var word in label.Text.Split(' '))
        {
            layout.SetText(word, new Cis.Text.TextStyle(theme.Font, theme.FontSize, ""));
            widest = MathF.Max(widest, layout.Width);
        }
        return widest;
    }

    [Fact]
    public void A_label_that_ends_in_an_ellipsis_and_a_scroll_view_still_shrink_to_what_they_are_given()
    {
        Label? cut = null;
        ScrollView? scroll = null;
        using var ui = new UIHarness(Window("Flex", size: new Size(300, 200), content: () =>
            Flex(spacing: 0, content: () =>
            {
                cut = Label("A path that is far too long for the row: /Users/someone/Library/Application Support", maxLines: 1);
                Flex(orientation: Orientation.Vertical, width: 100, content: () =>
                    scroll = ScrollView(shrink: 1, content: () => Box(height: 500)));
                Box(width: 100);
            })));
        ui.Frames();
        // The label ends in an ellipsis in what is left; the scroll view is as tall as the column, scrolling the rest.
        Assert.Equal(100, cut!.Bounds.Width, 0.5f);
        Assert.True(cut.Layout!.Lines.Length == 1);
        Assert.Equal(200, scroll!.Bounds.Height);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void Wrapping_puts_children_that_dont_fit_on_the_next_line_each_line_as_tall_as_its_tallest()
    {
        var boxes = new[] { Fixed(40, 10), Fixed(40, 20), Fixed(40, 10), Fixed(40, 15), Fixed(40, 10) };
        var flex = new Flex { boxes[0], boxes[1], boxes[2], boxes[3], boxes[4] };
        flex.Wrap = true;
        flex.Spacing = 10;
        flex.LineSpacing = 5;
        flex.VerticalAlignment = Alignment.Start;
        boxes[0].VerticalAlignment = Alignment.Start;
        using var ui = Open(flex, new Size(140, 200));
        // Two to a line (40 + 10 + 40 + 10 + 40 = 140 fits three).
        Assert.Equal(new Rect(0, 0, 40, 10), boxes[0].Bounds);
        Assert.Equal(new Rect(50, 0, 40, 20), boxes[1].Bounds);
        Assert.Equal(new Rect(100, 0, 40, 20), boxes[2].Bounds);
        Assert.Equal(new Rect(0, 25, 40, 15), boxes[3].Bounds);
        Assert.Equal(new Rect(50, 25, 40, 15), boxes[4].Bounds);
        Assert.Equal(new Size(140, 20 + 5 + 15), flex.DesiredSize);

        // Placed by the panel across their lines, where their own alignment leaves it to the panel.
        flex.AlignItems = Alignment.End;
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 40, 10), boxes[0].Bounds);
        Assert.Equal(new Rect(100, 10, 40, 10), boxes[2].Bounds);

        // Narrower: two to a line, a child that grows filling what its line leaves.
        flex.SetGrow(boxes[4], 1);
        ui.View.Resize(new Size(100, 200));
        ui.Frames();
        Assert.Equal(new Rect(50, 0, 40, 20), boxes[1].Bounds);
        Assert.Equal(new Rect(0, 45, 100, 10), boxes[4].Bounds);
    }

    [Fact]
    public void With_unlimited_room_along_it_a_row_neither_grows_shrinks_nor_wraps()
    {
        var a = Fixed(150, 10);
        var b = Fixed(150, 10);
        var spacer = new Spacer();
        var flex = new Flex { a, spacer, b };
        flex.Wrap = true;
        using var ui = new UIHarness(new ScrollView { HorizontalScroll = true, VerticalScroll = false, Content = flex }, new Size(200, 50));
        ui.Frames();
        // Wrapped lines are as tall as their tallest child, even when there is one.
        Assert.Equal(new Rect(0, 0, 150, 10), a.Bounds);
        Assert.Equal(new Rect(150, 0, 150, 10), b.Bounds);
        Assert.Equal(0, spacer.Bounds.Width);
    }

    [Fact]
    public void Markup_sets_a_childs_factors_keeps_them_as_children_move_and_says_when_they_are_given_outside_a_flex()
    {
        var order = new Signal<string[]>(["a", "b"]);
        var made = new Dictionary<string, Element>();
        Flex? flex = null;
        using var ui = new UIHarness(Window("Flex", content: () =>
            flex = Flex(spacing: 4, content: () =>
                For(() => order.Value, name => made[name] = Box(width: 10, height: 10, grow: name == "a" ? 2 : null, shrink: name == "b" ? 0 : null)))));
        ui.Frames();
        Assert.Equal(2, flex!.GetGrow(made["a"]));
        Assert.Equal(0, flex.GetShrink(made["b"]));

        order.Value = ["b", "a"];
        ui.Frames();
        Assert.Same(made["b"], flex.Children[0]);
        Assert.Equal(2, flex.GetGrow(made["a"]));
        Assert.Equal(0, flex.GetShrink(made["b"]));
        Assert.Equal(1, flex.GetShrink(made["a"]));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var other = new UIHarness(Window("Flex", content: () => Grid(content: () => Box(grow: 1))));
        });
        Assert.Contains("grow: and shrink: size an element in a Flex, but this Box is in Grid", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Laying_out_again_at_another_width_allocates_nothing()
    {
        var flex = new Flex { new Words(30, 10, 10), new Spacer(), Fixed(40, 10), new Words(8, 10, 10), Fixed(20, 30) };
        flex.Wrap = true;
        flex.SetGrow(flex.Children[2], 1);
        using var ui = new UIHarness(flex, new Size(300, 300), checkFrames: false);
        var widths = new[] { 300f, 240, 170, 90 };
        void Resizes()
        {
            foreach (var width in widths)
            {
                ui.View.Resize(new Size(width, 300));
                ui.Frames();
            }
        }
        Resizes();
        Assert.Equal(0, Allocations.Measure(Resizes));
    }

    [Fact]
    public void Children_keep_what_they_asked_for_when_the_panel_is_arranged_in_other_room_across()
    {
        // A column measured 300 wide puts its words on one line; arranged 100 wide (squeezed, or a slot rounded to
        // device pixels), the length it gives the words is still that one line's, so measuring them at 100 would only
        // make them ask for two lines they don't get.
        var words = new Words(10, 20, 10);
        var flex = new Flex(Orientation.Vertical) { words };
        flex.Measure(new Size(300, 200));
        Assert.Equal(new Size(200, 10), words.DesiredSize);
        flex.Arrange(new Rect(0, 0, 100, 200));
        Assert.Equal(new Size(200, 10), words.DesiredSize);
        Assert.Equal(10, words.Bounds.Height);

        // Along the line, other room does measure again: a row given less shrinks its words, which then wrap.
        var shrinking = new Words(10, 20, 10);
        var row = new Flex { shrinking };
        row.Measure(new Size(300, 200));
        row.Arrange(new Rect(0, 0, 100, 200));
        Assert.Equal(new Size(100, 20), shrinking.DesiredSize);
        Assert.Equal(new Rect(0, 0, 100, 200), shrinking.Bounds);
    }

    /// <summary>
    /// Text as boxes: <c>count</c> words of one width, as many to a line as fit the width offered (at least one), so it
    /// wraps when shrunk and its least width is one word.
    /// </summary>
    private sealed class Words(int count, float wordWidth, float lineHeight) : Element
    {
        protected override Size MeasureOverride(Size available)
        {
            var perLine = float.IsFinite(available.Width) ? Math.Clamp((int)(available.Width / wordWidth), 1, count) : count;
            var lines = (count + perLine - 1) / perLine;
            return new Size(perLine * wordWidth, lines * lineHeight);
        }
    }
}
