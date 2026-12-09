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
        using var ui = new UIHarness(label, new Size(1000, 200));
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

        // Unwrapped, it keeps one line and runs past.
        label.Wrapping = TextWrapping.NoWrap;
        ui.Frames();
        Assert.Single(label.Layout!.Lines.ToArray());

        // The theme's size, and its own.
        label.Wrapping = TextWrapping.Wrap;
        label.MaxWidth = float.PositiveInfinity;
        ui.Window.Theme = Theme.Light with { FontSize = 28 };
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

    private const string Long = "It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.";

    [Fact]
    public void A_label_keeps_to_its_lines_with_as_much_of_its_text_as_fits_and_an_ellipsis()
    {
        var label = new Label(Long) { MaxLines = 2, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, MaxWidth = 150 };
        using var ui = new UIHarness(label, new Size(400, 200));
        ui.Frames();
        var layout = label.Layout!;
        Assert.True(label.IsTruncated);
        Assert.Equal(2, layout.Lines.Length);
        var shown = layout.Text;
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
        label.Foreground = Colors.Red;
        ui.Frames();
        Assert.Same(shown, label.Layout!.Text);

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
        Assert.Equal("First\nSecond\u2026", lines.Layout!.Text);
        var cut = word.Layout!.Text;
        Assert.Single(word.Layout.Lines.ToArray());
        Assert.True(cut.Length > 1 && cut.EndsWith('\u2026') && "Incomprehensibilities".StartsWith(cut[..^1], StringComparison.Ordinal), cut);
        Assert.True(word.Layout.Width <= 60);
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
        var ellipsis = layout.Text.Length - 1;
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
}
