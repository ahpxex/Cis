namespace Cis.UI.Tests;

/// <summary>
/// How a window reuses the display lists and glyph runs its elements stop drawing. The harness checks after every
/// frame that the scenes a renderer may still be drawing (the window's frame before; another window's last two, as
/// that window's render thread may be behind) still draw what they did.
/// </summary>
public class RecyclingTests
{
    // Measured code reads its inputs from arrays: in unoptimized builds, every read of a span over constant data
    // (a collection expression of ints or floats) allocates.
    private static readonly float[] s_resizeWidths = [300, 240, 170, 130, 170, 240];

    private static readonly string[] s_texts =
    [
        "A label that wraps onto a few lines",
        "Other words, broken elsewhere into lines",
        "Short",
    ];

    [Fact]
    public void An_element_moved_between_windows_never_has_the_one_reuse_what_the_others_scenes_hold()
    {
        var label = new Label(s_texts[0]) { Width = 90, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var first = new Box { label };
        using var ui = new UIHarness(first);
        var second = new Box();
        var other = new Window(second) { InitialSize = new Size(200, 150) };
        other.Open(ui.Platform, ui.Fonts);
        ui.Frames();

        for (var move = 0; move < 4; move++)
        {
            // The window it leaves draws one more frame without it and then stays idle: its render thread may still be
            // drawing the scene before, which holds the label's list and glyph runs, all the while the other window
            // draws the label changing.
            var (from, to) = move % 2 == 0 ? (first, second) : (second, first);
            from.Remove(label);
            to.Add(label);
            ui.Frames();
            for (var change = 1; change <= 6; change++)
            {
                label.Text = s_texts[(move + change) % s_texts.Length];
                label.Width = 60 + (change % 3 * 25);
                ui.Frames();
            }
        }
    }

    [Fact]
    public void Resizing_a_window_that_breaks_its_text_into_other_lines_allocates_nothing()
    {
        var label = new Label("Text in a window being resized breaks into other lines at each width it passes through.");
        using var ui = new UIHarness(label, new Size(300, 200), checkFrames: false);
        ui.Frames();
        var lines = new HashSet<int>();
        void Resize()
        {
            foreach (var width in s_resizeWidths)
            {
                ui.View.Resize(new Size(width, 200));
                ui.Platform.RenderFrames();
                lines.Add(label.Layout!.Lines.Length);
            }
        }
        Resize();
        Resize();
        Assert.True(lines.Count >= 3, $"The widths gave {lines.Count} different line counts.");
        Assert.Equal(0, Cis.Testing.Allocations.Measure(Resize));
    }
}
