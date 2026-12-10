using Cis.Platform;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>A drag selecting text that reaches an edge of the reader: the pages turn, or the column scrolls, and the selection follows.</summary>
public sealed partial class FlowDocumentReaderTests
{
    private static readonly TimeSpan s_tick = TimeSpan.FromMilliseconds(1);

    /// <summary>Lets the time a drag rests at an edge pass, then the turn's slide.</summary>
    private static void RestAtEdge(UIHarness ui)
    {
        ui.Platform.AdvanceTime(FlowDocumentReader.EdgeTurnDelay);
        ui.Settle();
    }

    [Fact]
    public void A_drag_selecting_text_that_rests_at_an_edge_of_the_pages_turns_them_and_selects_onto_them()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var pages = reader.Layout!.Pages;
        var past = new List<int>();
        reader.TurnedPast += past.Add;

        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        var start = reader.Selection.Start;
        // In the middle, the drag selects and the pages stay.
        ui.Move(200, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        Assert.Equal(0, reader.Page.Value);
        Assert.True(reader.Selection.End > start);

        // At the right edge, they turn once it has rested there a moment, and again after each moment.
        ui.Move(398, 150, buttons: PointerButtons.Primary);
        ui.Platform.AdvanceTime(FlowDocumentReader.EdgeTurnDelay - s_tick);
        ui.Frames();
        Assert.Equal(0, reader.Page.Value);
        ui.Platform.AdvanceTime(s_tick);
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        Assert.Equal(start, reader.Selection.Start);
        Assert.InRange(reader.Selection.End, pages[1].Start, pages[2].Start);
        RestAtEdge(ui);
        Assert.Equal(2, reader.Page.Value);
        Assert.InRange(reader.Selection.End, pages[2].Start, pages[3].Start);

        // Away from the edge, they stop.
        ui.Move(200, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        RestAtEdge(ui);
        Assert.Equal(2, reader.Page.Value);

        // At the left edge, they turn back, the selection with them, but not back past the first page.
        ui.Move(2, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        Assert.Equal(1, reader.Page.Value);
        Assert.InRange(reader.Selection.End, pages[1].Start, pages[2].Start);
        RestAtEdge(ui);
        RestAtEdge(ui);
        Assert.Equal(0, reader.Page.Value);
        Assert.Empty(past);

        // Let go at an edge, they stay.
        ui.Move(398, 150, buttons: PointerButtons.Primary);
        ui.Up(398, 150);
        RestAtEdge(ui);
        Assert.Equal(0, reader.Page.Value);
        Assert.Equal(start, reader.Selection.Start);

        // Nor on past the last page.
        reader.Position = pages[^1].Start;
        ui.Settle();
        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        ui.Move(398, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        RestAtEdge(ui);
        ui.Up(398, 150);
        Assert.Equal(pages.Length - 1, reader.Page.Value);
        Assert.Empty(past);
    }

    [Fact]
    public void Pages_a_drag_turned_turn_again_only_once_it_has_rested_a_moment_after_they_came_to_rest()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        ui.Move(398, 150, buttons: PointerButtons.Primary);
        ui.Platform.AdvanceTime(FlowDocumentReader.EdgeTurnDelay);
        // The pages slide; the pointer moves on a little at the edge meanwhile.
        ui.Platform.RenderFrames();
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        ui.Platform.RenderFrames();
        ui.Move(397, 151, buttons: PointerButtons.Primary);
        ui.Platform.AdvanceTime(FlowDocumentReader.TurnDuration);
        ui.Platform.RenderFrames();
        Assert.Equal(0, ui.Platform.RenderFrames());
        Assert.Equal(1, reader.Page.Value);

        // A moment from when they came to rest, not from when it moved.
        ui.Platform.AdvanceTime(FlowDocumentReader.EdgeTurnDelay - s_tick);
        ui.Frames();
        Assert.Equal(1, reader.Page.Value);
        ui.Platform.AdvanceTime(s_tick);
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
        ui.Up(397, 151);
    }

    [Fact]
    public void A_click_near_an_edge_that_jitters_neither_turns_nor_scrolls()
    {
        foreach (var mode in new[] { ReadingMode.Paged, ReadingMode.Scroll })
        {
            var (ui, reader) = Open(new Size(400, 300), mode: mode);
            using var _ = ui;
            var layout = reader.Layout!;
            reader.Position = layout.Pages[2].Start;
            ui.Settle();
            var position = reader.Position;
            var top = ColumnTop(reader);
            // On text near the top of the column, or the right of the page, moving by less than a point.
            var at = mode == ReadingMode.Scroll ? new Point(200, s_margins.Top + 4) : new Point(398 - s_margins.Right, 150);
            ui.Down(at.X, at.Y);
            ui.Move(at.X + 0.5f, at.Y + 0.5f, buttons: PointerButtons.Primary);
            for (var i = 0; i < 40; i++)
            {
                ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(16));
                ui.Platform.RenderFrames();
            }
            Assert.Equal(top, ColumnTop(reader));
            Assert.Equal(position, reader.Position);
            Assert.Equal(0, reader.Selection.Length);
            ui.Up(at.X + 0.5f, at.Y + 0.5f);
            ui.Settle();
            Assert.Equal(position, reader.Position);
        }
    }

    [Fact]
    public void Pages_that_run_right_to_left_turn_on_at_the_left_edge_of_a_drag()
    {
        var (ui, reader) = OpenRightToLeft(new Size(400, 300));
        using var _ = ui;
        ui.Down(200, s_margins.Top + 8);
        ui.Move(2, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        Assert.Equal(1, reader.Page.Value);
        ui.Move(398, 150, buttons: PointerButtons.Primary);
        RestAtEdge(ui);
        Assert.Equal(0, reader.Page.Value);
        ui.Up(398, 150);
    }

    [Fact]
    public void A_drag_selecting_text_at_an_edge_of_a_column_scrolls_it_the_faster_the_further_past_and_selects_on()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var past = new List<int>();
        reader.TurnedPast += past.Add;

        float Scrolled(int frames)
        {
            var before = ColumnTop(reader);
            for (var i = 0; i < frames; i++)
            {
                ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(16));
                ui.Platform.RenderFrames();
            }
            return ColumnTop(reader) - before;
        }

        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        var start = reader.Selection.Start;
        ui.Move(200, 150, buttons: PointerButtons.Primary);
        Assert.Equal(0, Scrolled(5));

        // Just inside the bottom edge, then well past it: it scrolls down, faster.
        ui.Move(200, 300 - (FlowDocumentReader.EdgeZone / 2), buttons: PointerButtons.Primary);
        var slow = Scrolled(10);
        Assert.True(slow > 0, $"Scrolled {slow}.");
        var selected = reader.Selection.End;
        ui.Move(200, 300 + 60, buttons: PointerButtons.Primary);
        var fast = Scrolled(10);
        Assert.True(fast > slow * 2, $"Scrolled {fast} past the edge, {slow} inside it.");
        Assert.True(reader.Selection.End > selected);
        Assert.Equal(start, reader.Selection.Start);
        // The selection's end is what is under the pointer: the bottom line's.
        Assert.True(reader.Selection.End >= reader.Position);

        // Back in the middle, it stops, and asks for no frames.
        ui.Move(200, 150, buttons: PointerButtons.Primary);
        Assert.Equal(0, Scrolled(3));
        Assert.Equal(0, ui.Platform.RenderFrames());

        // At the top, it scrolls back up.
        ui.Move(200, -40, buttons: PointerButtons.Primary);
        Assert.True(Scrolled(10) < 0);

        // At the end of the column it rests there, not past it.
        ui.Move(200, 300 + 200, buttons: PointerButtons.Primary);
        Scrolled(400);
        Assert.Equal(0, Scrolled(3));
        Assert.Empty(past);
        var layout = reader.Layout!;
        Assert.InRange(reader.Selection.End, layout.GetLineRange(layout.LineCount - 1).Start, layout.Document.Text.Length);

        // Let go, it stops.
        ui.Move(200, -40, buttons: PointerButtons.Primary);
        ui.Up(200, -40);
        Assert.Equal(0, Scrolled(3));
    }

    /// <summary>How far the column is scrolled: the top of the line at the position.</summary>
    private static float ColumnTop(FlowDocumentReader reader) => reader.Layout!.GetLineBounds(reader.Layout.GetLineIndex(reader.Position)).Top;

    [Fact]
    public void Scrolling_a_column_at_its_edge_while_selecting_allocates_nothing()
    {
        var (ui, reader) = Open(new Size(400, 300), checkFrames: false, mode: ReadingMode.Scroll);
        using var _ = ui;
        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        void Drag(float y)
        {
            ui.Move(200, y, buttons: PointerButtons.Primary);
            for (var i = 0; i < 8; i++)
            {
                ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(16));
                ui.Platform.RenderFrames();
            }
        }
        void UpAndDown()
        {
            Drag(310);
            Drag(-10);
        }
        Drag(310);
        for (var i = 0; i < 40; i++) UpAndDown();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(UpAndDown));
        Assert.True(reader.Selection.Length > 0);
    }
}
