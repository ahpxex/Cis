using Cis.Platform;
using Cis.Testing;
using Cis.Text;

namespace Cis.UI.Tests;

/// <summary>How labels measure and draw text.</summary>
public class LabelTests
{
    [Fact]
    public void A_label_measures_its_text_in_the_themes_font_and_wraps_to_the_width_it_is_given()
    {
        var label = new Label("The quick brown fox jumps over the lazy dog") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(label, new Size(1000, 200), auditLayout: false);
        ui.Frames();
        var line = label.DesiredSize;
        Assert.InRange(line.Width, 200, 400);
        Assert.InRange(line.Height, 14, 25);
        Assert.Single(label.Layout!.Lines.ToArray());

        // Narrower: more lines, no wider than offered.
        label.MaxWidth = 120;
        ui.Frames();
        Assert.True(label.DesiredSize.Width <= 120);
        Assert.True(label.Layout!.Lines.Length >= 3);
        Assert.Equal(MathF.Ceiling(label.Layout.Height), label.DesiredSize.Height);

        // Unwrapped, it keeps one line and runs past, as the layout audit says.
        label.Wrapping = TextWrapping.NoWrap;
        ui.Frames();
        Assert.Single(label.Layout!.Lines.ToArray());
        Assert.Equal(LayoutProblemKind.ContentOverflow, Assert.Single(ui.Window.AuditLayout()).Kind);

        // The theme's size, and its own.
        label.Wrapping = TextWrapping.Wrap;
        label.MaxWidth = float.PositiveInfinity;
        ui.Window.Theme = Theme.Light with { FontSize = Theme.Light.FontSize * 2 };
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, line.Width * 1.9f, line.Width * 2.1f);
        label.FontSize = 7;
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, line.Width * 0.45f, line.Width * 0.55f);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void A_label_asks_for_whole_device_pixels_and_draws_its_text_on_one_line_where_it_measured_one(float scale)
    {
        var label = new Label("Fractional widths") { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(label, options: new Platform.Headless.HeadlessOptions { Scale = scale });
        ui.Frames();
        var size = label.DesiredSize;
        Assert.Equal(MathF.Round(size.Width * scale), size.Width * scale, 3);
        Assert.Equal(MathF.Round(size.Height * scale), size.Height * scale, 3);
        // Drawn at its rounded width, the text didn't wrap.
        Assert.Single(label.Layout!.Lines.ToArray());
    }

    [Fact]
    public void A_label_outside_an_open_window_is_empty()
    {
        var label = new Label("Text");
        label.Measure(new Size(100, 100));
        Assert.Equal(Size.Zero, label.DesiredSize);
        Assert.Null(label.Layout);
    }

    [Fact]
    public void Changing_a_labels_text_measures_and_draws_it_again_and_its_brush_only_draws_it_again()
    {
        var label = new Label("One") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(label);
        ui.Frames();
        var width = label.DesiredSize.Width;
        label.Text = "One two three";
        Assert.Equal(1, ui.Frames());
        Assert.True(label.DesiredSize.Width > width);
        var bounds = label.Bounds;
        label.Foreground = Colors.Red;
        Assert.Equal(1, ui.Frames());
        // What the glyphs cover, inside the label.
        var damage = ui.View.LastDamage!.Value;
        Assert.False(damage.IsEmpty);
        Assert.True(bounds.Contains(damage));
        label.Text = "One two three";
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void Labels_draw_aligned_wrapped_weighted_and_bidirectional_text()
    {
        Label Line(string text, TextAlignment alignment = TextAlignment.Start) => new(text) { TextAlignment = alignment };
        var stack = new StackPanel
        {
            Line("Start aligned"),
            Line("Centered", TextAlignment.Center),
            Line("End aligned", TextAlignment.End),
            new Label("Wrapped text breaks into lines to fit the width of its label.") { MaxWidth = 150, HorizontalAlignment = Alignment.Start },
            new Label("Bold, larger") { FontWeight = 700, FontSize = 20 },
            new Label("Secondary") { Foreground = Theme.Light.SecondaryForeground },
            new Label("Disabled") { IsEnabled = false },
            Line("مرحبا بالعالم"),
            Line("汉字排版测试"),
        };
        stack.Padding = new Thickness(8);
        stack.Spacing = 2;
        using var ui = new UIHarness(stack, new Size(220, 270));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "labels");
    }

    [Fact]
    public void Text_given_as_characters_shows_as_the_same_string_does_and_changes_only_when_it_differs()
    {
        var label = new Label("Page 1 of 9") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var twin = new Label("Page 1 of 9") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(new StackPanel { label, twin });
        ui.Frames();
        var text = new TextBuilder();
        text.Append($"Page {1} of {9}");
        label.SetText(text);
        // The same text: nothing to lay out or draw again, and the string given is still the text.
        Assert.Equal(0, ui.Frames());

        text.Clear();
        text.Append($"Page {12} of {97}");
        label.SetText(text);
        twin.Text = "Page 12 of 97";
        Assert.Equal(1, ui.Frames());
        Assert.Equal(twin.DesiredSize, label.DesiredSize);
        Assert.Equal(twin.Layout!.Glyphs.ToArray(), label.Layout!.Glyphs.ToArray());
        // The builder is the caller's again: changing it changes nothing shown.
        text.Clear();
        text.Append("Something else");
        Assert.Equal(0, ui.Frames());
        Assert.Equal("Page 12 of 97", label.Text);
        Assert.Equal("Page 12 of 97", new string(label.Layout!.TextSpan));

        // Characters, then the same as a string, then the same characters again: no change after the first.
        label.SetText("Page 13 of 97");
        Assert.Equal(1, ui.Frames());
        label.Text = "Page 13 of 97";
        label.SetText("Page 13 of 97".AsSpan());
        Assert.Equal(0, ui.Frames());

        // Assistive technology reads it (the harness checks each change was told).
        var children = new List<Cis.Platform.IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        Assert.Equal("Page 13 of 97", children[0].Label);
        label.SetText("Page 14 of 97".AsSpan());
        ui.Frames();
        children.Clear();
        ui.View.Accessibility!.GetChildren(children);
        Assert.Equal("Page 14 of 97", children[0].Label);
    }

    [Fact]
    public void Text_given_as_characters_again_and_again_allocates_nothing_while_nobody_reads_the_label()
    {
        var label = new Label("Page 1 of 97") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        // Reading the accessibility tree would make the label's string: nobody does here.
        using var ui = new UIHarness(label, checkFrames: false);
        var text = new TextBuilder();
        var pages = new[] { 11, 12, 13, 14 };
        void Turn(int round)
        {
            foreach (var page in pages)
            {
                text.Clear();
                text.Append($"Page {page + round} of {97} · {97 - page - round} pages left");
                label.SetText(text);
                ui.Frames();
            }
        }
        Turn(0);
        Turn(1);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            Turn(0);
            Turn(1);
        }));
    }

    [Fact]
    public void Parts_of_a_labels_text_given_weights_are_set_in_them_and_cut_short_keep_them()
    {
        var label = new Label { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, FontSize = 13 };
        using var ui = new UIHarness(label, new Size(400, 100));
        var text = new TextBuilder().Append("before the ").Append("match", 700).Append(" and after it");
        label.SetText(text);
        ui.Frames();
        var styles = label.Layout!.Styles.ToArray();
        Assert.Equal([0, 11, 16], styles.Select(s => s.Start));
        Assert.Equal(700, styles[1].Style.Font.Weight);
        Assert.Same(styles[0].Style, styles[2].Style);
        Assert.Equal(label.Layout.Styles[0].Style.Font.Weight, styles[0].Style.Font.Weight);
        Assert.Equal("before the match and after it", label.Text);

        // The label's own weight bold too: the weighted part is no part apart.
        label.FontWeight = 700;
        ui.Frames();
        Assert.Single(label.Layout!.Styles.ToArray());

        // Cut short inside the weighted part, the ellipsis is in its weight.
        label.FontWeight = float.NaN;
        label.MaxLines = 1;
        label.Width = 105;
        ui.Frames();
        Assert.True(label.IsTruncated);
        var shown = Shown(label);
        Assert.EndsWith("\u2026", shown, StringComparison.Ordinal);
        Assert.InRange(shown.Length, 13, 16);
        var layout = label.Layout!;
        var line = layout.Lines[^1];
        Assert.InRange(line.End, 12, 15);
        TextLayoutRun? ellipsis = null;
        foreach (var run in layout.Runs.Slice(line.RunStart, line.RunCount))
        {
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                if (layout.GlyphClusters[g] == line.End) ellipsis = run;
            }
        }
        Assert.NotNull(ellipsis);
        Assert.Same(layout.Runs.ToArray().First(r => r.Start <= 11 && 11 < r.End).Typeface, ellipsis.Value.Typeface);
        Assert.Equal(700, layout.Styles[1].Style.Font.Weight);
        // Given plain text again, it is one style.
        label.MaxLines = 0;
        label.Width = float.NaN;
        label.Text = "plain";
        ui.Frames();
        Assert.Single(label.Layout!.Styles.ToArray());
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "label-plain-after-weights");
    }

    [Fact]
    public void Labels_draw_parts_in_their_own_weights()
    {
        var stack = new StackPanel
        {
            new Label { FontSize = 14 },
            new Label { FontSize = 14, MaxLines = 1, Width = 150 },
        };
        ((Label)stack.GetChild(0)).SetText(new TextBuilder().Append("A ").Append("bold", 700).Append(" word, and a ").Append("light", 300).Append(" one"));
        ((Label)stack.GetChild(1)).SetText(new TextBuilder().Append("cut short within ").Append("the bold part of it", 700));
        stack.Padding = new Thickness(8);
        stack.Spacing = 4;
        // The variable face, whose weight axis shows the weights (the harness's own face has one weight).
        var file = TestFonts.Font("NotoSans-VF-Subset.ttf");
        var variable = new Cis.Platform.SystemFont(file, FontFile.Load(file).Faces[0].PostScriptName, "Noto Sans");
        using var ui = new UIHarness(stack, new Size(240, 70),
            new Cis.Platform.Headless.HeadlessOptions { Fonts = [variable], InterfaceFont = variable });
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "labels-weighted");
    }

    private const string Long = "It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.";

    /// <summary>
    /// What the label shows: its text, or, cut short to keep to its lines, the text up to where its last line ends and
    /// an ellipsis.
    /// </summary>
    private static string Shown(Label label)
    {
        var layout = label.Layout!;
        return layout.IsTruncated ? string.Concat(layout.Text.AsSpan(0, layout.Lines[^1].End), "\u2026") : layout.Text;
    }

    [Fact]
    public void A_label_keeps_to_its_lines_with_as_much_of_its_text_as_fits_and_an_ellipsis()
    {
        var label = new Label(Long) { MaxLines = 2, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, MaxWidth = 150 };
        using var ui = new UIHarness(label, new Size(400, 200));
        ui.Frames();
        var layout = label.Layout!;
        Assert.True(label.IsTruncated);
        Assert.Equal(2, layout.Lines.Length);
        var shown = Shown(label);
        Assert.EndsWith("\u2026", shown, StringComparison.Ordinal);
        var kept = shown[..^1];
        Assert.StartsWith(kept, Long, StringComparison.Ordinal);
        Assert.Equal(kept.TrimEnd(), kept);
        // As much as fits in two lines of the width it was given (and drawn at the width it then took, it kept all
        // of it): one grapheme more, and it would take a third.
        var style = label.Layout!.Styles[0].Style;
        bool Fits(string text)
        {
            var trial = new TextLayout(ui.Fonts) { MaxWidth = 150 };
            trial.SetText(text, style);
            return trial.Lines.Length <= 2;
        }
        Assert.True(Fits(shown));
        var next = Long[kept.Length] == ' ' ? kept.Length + 2 : kept.Length + 1;
        Assert.False(Fits(Long[..next] + "\u2026"), $"'{Long[..next]}…' still fits in two lines.");
        Assert.Equal(MathF.Ceiling(layout.Height), label.DesiredSize.Height);

        // Assistive technology reads all of it.
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        Assert.Equal(Long, Assert.Single(children).Label);

        // Drawn again as it is, nothing is laid out again.
        var lines = label.Layout!.Lines[^1];
        label.Foreground = Colors.Red;
        ui.Frames();
        Assert.Same(layout, label.Layout);
        Assert.Equal(lines, label.Layout!.Lines[^1]);

        // Wide enough, or allowed every line, it shows all of it.
        label.MaxWidth = float.PositiveInfinity;
        ui.Frames();
        Assert.False(label.IsTruncated);
        Assert.Same(Long, label.Layout!.Text);
        label.MaxWidth = 150;
        ui.Frames();
        Assert.True(label.IsTruncated);
        label.MaxLines = 0;
        ui.Frames();
        Assert.False(label.IsTruncated);
        Assert.True(label.Layout!.Lines.Length > 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => label.MaxLines = -1);
    }

    [Fact]
    public void A_label_cut_at_a_line_break_ends_its_last_line_in_an_ellipsis_and_one_line_of_unbroken_text_is_cut_short()
    {
        var lines = new Label("First\nSecond\nThird") { MaxLines = 2, HorizontalAlignment = Alignment.Start };
        var word = new Label("Incomprehensibilities") { MaxLines = 1, Width = 60, HorizontalAlignment = Alignment.Start };
        using var ui = new UIHarness(new StackPanel { lines, word }, new Size(300, 200));
        ui.Frames();
        Assert.Equal("First\nSecond\u2026", Shown(lines));
        var cut = Shown(word);
        Assert.Single(word.Layout!.Lines.ToArray());
        Assert.True(cut.Length > 1 && cut.EndsWith('\u2026') && "Incomprehensibilities".StartsWith(cut[..^1], StringComparison.Ordinal), cut);
        Assert.True(word.Layout.Width <= 60);
    }

    [Fact]
    public void A_last_line_allowed_with_no_text_of_its_own_holds_only_the_ellipsis()
    {
        // The paragraphs keep their lines: the empty one between them shows that more follows.
        var label = new Label("First\n\nThird") { MaxLines = 2, HorizontalAlignment = Alignment.Start };
        using var ui = new UIHarness(label, new Size(300, 200));
        ui.Frames();
        Assert.True(label.IsTruncated);
        Assert.Equal(2, label.Layout!.Lines.Length);
        Assert.Equal("First\n\u2026", Shown(label));
    }

    [Fact]
    public void An_underlined_label_cut_short_underlines_its_ellipsis()
    {
        var label = new Label(Long) { MaxLines = 1, Width = 150, Decoration = TextDecoration.Underline, HorizontalAlignment = Alignment.Start };
        var arabic = new Label("مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم")
        {
            MaxLines = 1,
            Width = 120,
            Decoration = TextDecoration.Underline,
            HorizontalAlignment = Alignment.Start,
        };
        using var ui = new UIHarness(new StackPanel { label, arabic }, new Size(300, 100));
        ui.Frames();
        foreach (var cut in new[] { label, arabic })
        {
            Assert.True(cut.IsTruncated);
            var layout = cut.Layout!;
            var line = layout.Lines[^1];
            var found = false;
            foreach (var run in layout.Runs.Slice(line.RunStart, line.RunCount))
            {
                Assert.Equal(TextDecoration.Underline, run.Decoration);
                for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++) found |= layout.GlyphClusters[g] == line.End;
            }
            Assert.True(found, "No glyph of the line is the ellipsis.");
        }
    }

    [Fact]
    public void Right_to_left_text_cut_short_ends_in_an_ellipsis_at_its_left()
    {
        var label = new Label("مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم") { MaxLines = 1, Width = 120, HorizontalAlignment = Alignment.Start };
        using var ui = new UIHarness(label, new Size(300, 100));
        ui.Frames();
        var layout = label.Layout!;
        Assert.True(label.IsTruncated);
        var line = Assert.Single(layout.Lines.ToArray());
        Assert.True(line.IsRightToLeft);
        // The ellipsis's glyph is the line's leftmost.
        // The ellipsis takes the place of the text cut off: its cluster is where the line ends.
        var ellipsis = line.End;
        var leftmost = float.PositiveInfinity;
        var ellipsisX = float.NaN;
        foreach (var run in layout.Runs[line.RunStart..(line.RunStart + line.RunCount)])
        {
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                var x = run.X + layout.Glyphs[g].X;
                leftmost = MathF.Min(leftmost, x);
                if (layout.GlyphClusters[g] == ellipsis) ellipsisX = x;
            }
        }
        Assert.Equal(leftmost, ellipsisX);
    }

    [Fact]
    public void Labels_cut_short_draw_their_ellipses()
    {
        var stack = new StackPanel
        {
            new Label(Long) { MaxLines = 2 },
            new Label(Long) { MaxLines = 1, TextAlignment = TextAlignment.Center },
            new Label("مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم مرحبا بالعالم") { MaxLines = 1 },
        };
        stack.Padding = new Thickness(8);
        stack.Spacing = 4;
        using var ui = new UIHarness(stack, new Size(160, 110));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "labels-cut-short");
    }

    [Fact]
    public void A_label_with_fewer_lines_than_its_least_keeps_room_for_the_rest_so_it_stands_as_tall_as_a_longer_one()
    {
        const string Two = "A title long enough to take two lines here";
        var full = new Label(Two) { MaxLines = 2, Width = 150, VerticalAlignment = Alignment.Start };
        var one = new Label("Short") { MinLines = 2, MaxLines = 2, Width = 150, VerticalAlignment = Alignment.Start };
        var empty = new Label("") { MinLines = 2, Width = 150, VerticalAlignment = Alignment.Start };
        var fewer = new Label(Two) { MinLines = 1, Width = 150, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(new StackPanel(Orientation.Horizontal) { full, one, empty, fewer }, new Size(700, 100));
        ui.Frames();
        Assert.Equal(2, full.Layout!.Lines.Length);
        Assert.Equal(full.DesiredSize.Height, one.DesiredSize.Height);
        Assert.Equal(full.DesiredSize.Height, empty.DesiredSize.Height);
        // More lines than the least: as tall as they are.
        Assert.Equal(full.DesiredSize.Height, fewer.DesiredSize.Height);

        // Given its second line, it takes no more room.
        one.Text = Two;
        ui.Frames();
        Assert.Equal(full.DesiredSize.Height, one.DesiredSize.Height);
        one.MinLines = 3;
        ui.Frames();
        Assert.Equal(MathF.Ceiling(full.Layout.Height * 3 / 2), one.DesiredSize.Height, 1);
    }
}
