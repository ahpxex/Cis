using System.Numerics;
using Cis.Platform;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>Pages that run right to left, as a book in Arabic or Hebrew is bound.</summary>
public sealed partial class FlowDocumentReaderTests
{
    private static (UIHarness Ui, FlowDocumentReader Reader) OpenRightToLeft(Size size, bool checkFrames = true)
    {
        var (ui, reader) = Open(size, checkFrames: checkFrames);
        reader.PageProgression = PageProgression.RightToLeft;
        ui.Settle();
        return (ui, reader);
    }

    private static IAccessibilityText ReaderText(UIHarness ui)
    {
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        return Assert.Single(children).Text!;
    }

    /// <summary>Where the text at page <paramref name="page"/>'s start is drawn in the window, beside the pages shown if it isn't one.</summary>
    private static float PageX(UIHarness ui, FlowDocumentReader reader, int page)
    {
        var start = reader.Layout!.Pages[page].Start;
        return ReaderText(ui).GetBounds(new TextRange(start, start + 3)).X;
    }

    [Fact]
    public void Pages_that_run_right_to_left_put_a_spread_first_page_on_the_right_and_the_next_spread_to_the_left()
    {
        var (ui, reader) = OpenRightToLeft(new Size(900, 400));
        using var _ = ui;
        Assert.Equal(2, reader.PagesShown.Value);
        Assert.InRange(PageX(ui, reader, 0), 450, 900);
        Assert.InRange(PageX(ui, reader, 1), 0, 450);
        // The next spread waits to the left of the window, its first page nearer.
        Assert.InRange(PageX(ui, reader, 2), -450, 0);
        Assert.InRange(PageX(ui, reader, 3), -900, -450);

        // The spread draws as one that runs left to right with its pages swapped.
        var (ltr, ltrReader) = Open(new Size(900, 400));
        using var __ = ltr;
        Assert.Equal(PageProgression.LeftToRight, ltrReader.PageProgression);
        var width = ui.View.PixelWidth;
        var half = width / 2 * 4;
        for (var y = 0; y < ui.View.PixelHeight; y++)
        {
            var row = y * width * 4;
            Assert.True(ui.View.Pixels.Slice(row + half, half).SequenceEqual(ltr.View.Pixels.Slice(row, half)), $"Row {y}: the first page.");
            Assert.True(ui.View.Pixels.Slice(row, half).SequenceEqual(ltr.View.Pixels.Slice(row + half, half)), $"Row {y}: the second page.");
        }

        // A hit on either page finds the text on it.
        var text = ReaderText(ui);
        var pages = reader.Layout!.Pages;
        var onRight = text.GetOffsetAt(new Point(450 + s_margins.Left + 20, s_margins.Top + 30))!.Value;
        Assert.InRange(onRight, pages[0].Start, pages[1].Start - 1);
        var onLeft = text.GetOffsetAt(new Point(s_margins.Left + 20, s_margins.Top + 30))!.Value;
        Assert.InRange(onLeft, pages[1].Start, pages[2].Start - 1);
        var clicks = new List<int>();
        reader.TextClicked += clicks.Add;
        ui.Click(s_margins.Left + 20, s_margins.Top + 30);
        Assert.InRange(Assert.Single(clicks), pages[1].Start, pages[2].Start - 1);

        // Turning back to left to right puts them back.
        reader.PageProgression = PageProgression.LeftToRight;
        ui.Settle();
        Assert.InRange(PageX(ui, reader, 0), 0, 450);
        Assert.Equal(ltr.View.Pixels.ToArray(), ui.View.Pixels.ToArray());
    }

    [Fact]
    public void Pages_that_run_right_to_left_turn_on_with_the_left_arrow_and_slide_in_from_the_left()
    {
        var (ui, reader) = OpenRightToLeft(new Size(900, 400));
        using var _ = ui;
        var past = new List<int>();
        reader.TurnedPast += past.Add;

        var waiting = PageX(ui, reader, 2);
        var resting = 450 + s_margins.Left;
        Assert.True(ui.Press(Key.ArrowLeft));
        Assert.Equal(1, ui.Platform.RenderFrames());
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, ui.Platform.RenderFrames());
        // On its way from the left, to its place on the right.
        var sliding = PageX(ui, reader, 2);
        Assert.True(sliding > waiting + 1 && sliding < resting - 1, $"From {waiting} to {resting}, at {sliding}.");
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
        Assert.InRange(PageX(ui, reader, 2), 450, 900);

        void Press(Key key, int page)
        {
            Assert.True(ui.Press(key));
            ui.Settle();
            Assert.Equal(page, reader.Page.Value);
        }

        Press(Key.ArrowRight, 0);
        Press(Key.ArrowRight, 0);
        Assert.Equal([-1], past);
        // Down and up, Space and Page Down go on and back as ever.
        Press(Key.ArrowDown, 2);
        Press(Key.PageDown, 4);
        Press(Key.ArrowUp, 2);
        Press(Key.Space, 4);
        Press(Key.PageUp, 2);
    }

    [Fact]
    public void Pages_that_run_right_to_left_turn_on_with_a_swipe_to_the_right_and_a_wheel_turned_left()
    {
        var (ui, reader) = OpenRightToLeft(new Size(400, 300));
        using var _ = ui;
        var past = new List<int>();
        reader.TurnedPast += past.Add;

        // A swipe that pulls the pages to the right brings in the next one, from the left.
        Swipe(ui, -30, 0, GesturePhase.Began);
        Swipe(ui, -60, 0, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        Swipe(ui, 30, 0, GesturePhase.Began);
        Swipe(ui, 60, 0, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal(0, reader.Page.Value);
        // Back before the first page, it only gives a little, and goes past it.
        Swipe(ui, 50, 0, GesturePhase.Began);
        Swipe(ui, 80, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal([-1], past);
        Assert.Equal(0, reader.Page.Value);
        // Down goes on, as ever.
        Swipe(ui, 0, 40, GesturePhase.Began);
        Swipe(ui, 0, 60, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);

        void Wheel(float x, float y) =>
            ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(x, y), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));
        Wheel(-1, 0);
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
        Wheel(1, 0);
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        Wheel(0, 1);
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
    }

    [Fact]
    public void Turning_pages_that_run_right_to_left_allocates_nothing()
    {
        var (ui, _) = OpenRightToLeft(new Size(900, 400), checkFrames: false);
        using var __ = ui;
        void Turns()
        {
            ui.Press(Key.ArrowLeft);
            ui.Settle();
            ui.Press(Key.ArrowRight);
            ui.Settle();
        }
        for (var i = 0; i < 40; i++) Turns();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Turns));
    }
}
