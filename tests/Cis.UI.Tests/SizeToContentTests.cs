using Cis.Platform;
using Cis.Platform.Headless;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A window fitted to its content as it opens (<see cref="Window.SizeToContent"/>).</summary>
public class SizeToContentTests
{
    [Fact]
    public void Both_sides_fit_the_content_with_its_margin()
    {
        using var ui = new UIHarness(new Window
        {
            InitialSize = new Size(500, 400),
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = new TestBox(120, 70) { Margin = new Thickness(10, 5) },
        });
        Assert.Equal(new Size(140, 80), ui.Window.Metrics.Size);
    }

    [Fact]
    public void Only_the_height_fits_text_wrapped_in_the_width_given()
    {
        var text = string.Join(' ', Enumerable.Repeat("words that wrap", 12));
        using var narrow = new UIHarness(Window("Narrow", size: new Size(160, 10), sizeToContent: SizeToContent.Height, content: () =>
            Label(text, wrapping: TextWrapping.Wrap)));
        using var wide = new UIHarness(Window("Wide", size: new Size(480, 10), sizeToContent: SizeToContent.Height, content: () =>
            Label(text, wrapping: TextWrapping.Wrap)));
        Assert.Equal(160, narrow.Window.Metrics.Size.Width);
        Assert.Equal(480, wide.Window.Metrics.Size.Width);
        Assert.True(narrow.Window.Metrics.Size.Height > wide.Window.Metrics.Size.Height * 2,
            $"{narrow.Window.Metrics.Size} against {wide.Window.Metrics.Size}");
        // Laid out in what it fitted, nothing runs past the window (the harness audits each frame).
        Assert.Equal(narrow.Window.Metrics.Size.Height, narrow.Window.Content!.DesiredSize.Height);
    }

    [Fact]
    public void An_overlaid_title_bar_adds_its_safe_area_and_sizes_round_up_to_device_pixels()
    {
        using var ui = new UIHarness(new Window
        {
            TitleBar = TitleBarStyle.Overlay,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = new TestBox(100.3f, 50.2f),
        }, new HeadlessOptions { Scale = 2, OverlayTitleBarHeight = 28 });
        Assert.Equal(new Size(100.5f, 78.5f), ui.Window.Metrics.Size);
        Assert.Equal(new Thickness(0, 28, 0, 0), ui.Window.SafeArea);
    }

    [Fact]
    public void Afterwards_the_window_keeps_its_size_as_the_content_changes()
    {
        var box = new TestBox(80, 40);
        using var ui = new UIHarness(new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = box }, auditLayout: false);
        box.ContentSize = new Size(200, 100);
        ui.Frames();
        Assert.Equal(new Size(80, 40), ui.Window.Metrics.Size);
    }
}
