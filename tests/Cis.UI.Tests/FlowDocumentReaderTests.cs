using System.Numerics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The reading surface: turning pages (keys, swipes, the wheel) and scrolling, a position that holds through resizes
/// and mode changes, selecting and copying, and what assistive technology reads. Every harness frame also checks the
/// damage, that scenes the renderer may still draw are left alone (pages share layouts' glyph runs), and the
/// accessibility notices.
/// </summary>
public sealed partial class FlowDocumentReaderTests
{
    private static readonly FlowSettings s_settings = new() { Size = 14, LineHeight = 1.4f };
    private static readonly Thickness s_margins = new(20, 16);

    private static readonly string[] s_words =
    [
        "It", "is", "a", "truth", "universally", "acknowledged,", "that", "single", "man", "in", "possession", "of", "good",
        "fortune,", "must", "be", "want", "wife.", "However", "little", "known", "the", "feelings", "or", "views", "such",
        "may", "on", "his", "first", "entering", "neighbourhood,", "this", "so", "well", "fixed", "minds", "surrounding",
        "families,", "he", "considered", "as", "rightful", "property", "some", "one", "other", "their", "daughters.",
    ];

    /// <summary>A few chapters: a heading, then paragraphs of <paramref name="words"/> words or up to twice as many.</summary>
    private static FlowDocument Book(int paragraphs = 40, int words = 40)
    {
        var random = new Random(7);
        var blocks = new List<Block>();
        for (var i = 0; i < paragraphs; i++)
        {
            if (i % 10 == 0)
            {
                blocks.Add(new TextBlock($"Chapter {(i / 10) + 1}", role: BlockRole.Heading, headingLevel: 2, scale: 1.4f,
                    spacing: new BlockSpacing(Above: 1.5f, Below: 0.5f, KeepWithNext: true)));
                continue;
            }
            var text = Enumerable.Range(0, words + random.Next(words)).Select(_ => s_words[random.Next(s_words.Length)]);
            blocks.Add(new TextBlock(string.Join(' ', text), firstLineIndent: 1, spacing: new BlockSpacing(Below: 0.4f)));
        }
        return new FlowDocument(blocks, "en");
    }

    private static (UIHarness Ui, FlowDocumentReader Reader) Open(Size size, FlowDocument? document = null, bool checkFrames = true,
        ReadingMode mode = ReadingMode.Paged, KeyBindingStyle keys = KeyBindingStyle.Pc, bool reducesMotion = false)
    {
        var reader = new FlowDocumentReader { PageMargins = s_margins, Mode = mode };
        var ui = new UIHarness(reader, size, new HeadlessOptions { KeyBindings = keys, ReducesMotion = reducesMotion }, checkFrames);
        reader.Layout = new FlowDocumentLayout(document ?? Book(), ui.Fonts, s_settings, 300, 300);
        ui.Settle();
        Assert.True(reader.Focus());
        ui.Settle();
        return (ui, reader);
    }

    private static KeyModifiers Shortcut(UIHarness ui) => ui.Platform.KeyBindings.ShortcutModifier();

    /// <summary>How many dark pixels (text) the window shows in <paramref name="area"/>, in logical units.</summary>
    private static int Ink(UIHarness ui, Rect area)
    {
        var view = ui.View;
        var scale = view.PixelWidth / ui.Window.ContentArea.Width;
        var pixels = view.Pixels;
        var count = 0;
        for (var y = (int)(area.Top * scale); y < Math.Min(view.PixelHeight, (int)(area.Bottom * scale)); y++)
        {
            for (var x = (int)(area.Left * scale); x < Math.Min(view.PixelWidth, (int)(area.Right * scale)); x++)
            {
                var i = ((y * view.PixelWidth) + x) * 4;
                if (pixels[i] + pixels[i + 1] + pixels[i + 2] < 3 * 110) count++;
            }
        }
        return count;
    }

    private static void Swipe(UIHarness ui, float dx, float dy, GesturePhase phase) =>
        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(dx, dy), ScrollUnit.Logical, phase, false, KeyModifiers.None, ui.Platform.Time));

    [Fact]
    public void Keys_turn_pages_and_the_position_follows_them()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var layout = reader.Layout!;
        var pages = layout.Pages;
        Assert.Equal(1, reader.PagesShown.Value);
        Assert.True(pages.Length > 5, $"The book has {pages.Length} pages.");
        Assert.Equal(pages.Length, reader.PageCount.Value);
        var moves = new List<int>();
        var past = new List<int>();
        reader.PositionChanged += moves.Add;
        reader.TurnedPast += past.Add;

        void Press(Key key, int page, KeyModifiers modifiers = KeyModifiers.None)
        {
            Assert.True(ui.Press(key, modifiers));
            ui.Settle();
            Assert.Equal(page, reader.Page.Value);
        }

        Press(Key.ArrowRight, 1);
        Assert.Equal(pages[1].Start, reader.Position);
        Press(Key.Space, 2);
        Press(Key.PageDown, 3);
        Press(Key.Space, 2, KeyModifiers.Shift);
        Press(Key.ArrowLeft, 1);
        Press(Key.PageUp, 0);
        Assert.Empty(past);
        Press(Key.ArrowLeft, 0);
        Assert.Equal([-1], past);
        Press(Key.End, pages.Length - 1);
        Press(Key.ArrowRight, pages.Length - 1);
        Assert.Equal([-1, 1], past);
        Press(Key.Home, 0);
        Assert.Equal([pages[1].Start, pages[2].Start, pages[3].Start, pages[2].Start, pages[1].Start, 0, pages[^1].Start, 0], moves);
        // Keys with modifiers are shortcuts, not turns.
        Assert.False(ui.Press(Key.ArrowRight, KeyModifiers.Alt));
    }

    [Fact]
    public void A_turn_slides_the_pages_into_the_picture_going_straight_there_shows()
    {
        var (ui, _) = Open(new Size(400, 300));
        using var __ = ui;
        ui.Press(Key.ArrowRight);
        Assert.Equal(1, ui.Platform.RenderFrames());
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, ui.Platform.RenderFrames());
        // Mid-slide, the new page hasn't reached its place: its first line isn't where it will rest.
        var sliding = ui.View.Pixels.ToArray();
        ui.Settle();
        var turned = ui.View.Pixels.ToArray();
        Assert.NotEqual(sliding, turned);

        var (other, otherReader) = Open(new Size(400, 300));
        using var ___ = other;
        otherReader.Position = otherReader.Layout!.Pages[1].Start;
        other.Settle();
        Assert.Equal(1, otherReader.Page.Value);
        Assert.Equal(other.View.Pixels.ToArray(), turned);
    }

    [Fact]
    public void While_the_user_asks_for_less_motion_a_turn_shows_the_page_at_once_and_a_swipe_still_follows_the_fingers()
    {
        var (ui, reader) = Open(new Size(400, 300), reducesMotion: true);
        using var __ = ui;
        var (other, otherReader) = Open(new Size(400, 300));
        using var ___ = other;
        otherReader.Position = otherReader.Layout!.Pages[1].Start;
        other.Settle();

        // One frame, with the page in its place, and no more asked for.
        ui.Press(Key.ArrowRight);
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
        Assert.Equal(1, reader.Page.Value);
        Assert.Equal(other.View.Pixels.ToArray(), ui.View.Pixels.ToArray());

        // The pages move under the fingers (that is the user's own motion), and go straight back when let go short.
        Swipe(ui, 10, 0, GesturePhase.Began);
        Swipe(ui, 20, 0, GesturePhase.Changed);
        ui.Platform.RenderFrames();
        Assert.NotEqual(other.View.Pixels.ToArray(), ui.View.Pixels.ToArray());
        Swipe(ui, 0, 0, GesturePhase.Ended);
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
        Assert.Equal(other.View.Pixels.ToArray(), ui.View.Pixels.ToArray());
    }

    [Fact]
    public void A_swipe_drags_the_pages_and_turns_them_once_far_enough_and_the_wheel_turns_one_a_line()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        // Not far enough: the pages slide back.
        Swipe(ui, 10, 0, GesturePhase.Began);
        Swipe(ui, 20, 0, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal(0, reader.Page.Value);
        // Far enough, on, then back; momentum after the fingers left changes nothing.
        Swipe(ui, 30, 0, GesturePhase.Began);
        Swipe(ui, 60, 0, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(40, 0), ScrollUnit.Logical, GesturePhase.Changed, true, KeyModifiers.None, ui.Platform.Time));
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        Swipe(ui, 0, -40, GesturePhase.Began);
        Swipe(ui, 0, -60, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal(0, reader.Page.Value);
        // A swipe back before the first page only gives a little, and goes past it.
        var past = new List<int>();
        reader.TurnedPast += past.Add;
        Swipe(ui, -50, 0, GesturePhase.Began);
        Swipe(ui, -80, 0, GesturePhase.Ended);
        ui.Settle();
        Assert.Equal([-1], past);
        Assert.Equal(0, reader.Page.Value);

        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(0, 1), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));
        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(0, 1), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
    }

    [Fact]
    public void A_wide_reader_shows_two_pages_and_turns_both()
    {
        var (ui, reader) = Open(new Size(900, 400));
        using var _ = ui;
        Assert.Equal(2, reader.PagesShown.Value);
        Assert.True(Ink(ui, new Rect(0, 0, 450, 400)) > 0);
        Assert.True(Ink(ui, new Rect(450, 0, 450, 400)) > 0);
        ui.Press(Key.ArrowRight);
        ui.Settle();
        Assert.Equal(2, reader.Page.Value);
        var position = reader.Layout!.Pages[2].Start;
        Assert.Equal(position, reader.Position);
        // One page to a spread, the column is wider: the page holding the same text shows.
        reader.Spread = PageSpread.One;
        ui.Settle();
        Assert.Equal(1, reader.PagesShown.Value);
        Assert.Equal(position, reader.Position);
        Assert.Equal(reader.Layout.PageOf(position), reader.Page.Value);
    }

    [Fact]
    public void Shift_with_the_arrows_extends_the_selection_by_character_word_and_line_and_keeps_its_x_up_and_down()
    {
        var (ui, reader) = Open(new Size(400, 900));
        using var _ = ui;
        var layout = reader.Layout!;
        var anchor = layout.Document.BlockStart(1) + 3;
        reader.Select(new TextRange(anchor, anchor));
        var shift = KeyModifiers.Shift;

        for (var i = 0; i < 3; i++) ui.Press(Key.ArrowRight, shift);
        Assert.Equal(new TextRange(anchor, anchor + 3), reader.Selection);
        ui.Press(Key.ArrowLeft, shift);
        Assert.Equal(new TextRange(anchor, anchor + 2), reader.Selection);
        ui.Press(Key.ArrowRight, shift | KeyModifiers.Control);
        Assert.Equal(layout.GetNextWordEnd(anchor + 2), reader.Selection.End);

        // Down through the paragraph's short last line into the next, and back up: the x it had when it began moving
        // is kept, so it lands back at the end of the long line it started from rather than the short line's x.
        var last = layout.GetLineIndex(layout.Document.BlockStart(2) - 1);
        var start = layout.GetLineStart(last - 1).Offset;
        Assert.Equal(0, layout.PageOf(layout.Document.BlockStart(3)));
        reader.Select(new TextRange(start, start));
        ui.Press(Key.End, shift);
        var longEnd = reader.Selection.End;
        Assert.True(layout.GetCaretBounds(layout.GetLineEnd(last)).X < layout.GetCaretBounds(layout.GetLineEnd(last - 1)).X - 40, "The last line should be short.");
        // Each lands at or before its line's end, so reading the line back takes the end as the line's own.
        ui.Press(Key.ArrowDown, shift);
        Assert.Equal(last, layout.GetLineIndex(new TextPosition(reader.Selection.End, CaretAffinity.Upstream)));
        ui.Press(Key.ArrowDown, shift);
        Assert.Equal(last + 1, layout.GetLineIndex(new TextPosition(reader.Selection.End, CaretAffinity.Upstream)));
        ui.Press(Key.ArrowUp, shift);
        ui.Press(Key.ArrowUp, shift);
        Assert.Equal(new TextRange(start, longEnd), reader.Selection);
        reader.Select(new TextRange(anchor, anchor));

        // Home and End: the line's ends, back past the anchor and on again.
        ui.Press(Key.Home, shift);
        Assert.Equal(new TextRange(layout.GetLineStart(layout.GetLineIndex(anchor)).Offset, anchor), reader.Selection);
        ui.Press(Key.End, shift);
        Assert.Equal(new TextRange(anchor, layout.GetLineEnd(layout.GetLineIndex(anchor)).Offset), reader.Selection);
        Assert.Equal(0, reader.Page.Value);
        Assert.Equal(reader.SelectedText, layout.Document.Text[reader.Selection.Start..reader.Selection.End]);
    }

    [Fact]
    public void Extending_with_nothing_selected_starts_from_the_page_shown_and_turns_pages_as_the_selection_goes_on()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var layout = reader.Layout!;
        reader.Select(new TextRange(layout.Document.BlockStart(1), layout.Document.BlockStart(1)));
        for (var i = 0; i < 3; i++)
        {
            ui.Press(Key.ArrowRight);
            ui.Settle();
        }
        var page = reader.Page.Value;
        Assert.True(page > 0);

        // The caret was left on the first page: the selection starts where this page does, and the page stays.
        ui.Press(Key.ArrowRight, KeyModifiers.Shift);
        ui.Settle();
        var start = layout.Pages[page].Start;
        Assert.Equal(page, reader.Page.Value);
        Assert.Equal(start, reader.Selection.Start);
        Assert.Equal(layout.GetNextCharacterBoundary(start), reader.Selection.End);

        // A page on: the same place on the next page, which is shown.
        ui.Press(Key.PageDown, KeyModifiers.Shift);
        ui.Settle();
        Assert.Equal(page + 1, reader.Page.Value);
        Assert.Equal(page + 1, layout.PageOf(reader.Selection.End));
        Assert.Equal(start, reader.Selection.Start);
        // And back.
        ui.Press(Key.PageUp, KeyModifiers.Shift);
        ui.Settle();
        Assert.Equal(page, reader.Page.Value);
        Assert.Equal(start, reader.Selection.Start);
    }

    [Fact]
    public void With_Apple_keys_Option_Command_and_Home_and_End_extend_by_word_line_and_document()
    {
        var (ui, reader) = Open(new Size(400, 300), keys: KeyBindingStyle.Apple);
        using var _ = ui;
        var layout = reader.Layout!;
        var text = layout.Document.Text;
        var anchor = layout.Document.BlockStart(1) + 3;
        reader.Select(new TextRange(anchor, anchor));
        var shift = KeyModifiers.Shift;

        ui.Press(Key.ArrowRight, shift | KeyModifiers.Alt);
        Assert.Equal(new TextRange(anchor, layout.GetNextWordEnd(anchor)), reader.Selection);
        // To the line's right end, and again: it stays at the end of the same line.
        ui.Press(Key.ArrowRight, shift | KeyModifiers.Meta);
        var end = layout.GetLineEnd(layout.GetLineIndex(anchor)).Offset;
        Assert.Equal(new TextRange(anchor, end), reader.Selection);
        ui.Press(Key.ArrowRight, shift | KeyModifiers.Meta);
        Assert.Equal(new TextRange(anchor, end), reader.Selection);
        // The paragraph's end, before the line feed after it.
        ui.Press(Key.ArrowDown, shift | KeyModifiers.Alt);
        Assert.Equal(new TextRange(anchor, layout.Document.BlockStart(2) - 1), reader.Selection);

        // To the end of the book, which is shown; then to its start, past the anchor.
        ui.Press(Key.End, shift);
        ui.Settle();
        Assert.Equal(new TextRange(anchor, text.Length), reader.Selection);
        Assert.Equal(reader.PageCount.Value - 1, reader.Page.Value);
        ui.Press(Key.ArrowUp, shift | KeyModifiers.Meta);
        ui.Settle();
        Assert.Equal(new TextRange(0, anchor), reader.Selection);
        Assert.Equal(0, reader.Page.Value);
    }

    [Theory]
    [InlineData(KeyBindingStyle.Apple)]
    [InlineData(KeyBindingStyle.Pc)]
    public void In_a_document_of_no_blocks_every_extending_key_selects_nothing(KeyBindingStyle keys)
    {
        var (ui, reader) = Open(new Size(400, 300), new FlowDocument([], "en"), keys: keys);
        using var _ = ui;
        var modifiers = keys == KeyBindingStyle.Apple
            ? new[] { KeyModifiers.Alt, KeyModifiers.Meta }
            : [KeyModifiers.Control];
        foreach (var key in new[] { Key.ArrowLeft, Key.ArrowRight, Key.ArrowUp, Key.ArrowDown, Key.PageUp, Key.PageDown, Key.Home, Key.End })
        {
            ui.Press(key, KeyModifiers.Shift);
            foreach (var modifier in modifiers) ui.Press(key, KeyModifiers.Shift | modifier);
        }
        ui.Settle();
        Assert.Equal(new TextRange(0, 0), reader.Selection);
    }

    /// <summary>Moves a finger on a touch screen from one point to another in steps 10 ms apart, then lifts it at once.</summary>
    private static void TouchDrag(UIHarness ui, Point from, Point to, int steps = 6, TimeSpan? holdFirst = null)
    {
        const long Finger = 0x10000;
        ui.Pointer(PointerEventKind.Down, from.X, from.Y, PointerButtons.Primary, PointerButtons.Primary, Finger, PointerType.Touch);
        if (holdFirst is { } hold)
        {
            ui.Platform.AdvanceTime(hold);
            ui.Frames();
        }
        for (var i = 1; i <= steps; i++)
        {
            ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(10));
            var at = from + ((to - from) * i / steps);
            ui.Pointer(PointerEventKind.Move, at.X, at.Y, PointerButtons.Primary, PointerButtons.None, Finger, PointerType.Touch);
        }
        ui.Pointer(PointerEventKind.Up, to.X, to.Y, PointerButtons.None, PointerButtons.Primary, Finger, PointerType.Touch);
    }

    [Fact]
    public void A_finger_swiping_turns_the_pages_or_scrolls_the_column_and_after_a_hold_selects()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        // A swipe to the left turns to the next page; one to the right back.
        TouchDrag(ui, new Point(300, 150), new Point(150, 150));
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        TouchDrag(ui, new Point(150, 150), new Point(300, 150));
        ui.Settle();
        Assert.Equal(0, reader.Page.Value);
        Assert.True(reader.Selection.IsEmpty);
        // Held still first, the same drag selects, and the page stays.
        TouchDrag(ui, new Point(60, 40), new Point(300, 40), holdFirst: Window.TouchHoldTime);
        ui.Settle();
        Assert.Equal(0, reader.Page.Value);
        Assert.False(reader.Selection.IsEmpty);
        // Scrolled, a drag up moves the column with the finger, and it coasts on after a quick one.
        reader.Mode = ReadingMode.Scroll;
        reader.Select(new TextRange(0, 0));
        ui.Settle();
        Assert.Equal(0, reader.Position);
        TouchDrag(ui, new Point(200, 250), new Point(200, 100));
        ui.Settle(1000 / 60.0);
        Assert.True(reader.Position > 0);
        Assert.True(reader.Selection.IsEmpty);
    }

    [Fact]
    public void In_a_scrolled_column_extending_down_scrolls_the_moving_end_into_view()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var layout = reader.Layout!;
        var anchor = layout.Document.BlockStart(1);
        reader.Select(new TextRange(anchor, anchor));
        Assert.Equal(0, reader.Position);
        for (var i = 0; i < 30; i++)
        {
            ui.Press(Key.ArrowDown, KeyModifiers.Shift);
            ui.Settle();
        }
        var active = reader.Selection.End;
        Assert.Equal(layout.GetLineIndex(anchor) + 30, layout.GetLineIndex(active));
        Assert.True(reader.Position > 0);
        Assert.True(reader.Position <= active);
        // Back up as far: the column scrolls back with it.
        for (var i = 0; i < 30; i++)
        {
            ui.Press(Key.ArrowUp, KeyModifiers.Shift);
            ui.Settle();
        }
        Assert.Equal(new TextRange(anchor, anchor), reader.Selection);
        Assert.True(reader.Position <= anchor);
    }

    /// <summary>
    /// A press beside the text, on the empty page facing the last, selects from the start of the spread shown, even
    /// when a position set since the last layout (past the end of the document, say) is not shown yet.
    /// </summary>
    [Fact]
    public void A_press_on_an_empty_page_selects_from_the_spread_shown_not_a_position_not_shown_yet()
    {
        var (ui, reader) = Open(new Size(900, 400), Book(paragraphs: 2, words: 20));
        using var _ = ui;
        reader.Spread = PageSpread.Two;
        ui.Settle();
        Assert.Equal(1, reader.PageCount.Value);
        reader.Position = 100_000;
        ui.Click(700, 200);
        Assert.Equal(new TextRange(0, 0), reader.Selection);
        // Words and paragraphs: the first ones.
        ui.Click(700, 200, clicks: 2);
        Assert.Equal(new TextRange(0, "Chapter".Length), reader.Selection);
        ui.Click(700, 200, clicks: 3);
        Assert.Equal(new TextRange(0, "Chapter 1".Length), reader.Selection);
    }

    [Fact]
    public void A_paragraph_split_over_two_pages_draws_right_through_resizes_and_turns()
    {
        // The frame checks catch a page drawn with glyph runs that were released (to be reused) when lines broke again.
        var (ui, reader) = Open(new Size(900, 400), Book(paragraphs: 30, words: 160));
        using var _ = ui;
        reader.Spread = PageSpread.Two;
        Size[] sizes = [new(900, 400), new(760, 380), new(1000, 420), new(820, 360)];
        var split = 0;
        for (var round = 0; round < 12; round++)
        {
            ui.View.Resize(sizes[round % sizes.Length]);
            ui.Settle();
            // A turn the frame after lines broke again, then more, so that the spreads made come round.
            ui.Press(round % 3 == 2 ? Key.ArrowLeft : Key.ArrowRight);
            ui.Settle();
            ui.Press(Key.ArrowRight);
            ui.Settle();
            var width = ui.Window.ContentArea.Width;
            Assert.True(Ink(ui, new Rect(0, 0, width / 2, 400)) > 0, $"Round {round}: the left page is empty.");
            if (reader.Page.Value + 1 < reader.PageCount.Value) Assert.True(Ink(ui, new Rect(width / 2, 0, width / 2, 400)) > 0, $"Round {round}: the right page is empty.");
            // Whether a paragraph runs from the left page on to the right one.
            var layout = reader.Layout!;
            var page = reader.Page.Value;
            if (page + 1 < layout.Pages.Length && layout.Pages[page].Slices[^1].Block == layout.Pages[page + 1].Slices[0].Block) split++;
        }
        Assert.True(split >= 6, $"A paragraph ran over the two pages in only {split} of the rounds.");
    }

    [Fact]
    public void The_position_holds_through_resizes_and_changes_of_mode()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var layout = reader.Layout!;
        var moves = new List<int>();
        reader.PositionChanged += moves.Add;
        // Somewhere in the middle of a paragraph.
        var position = layout.Document.BlockStart(14) + 30;
        reader.Position = position;
        ui.Settle();
        Assert.Equal(layout.PageOf(position), reader.Page.Value);

        void Check()
        {
            ui.Settle();
            Assert.Equal(position, reader.Position);
            if (reader.Mode == ReadingMode.Paged)
            {
                Assert.Equal(layout.PageOf(position) / reader.PagesShown.Value * reader.PagesShown.Value, reader.Page.Value);
            }
            else
            {
                // The line holding the position is the first in the column.
                Assert.InRange(position, layout.GetLineRange(layout.GetLineIndex(position)).Start, layout.GetLineRange(layout.GetLineIndex(position)).End);
            }
        }

        Size[] sizes = [new(500, 300), new(300, 500), new(700, 420), new(1000, 400), new(400, 300)];
        foreach (var size in sizes)
        {
            ui.View.Resize(size);
            Check();
        }
        reader.Mode = ReadingMode.Scroll;
        Check();
        ui.View.Resize(new Size(360, 520));
        Check();
        reader.Mode = ReadingMode.Paged;
        reader.Spread = PageSpread.Two;
        Check();
        reader.PageMargins = new Thickness(40, 30);
        Check();
        Assert.Empty(moves);
    }

    [Fact]
    public void A_scrolled_column_shows_text_wherever_it_is_scrolled_and_its_top_line_is_the_position()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var layout = reader.Layout!;
        var moves = new List<int>();
        reader.PositionChanged += moves.Add;
        Assert.True(Ink(ui, new Rect(0, 0, 400, 150)) > 0);
        for (var i = 0; i < 25; i++)
        {
            Swipe(ui, 0, 170, GesturePhase.Changed);
            ui.Settle();
            // Text in the top and the bottom of the view: what was drawn around the view was drawn again as it left it.
            Assert.True(Ink(ui, new Rect(0, 0, 400, 100)) > 0, $"Scroll {i}: nothing at the top.");
            if (reader.Position < layout.Document.BlockStart(layout.Document.Blocks.Length - 1)) Assert.True(Ink(ui, new Rect(0, 200, 400, 100)) > 0, $"Scroll {i}: nothing at the bottom.");
        }
        Assert.NotEmpty(moves);
        Assert.Equal(moves[^1], reader.Position);
        Assert.Equal(layout.GetLineRange(layout.GetLineIndex(reader.Position)).Start, reader.Position);
        // Keys scroll too, and paging on at the end goes past it.
        var past = new List<int>();
        reader.TurnedPast += past.Add;
        ui.Press(Key.End);
        ui.Settle();
        ui.Press(Key.PageDown);
        Assert.Equal([1], past);
        ui.Press(Key.Home);
        ui.Settle();
        Assert.Equal(0, reader.Position);
    }

    private static void Wheel(UIHarness ui, float lines) =>
        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(0, lines), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, ui.Platform.Time));

    [Fact]
    public void The_wheel_goes_past_an_end_of_a_scrolled_column_only_when_turned_on_after_resting_there()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var past = new List<int>();
        reader.TurnedPast += past.Add;

        // A spin that scrolls to the end stops there, however far it goes on.
        for (var i = 0; i < 200; i++) Wheel(ui, 10);
        ui.Settle();
        Assert.Empty(past);
        Assert.True(reader.Position > 0);

        // Turned on after resting: three lines past the end go past it, once.
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, 1);
        Wheel(ui, 1);
        Assert.Empty(past);
        Wheel(ui, 1);
        Assert.Equal([1], past);
        // Still turning, it doesn't go past again: the next part would have opened by now.
        for (var i = 0; i < 5; i++) Wheel(ui, 1);
        Assert.Equal([1], past);

        // Back at the top: up past it after a rest. Going down in between scrolls, which starts the count afresh.
        ui.Press(Key.Home);
        ui.Settle();
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, -2);
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, 1);
        Wheel(ui, -1);
        Assert.Equal(0, reader.Position);
        // Slow turns, each after a rest, add up.
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, -1);
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, -1);
        Assert.Equal([1], past);
        ui.Platform.AdvanceTime(FlowDocumentReader.WheelRest);
        Wheel(ui, -1);
        Assert.Equal([1, -1], past);
    }

    [Fact]
    public void A_swipe_goes_past_an_end_of_a_scrolled_column_when_it_began_there_and_pulled_far_enough()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var past = new List<int>();
        reader.TurnedPast += past.Add;
        void Momentum(float dy) =>
            ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new Vector2(0, dy), ScrollUnit.Logical, GesturePhase.Changed, true, KeyModifiers.None, ui.Platform.Time));

        // A swipe that scrolls to the end, pulls on and is released there, and its momentum: it stops at the end.
        Swipe(ui, 0, 50, GesturePhase.Began);
        Swipe(ui, 0, 100_000, GesturePhase.Changed);
        Swipe(ui, 0, 200, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        for (var i = 0; i < 10; i++) Momentum(100);
        ui.Settle();
        Assert.Empty(past);

        // From the end: pulled a little and released, it stays; pulled on far enough, it goes past.
        var far = 300 * FlowDocumentReader.SwipePastShare;
        Swipe(ui, 0, far / 3, GesturePhase.Began);
        Swipe(ui, 0, far / 3, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        Assert.Empty(past);
        Swipe(ui, 0, far / 2, GesturePhase.Began);
        Swipe(ui, 0, far, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Cancelled);
        Assert.Empty(past);
        Swipe(ui, 0, far / 2, GesturePhase.Began);
        Swipe(ui, 0, far, GesturePhase.Changed);
        Assert.Empty(past);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        Assert.Equal([1], past);

        // Pulled past the end and back into the column before release: it scrolled, so it stays.
        Swipe(ui, 0, far * 2, GesturePhase.Began);
        Swipe(ui, 0, -far * 3, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        Assert.Equal([1], past);

        // At the top, a swipe down goes back past the start.
        ui.Press(Key.Home);
        ui.Settle();
        Swipe(ui, 0, -far, GesturePhase.Began);
        Swipe(ui, 0, -far, GesturePhase.Changed);
        Swipe(ui, 0, 0, GesturePhase.Ended);
        Assert.Equal([1, -1], past);
    }

    [Fact]
    public void A_scrolled_column_puts_text_where_it_draws_it()
    {
        var (ui, reader) = Open(new Size(400, 300), mode: ReadingMode.Scroll);
        using var _ = ui;
        var layout = reader.Layout!;
        ui.View.Resize(new Size(460, 340));
        ui.Settle();
        for (var i = 0; i < 6; i++) Swipe(ui, 0, 137, GesturePhase.Changed);
        ui.Settle();
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var text = Assert.Single(children).Text!;
        // The position's line starts the column, at the top margin.
        var position = reader.Position;
        Assert.True(position > 0);
        var line = layout.GetLineRange(layout.GetLineIndex(position));
        var bounds = text.GetBounds(new TextRange(line.Start, line.End));
        Assert.InRange(bounds.Top, s_margins.Top - layout.GetLineBounds(layout.GetLineIndex(position)).Height, s_margins.Top + 1);
        // A hit there finds the line's start, and a double click there selects the word there.
        var x = bounds.X + 1;
        var y = MathF.Max(bounds.Top, 0) + (bounds.Height / 2);
        if (bounds.Top >= 0)
        {
            Assert.Equal(line.Start, text.GetOffsetAt(new Point(x, y)));
        }
        var word = text.GetBounds(new TextRange(line.Start + 1, line.Start + 2));
        ui.Click(word.X + 1, word.Y + (word.Height / 2));
        ui.Click(word.X + 1, word.Y + (word.Height / 2), clicks: 2);
        ui.Settle();
        Assert.Equal(new TextRange(layout.GetWordRange(line.Start + 1).Start, layout.GetWordRange(line.Start + 1).End), reader.Selection);
    }

    [Fact]
    public void The_end_of_a_paragraph_on_a_later_page_is_read_as_being_where_its_line_ends_there()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        ui.Press(Key.End);
        ui.Settle();
        Assert.True(reader.Page.Value > 0);
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var text = Assert.Single(children).Text!;
        // The document ends with its last paragraph's end, which draws nothing: it is where the caret would be after
        // the paragraph's last character, on the page shown, not where the line would be in one long column.
        var length = text.Length;
        var last = text.GetBounds(new TextRange(length - 2, length - 1));
        var end = text.GetBounds(new TextRange(length - 1, length));
        Assert.InRange(end.Y, last.Y - 1, last.Y + 1);
        Assert.InRange(end.X, last.Right - 1, last.Right + 1);
        Assert.InRange(end.Bottom, 0, 300);
    }

    [Fact]
    public void A_turn_out_of_the_window_leaves_the_pages_in_place()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var holder = new Box();
        ui.Window.Content = holder;
        ui.Settle();
        Assert.True(reader.TurnPage(1));
        holder.Add(reader);
        ui.Settle();
        Assert.Equal(1, reader.Page.Value);
        // As a reader that opened at that page shows it.
        var (other, otherReader) = Open(new Size(400, 300));
        using var __ = other;
        otherReader.Position = reader.Position;
        other.Settle();
        Assert.Equal(other.View.Pixels.ToArray(), ui.View.Pixels.ToArray());
    }

    [Fact]
    public void Dragging_selects_text_a_double_click_a_word_a_triple_a_paragraph_and_copying_takes_what_reads()
    {
        var document = new FlowDocument(
        [
            new TextBlock("A picture \uFFFC within a line of text, and a line\u2028broken within its paragraph.",
                images: [new InlineImage(10, new ImageSource("i.png", 12, 12))]),
            new TextBlock("The second paragraph is here."),
        ], "en");
        var (ui, reader) = Open(new Size(400, 300), document);
        using var _ = ui;
        var text = document.Text;
        var selections = new List<TextRange>();
        reader.SelectionChanged += selections.Add;

        // From the first line's start to somewhere on the next.
        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        ui.Move(s_margins.Left + 60, s_margins.Top + 30, buttons: PointerButtons.Primary);
        ui.Up(s_margins.Left + 60, s_margins.Top + 30);
        ui.Settle();
        Assert.Equal(0, reader.Selection.Start);
        Assert.True(reader.Selection.End > 20);
        Assert.NotEmpty(selections);

        ui.Press(Key.C, Shortcut(ui));
        Assert.Equal(reader.SelectedText, ui.Platform.Clipboard.Text);
        Assert.DoesNotContain('\uFFFC', ui.Platform.Clipboard.Text!);

        ui.Click(s_margins.Left + 30, s_margins.Top + 8, clicks: 1);
        ui.Click(s_margins.Left + 30, s_margins.Top + 8, clicks: 2);
        ui.Settle();
        Assert.Equal("picture", text[reader.Selection.Start..reader.Selection.End]);
        ui.Click(s_margins.Left + 30, s_margins.Top + 8, clicks: 3);
        ui.Settle();
        Assert.Equal(new TextRange(0, document.BlockStart(1) - 1), reader.Selection);

        ui.Press(Key.A, Shortcut(ui));
        ui.Settle();
        Assert.Equal(new TextRange(0, text.Length), reader.Selection);
        ui.Press(Key.C, Shortcut(ui));
        Assert.Equal(text.Replace("\uFFFC", "").Replace('\u2028', '\n'), ui.Platform.Clipboard.Text);
        Assert.True(ui.Press(Key.Escape));
        ui.Settle();
        Assert.True(reader.Selection.IsEmpty);

        // A click that selects nothing is told, with the character it was on; a drag and a double click aren't.
        var clicks = new List<int>();
        reader.TextClicked += clicks.Add;
        ui.Click(s_margins.Left + 30, s_margins.Top + 8);
        Assert.Single(clicks);
        Assert.InRange(clicks[0], 2, 8);
        ui.Click(s_margins.Left + 30, s_margins.Top + 8, clicks: 2);
        ui.Down(s_margins.Left + 1, s_margins.Top + 8);
        ui.Move(s_margins.Left + 60, s_margins.Top + 8, buttons: PointerButtons.Primary);
        ui.Up(s_margins.Left + 60, s_margins.Top + 8);
        Assert.Single(clicks);
        // The right half of a word's last letter is that letter, not the space after it (where a caret would go).
        var layout = reader.Layout!;
        var letter = new List<Rect>();
        layout.GetSelectionBounds(8, 9, letter);
        ui.Click(s_margins.Left + letter[0].Right - 0.5f, s_margins.Top + letter[0].Y + (letter[0].Height / 2));
        Assert.Equal([clicks[0], 8], clicks);
        // The image is its U+FFFC.
        letter.Clear();
        layout.GetSelectionBounds(10, 11, letter);
        ui.Click(s_margins.Left + letter[0].X + (letter[0].Width / 2), s_margins.Top + letter[0].Y + (letter[0].Height / 2));
        Assert.Equal(10, clicks[^1]);
        // A margin level with a line, and the space past a line's end, are no text.
        clicks.Clear();
        ui.Click(s_margins.Left - 8, s_margins.Top + 8);
        var second = layout.GetCaretBounds(document.BlockStart(1));
        ui.Click(390 - s_margins.Right - 4, s_margins.Top + second.Y + (second.Height / 2));
        Assert.Empty(clicks);
        ui.Click(s_margins.Left + second.X + 4, s_margins.Top + second.Y + (second.Height / 2));
        Assert.Equal([document.BlockStart(1)], clicks);

        // Another document clears the selection.
        reader.SelectAll();
        reader.Layout = new FlowDocumentLayout(Book(3), ui.Fonts, s_settings, 300, 300);
        ui.Settle();
        Assert.True(reader.Selection.IsEmpty);
    }

    [Fact]
    public void Assistive_technology_reads_all_the_text_by_lines_and_turns_pages_to_what_it_selects()
    {
        var (ui, reader) = Open(new Size(400, 300));
        using var _ = ui;
        var layout = reader.Layout!;
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        var node = Assert.Single(children);
        Assert.Equal(AccessibilityRole.TextArea, node.Role);
        Assert.True((node.States & AccessibilityStates.ReadOnly) != 0);
        var text = node.Text!;
        Assert.Equal(layout.Document.Text.Length, text.Length);
        Assert.Equal(layout.Document.Text, node.Value);
        // Lines cover the text, end to end.
        var end = 0;
        for (var line = 0; line < layout.LineCount; line++)
        {
            var range = text.GetLine(line);
            Assert.Equal(end, range.Start);
            end = range.End;
            Assert.Equal(line, text.GetLineAt(range.Start));
        }
        Assert.Equal(text.Length, end);

        // Words are those a double click selects, within a block; nothing at the end.
        var (wordStart, wordEnd) = layout.GetWordRange(10);
        Assert.Equal(new TextRange(wordStart, wordEnd), text.GetWord(10));
        Assert.True(wordStart <= 10 && 10 < wordEnd);
        Assert.Equal(TextRange.Caret(text.Length), text.GetWord(text.Length));

        // Bounds of text on the page shown lie in the window; a hit on them finds the text.
        var first = layout.Pages[0].Start;
        var bounds = text.GetBounds(new TextRange(first, first + 5));
        Assert.True(bounds.Width > 0 && bounds.X >= 0 && bounds.Right <= 400);
        Assert.Equal(first, text.GetOffsetAt(new Point(bounds.X + 0.5f, bounds.Y + (bounds.Height / 2))));

        // Selecting text on a later page turns to it.
        var later = layout.Pages[4].Start + 3;
        text.SetSelection(new TextRange(later, later + 4));
        ui.Settle();
        Assert.Equal(4, reader.Page.Value);
        Assert.Equal(new TextRange(later, later + 4), text.Selection);

        Assert.True(node.Perform(AccessibilityActions.ScrollForward));
        ui.Settle();
        Assert.Equal(5, reader.Page.Value);
        Assert.True(node.Perform(AccessibilityActions.ScrollBackward));
        ui.Settle();
        Assert.Equal(4, reader.Page.Value);
    }

    [Fact]
    public void A_control_function_binds_the_position_both_ways()
    {
        var position = new Reactive.Signal<int>(0);
        var layout = new Reactive.Signal<FlowDocumentLayout?>(null);
        var mode = new Reactive.Signal<ReadingMode>(ReadingMode.Paged);
        FlowDocumentReader? reader = null;
        var window = Window("Reader", new Size(400, 300), content: () => reader = FlowDocumentReader(layout, mode: mode, position: position, pageMargins: s_margins));
        using var ui = new UIHarness(window);
        var book = new FlowDocumentLayout(Book(), ui.Fonts, s_settings, 300, 300);
        position.Value = book.Document.BlockStart(12);
        layout.Value = book;
        ui.Settle();
        Assert.Equal(book.PageOf(position.Value), reader!.Page.Value);
        Assert.True(reader.Focus());
        ui.Press(Key.ArrowRight);
        ui.Settle();
        Assert.Equal(book.Pages[reader.Page.Value].Start, position.Value);
        mode.Value = ReadingMode.Scroll;
        ui.Settle();
        Assert.Equal(book.Pages[reader.Page.Value].Start, reader.Position);
    }

    [Fact]
    public void A_spread_shows_two_pages_with_the_selection_under_the_text()
    {
        var (ui, reader) = Open(new Size(640, 300), Book(paragraphs: 12));
        using var _ = ui;
        reader.Spread = PageSpread.Two;
        var layout = reader.Layout!;
        reader.Select(new TextRange(layout.Document.BlockStart(1) + 10, layout.Document.BlockStart(2) + 40));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "reader-spread");
    }

    [Fact]
    public void Turning_pages_with_everything_selected_allocates_nothing()
    {
        var (ui, reader) = Open(new Size(900, 400), checkFrames: false);
        using var _ = ui;
        reader.SelectAll();
        void Turns()
        {
            ui.Press(Key.ArrowRight);
            ui.Settle();
            ui.Press(Key.ArrowLeft);
            ui.Settle();
        }
        for (var i = 0; i < 40; i++) Turns();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Turns));
    }
}
