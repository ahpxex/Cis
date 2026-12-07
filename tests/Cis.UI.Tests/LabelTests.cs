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
}
