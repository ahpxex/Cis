using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>
/// What development tools draw over a window (<see cref="WindowOverlay"/>): a highlighted element, flashed redraws, and
/// picking. Every frame here is checked as usual (its damage against a full redraw, its layout, its accessibility
/// tree), which the overlay must leave as exact as it found them.
/// </summary>
public class OverlayTests
{
    private readonly object _tool = new();

    [Fact]
    public void A_highlight_draws_an_elements_margin_padding_and_content_over_the_window_and_leaves_nothing_behind_when_it_goes()
    {
        var box = new Box { Margin = new Thickness(10), Padding = new Thickness(10), Width = 80, Height = 60 };
        using var ui = new UIHarness(new StackPanel { box }, new Size(200, 150));
        ui.Frames();
        var plain = Capture(ui);

        ui.Window.ChangeOverlay(_tool, overlay => overlay.Highlighted = box);
        ui.Frames();
        var shown = Capture(ui);

        // Its margin ring around its bounds, its padding ring inside them, its content within.
        var b = box.BoundsInWindow;
        Assert.True(IsTinted(plain, shown, b.X - 5, b.Y + 30, red: true), "the margin is drawn, in orange");
        Assert.True(IsTinted(plain, shown, b.X + 5, b.Y + 30, green: true), "the padding is drawn, in green");
        Assert.True(IsTinted(plain, shown, b.X + 40, b.Y + 30, blue: true), "the content is drawn, in blue");
        Assert.Equal(Pixel(plain, 5, 140), Pixel(shown, 5, 140));
        Assert.Empty(ui.Window.AuditLayout());

        ui.Window.ClearOverlay(_tool);
        ui.Frames();
        Assert.Null(ui.Window.Overlay);
        Assert.Equal(plain.Pixels, Capture(ui).Pixels);
    }

    [Fact]
    public void A_highlighted_element_that_leaves_the_window_draws_nothing_and_another_owner_takes_the_overlay_over()
    {
        var box = new Box { Width = 80, Height = 60 };
        var panel = new StackPanel { box };
        using var ui = new UIHarness(panel, new Size(200, 150));
        ui.Frames();
        var plain = Capture(ui);
        ui.Window.ChangeOverlay(_tool, overlay => overlay.Highlighted = box);
        ui.Frames();

        panel.Remove(box);
        ui.Frames();
        Assert.Equal(plain.Pixels, Capture(ui).Pixels);

        // Another tool's overlay replaces this one's; this one clearing then leaves the other's alone.
        var other = new object();
        ui.Window.ChangeOverlay(other, overlay => overlay.FlashesDamage = true);
        Assert.Same(other, ui.Window.Overlay?.Owner);
        ui.Window.ClearOverlay(_tool);
        Assert.Same(other, ui.Window.Overlay?.Owner);
        // Nothing left to show: the overlay goes by itself.
        ui.Window.ChangeOverlay(other, overlay => overlay.FlashesDamage = false);
        Assert.Null(ui.Window.Overlay);
    }

    [Fact]
    public void Flashing_shows_what_a_frame_redrew_fading_out_without_flashing_its_own_redraws()
    {
        var label = new Label("Before");
        using var ui = new UIHarness(new StackPanel { label, new Box { Height = 60 } }, new Size(200, 150));
        ui.Frames();
        var plain = Capture(ui);
        ui.Window.ChangeOverlay(_tool, overlay => overlay.FlashesDamage = true);
        // Flashing by itself shows nothing: no frame has redrawn anything yet.
        ui.Frames();
        Assert.Equal(plain.Pixels, Capture(ui).Pixels);

        label.Text = "After";
        var flashed = Capture(ui);
        Assert.True(ui.Window.HideOverlay(true));
        var unflashed = Capture(ui);
        Assert.True(IsTinted(unflashed, flashed, 3, 8, green: true), "the label's redrawn area is flashed green");
        Assert.Equal(Pixel(unflashed, 150, 120), Pixel(flashed, 150, 120));
        ui.Window.HideOverlay(false);

        // It fades out over its time and then stops asking for frames: its own redraws aren't flashed in turn.
        ui.Settle();
        Assert.Equal(0, ui.Frames());
        Assert.Equal(unflashed.Pixels, Capture(ui).Pixels);
    }

    [Fact]
    public void Picking_takes_the_pointer_from_the_app_highlights_what_it_is_over_and_a_click_picks_it()
    {
        var clicks = 0;
        var button = new Button("Save") { Width = 100, Height = 40 };
        button.Click += () => clicks++;
        using var ui = new UIHarness(new StackPanel { button }, new Size(200, 150));
        ui.Frames();
        Element? picked = null;
        var ended = 0;
        ui.Window.ChangeOverlay(_tool, overlay => overlay.StartPicking(element =>
        {
            picked = element;
            ended++;
        }));

        ui.Driver.MoveTo(new Point(50, 20));
        ui.Frames();
        Assert.NotNull(ui.Window.Overlay?.Hovered);
        Assert.False(button.IsPointerOver);
        ui.Driver.Click(new Point(50, 20));
        ui.Frames();

        Assert.Equal(1, ended);
        Assert.NotNull(picked);
        Assert.True(picked == button || picked!.Parent == button, $"picked {picked}");
        Assert.Equal(0, clicks);
        // Done: the overlay had nothing else to show, and the pointer is the app's again.
        Assert.Null(ui.Window.Overlay);
        ui.Driver.Click(new Point(50, 20));
        Assert.Equal(1, clicks);

        // Escape ends picking with nothing picked, and the key doesn't reach the app.
        ui.Window.ChangeOverlay(_tool, overlay => overlay.StartPicking(element =>
        {
            picked = element;
            ended++;
        }));
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal(2, ended);
        Assert.Null(picked);
        Assert.Null(ui.Window.Overlay);
    }

    private static CapturedFrame Capture(UIHarness ui) => ui.View.CaptureAsync().GetAwaiter().GetResult();

    private static (byte B, byte G, byte R, byte A) Pixel(CapturedFrame frame, float x, float y)
    {
        var px = (int)(x * frame.Scale);
        var py = (int)(y * frame.Scale);
        var i = (py * frame.PixelWidth + px) * 4;
        return (frame.Pixels[i], frame.Pixels[i + 1], frame.Pixels[i + 2], frame.Pixels[i + 3]);
    }

    /// <summary>Whether the pixel at (x, y) moved toward the channels given from what it was.</summary>
    private static bool IsTinted(CapturedFrame before, CapturedFrame after, float x, float y, bool red = false, bool green = false, bool blue = false)
    {
        var (b0, g0, r0, _) = Pixel(before, x, y);
        var (b1, g1, r1, _) = Pixel(after, x, y);
        if ((b0, g0, r0) == (b1, g1, r1)) return false;
        // The strongest channels of the tint lose least against the background.
        int Loss(byte from, byte to) => from - to;
        var losses = new[] { (red, Loss(r0, r1)), (green, Loss(g0, g1)), (blue, Loss(b0, b1)) };
        var tinted = losses.Where(l => l.Item1).Max(l => l.Item2);
        var others = losses.Where(l => !l.Item1).Select(l => l.Item2).DefaultIfEmpty(int.MinValue).Max();
        return tinted < others;
    }
}
