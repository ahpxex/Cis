using Cis.Graphics;
using Cis.Platform;
using Cis.Testing;
using Cis.Text;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Highlights: ranges marked behind the text, drawn again only where they change, and brought into view.</summary>
public sealed partial class FlowDocumentReaderTests
{
    private static readonly Brush s_marker = Brush.Solid(Color.FromRgba(255, 214, 0, 110));
    private static readonly Brush s_found = Brush.Solid(Color.FromRgba(255, 120, 0, 90));

    [Fact]
    public void Highlights_draw_under_the_selection_and_the_text_on_pages()
    {
        var (ui, reader) = Open(new Size(640, 300), Book(paragraphs: 12));
        using var _ = ui;
        reader.Spread = PageSpread.Two;
        var document = reader.Layout!.Document;
        // One over a page's break, one under the selection's end, and one past the text's end, cut at it.
        reader.Highlights =
        [
            new TextHighlight(new TextRange(document.BlockStart(1) + 5, document.BlockStart(1) + 60), s_marker),
            new TextHighlight(new TextRange(document.BlockStart(2) + 20, document.BlockStart(2) + 90), s_found),
            new TextHighlight(new TextRange(document.Text.Length - 3, document.Text.Length), s_marker),
        ];
        reader.Select(new TextRange(document.BlockStart(2), document.BlockStart(2) + 40));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reader-highlights");
    }

    [Fact]
    public void Highlights_draw_in_a_scrolled_column_wherever_it_is_scrolled()
    {
        var (ui, reader) = Open(new Size(400, 300), Book(paragraphs: 12), mode: ReadingMode.Scroll);
        using var _ = ui;
        var layout = reader.Layout!;
        var start = layout.Document.BlockStart(3);
        reader.Highlights = [new TextHighlight(new TextRange(start, start + 30), s_marker)];
        reader.BringIntoView(new TextRange(start, start + 30));
        ui.Settle();
        // The marker's yellow shows where its first line is drawn.
        var line = layout.GetLineBounds(layout.GetLineIndex(start));
        var scroller = (Scroller)reader.GetChild(1);
        var y = line.Center.Y + s_margins.Top - scroller.Offset.Y;
        Assert.InRange(y, 0, 300);
        Assert.True(Yellow(ui, new Rect(0, y - 2, 400, 4)) > 20);
        // Taken away, it is gone.
        reader.Highlights = [];
        ui.Settle();
        Assert.Equal(0, Yellow(ui, new Rect(0, y - 2, 400, 4)));
    }

    [Fact]
    public void Changing_highlights_draws_again_only_the_pages_where_what_is_marked_changed()
    {
        var (ui, reader) = Open(new Size(640, 300), Book(paragraphs: 30));
        using var _ = ui;
        reader.Spread = PageSpread.Two;
        ui.Settle();
        var layout = reader.Layout!;
        var left = layout.Pages[reader.Page.Value];
        var right = layout.Pages[reader.Page.Value + 1];
        var onLeft = new TextHighlight(new TextRange(left.Start + 10, left.Start + 30), s_marker);
        var onRight = new TextHighlight(new TextRange(right.Start + 10, right.Start + 30), s_marker);
        reader.Highlights = [onLeft];
        ui.Settle();

        // One added on the right page: only it is drawn again.
        reader.Highlights = [onLeft, onRight];
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.True(ui.View.LastDamage is { } damage && damage.Left >= 320, $"damage {ui.View.LastDamage}");

        // The same marks in another list: nothing is drawn again.
        reader.Highlights = [onLeft, onRight];
        Assert.Equal(0, ui.Platform.RenderFrames());

        // One on a page two spreads on, not shown: nothing shown changes.
        var later = layout.Pages[reader.Page.Value + 4];
        reader.Highlights = [onLeft, onRight, new TextHighlight(new TextRange(later.Start, later.Start + 20), s_found)];
        Assert.Equal(0, ui.Platform.RenderFrames());

        // The left one's brush changes: only the left page.
        reader.Highlights = [onLeft with { Brush = s_found }, onRight, reader.Highlights[2]];
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.True(ui.View.LastDamage is { } leftDamage && leftDamage.Right <= 320, $"damage {ui.View.LastDamage}");
        ui.Settle();
    }

    [Fact]
    public void A_scrolled_column_draws_again_only_when_a_change_reaches_the_lines_it_drew()
    {
        var (ui, reader) = Open(new Size(400, 300), Book(paragraphs: 40), mode: ReadingMode.Scroll);
        using var _ = ui;
        var document = reader.Layout!.Document;
        var end = document.Text.Length;
        reader.Highlights = [new TextHighlight(new TextRange(end - 40, end - 10), s_marker)];
        Assert.Equal(0, ui.Platform.RenderFrames());
        reader.Highlights = [new TextHighlight(new TextRange(10, 40), s_marker)];
        Assert.Equal(1, ui.Platform.RenderFrames());
        ui.Settle();
    }

    [Fact]
    public void Bringing_a_range_into_view_turns_to_it_or_scrolls_to_it_and_leaves_the_selection()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var layout = reader.Layout!;
        var moves = new List<int>();
        reader.PositionChanged += moves.Add;
        reader.Select(new TextRange(5, 9));
        var target = layout.Document.BlockStart(25) + 12;
        reader.BringIntoView(new TextRange(target, target + 8));
        ui.Settle();
        Assert.Equal(layout.PageOf(target), reader.Page.Value);
        Assert.Equal([layout.Pages[reader.Page.Value].Start], moves);
        Assert.Equal(new TextRange(5, 9), reader.Selection);
        // Already shown: nothing moves.
        reader.BringIntoView(new TextRange(target, target + 8));
        Assert.Single(moves);

        // Scrolled: as little as shows it, from above and from below.
        reader.Mode = ReadingMode.Scroll;
        ui.Settle();
        var scroller = (Scroller)reader.GetChild(1);
        var early = layout.Document.BlockStart(2);
        reader.BringIntoView(new TextRange(early, early + 5));
        ui.Settle();
        var line = layout.GetLineBounds(layout.GetLineIndex(early));
        Assert.Equal(line.Top + s_margins.Top, scroller.Offset.Y, 0.01f);
        var late = layout.Document.BlockStart(30);
        reader.BringIntoView(new TextRange(late, late + 5));
        ui.Settle();
        var lateLine = layout.GetLineBounds(layout.GetLineIndex(late));
        Assert.Equal(lateLine.Bottom + s_margins.Top - scroller.ViewportSize.Height, scroller.Offset.Y, 0.01f);
        Assert.Equal(reader.Position, moves[^1]);

        Assert.Throws<ArgumentOutOfRangeException>(() => reader.BringIntoView(new TextRange(0, layout.Document.Text.Length + 1)));
    }

    [Fact]
    public void A_range_brought_into_view_before_the_reader_is_set_out_opens_there()
    {
        var reader = new FlowDocumentReader { PageMargins = s_margins };
        using var ui = new UIHarness(reader, new Size(400, 300));
        var layout = new FlowDocumentLayout(Book(), ui.Fonts, s_settings, 300, 300);
        reader.Layout = layout;
        var target = layout.Document.BlockStart(20);
        reader.BringIntoView(new TextRange(target, target + 4));
        ui.Settle();
        Assert.Equal(layout.PageOf(target), reader.Page.Value);
    }

    [Fact]
    public void The_control_function_follows_a_signal_of_highlights()
    {
        var marks = new Reactive.Signal<IReadOnlyList<TextHighlight>>([]);
        FlowDocumentReader? reader = null;
        FlowDocumentLayout? book = null;
        var window = Window("Reader", new Size(400, 300), content: () => reader = FlowDocumentReader(Bind(() => book), highlights: marks, pageMargins: s_margins));
        using var ui = new UIHarness(window);
        ui.Settle();
        marks.Value = [new TextHighlight(new TextRange(0, 10), s_marker)];
        Assert.Same(marks.Value, reader!.Highlights);
    }

    [Fact]
    public void Turning_pages_with_highlights_allocates_nothing()
    {
        var (ui, reader) = Open(new Size(900, 400), checkFrames: false);
        using var _ = ui;
        var layout = reader.Layout!;
        reader.Highlights = Enumerable.Range(0, 200).Select(i => new TextHighlight(new TextRange(i * 50, (i * 50) + 12), s_marker)).ToArray();
        void Turns()
        {
            ui.Press(Key.ArrowRight);
            ui.Settle();
            ui.Press(Key.ArrowLeft);
            ui.Settle();
        }
        for (var i = 0; i < 40; i++) Turns();
        Assert.True(layout.Document.Text.Length > 200 * 50);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Turns));
    }

    /// <summary>
    /// A highlight with a foreground is drawn over the text, and the text it covers again in its foreground, on pages
    /// and in a column: a mark in a pair of colors, as a high contrast theme's highlight and its text are; without one,
    /// the text reads through it in its own color.
    /// </summary>
    [Theory]
    [InlineData(ReadingMode.Paged)]
    [InlineData(ReadingMode.Scroll)]
    public void A_highlight_with_a_foreground_draws_the_text_it_covers_in_it(ReadingMode mode)
    {
        var (ui, reader) = Open(new Size(400, 300), Book(paragraphs: 3), mode: mode);
        using var _ = ui;
        var document = reader.Layout!.Document;
        var range = new TextRange(document.BlockStart(0), document.BlockStart(0) + 40);
        var blue = Brush.Solid(Color.FromRgb(0, 0, 255));
        reader.Highlights = [new TextHighlight(range, blue, Brush.Solid(Color.FromRgb(255, 0, 0)))];
        ui.Settle();
        var whole = new Rect(0, 0, 400, 300);
        Assert.True(Count(ui, whole, (r, g, b) => r < 30 && g < 30 && b > 225) > 200);
        Assert.True(Count(ui, whole, (r, g, b) => r > 225 && g < 30 && b < 30) > 20);

        // Without, the text is drawn over it in its own color.
        reader.Highlights = [new TextHighlight(range, blue)];
        ui.Settle();
        Assert.True(Count(ui, whole, (r, g, b) => r < 30 && g < 30 && b > 225) > 200);
        Assert.Equal(0, Count(ui, whole, (r, g, b) => r > 225 && g < 30 && b < 30));
    }

    /// <summary>How many pixels in <paramref name="area"/> (logical units) <paramref name="matches"/> takes, by their red, green and blue.</summary>
    private static int Count(UIHarness ui, Rect area, Func<byte, byte, byte, bool> matches)
    {
        var view = ui.View;
        var scale = view.PixelWidth / ui.Window.ContentArea.Width;
        var pixels = view.Pixels;
        var count = 0;
        for (var y = Math.Max(0, (int)(area.Top * scale)); y < Math.Min(view.PixelHeight, (int)(area.Bottom * scale)); y++)
        {
            for (var x = Math.Max(0, (int)(area.Left * scale)); x < Math.Min(view.PixelWidth, (int)(area.Right * scale)); x++)
            {
                var i = ((y * view.PixelWidth) + x) * 4;
                // BGRA.
                if (matches(pixels[i + 2], pixels[i + 1], pixels[i])) count++;
            }
        }
        return count;
    }

    /// <summary>How many pixels in <paramref name="area"/> (logical units) are the markers' yellow: red and green high, blue low.</summary>
    private static int Yellow(UIHarness ui, Rect area) => Count(ui, area, static (r, g, b) => r > 200 && g > 180 && b < 170);
}
