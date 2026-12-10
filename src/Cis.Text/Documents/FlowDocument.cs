using System.Collections.Immutable;
using System.Text;

namespace Cis.Text;

/// <summary>
/// A document of blocks that flow down a column: paragraphs, headings, list items, images, rules and simple tables,
/// as a chapter of a book is. Immutable, and free of anything that ties it to a thread, so it can be made off the UI
/// thread. How it looks (its fonts, its size) is set when it is laid out (see <see cref="FlowDocumentLayout"/>), so the
/// same document lays out again in another font or size.
/// </summary>
/// <remarks>
/// <para>
/// The document reads as <see cref="Text"/>: each block's text followed by a line feed. An image block's text is one
/// U+FFFC; a rule's is empty; a table's is its rows, its cells' texts separated by tabs and its rows by line feeds. Offsets
/// into it are positions in the document (where a reader is, what is selected, a bookmark): they depend on the
/// document's content alone, never on how it is laid out.
/// </para>
/// <para>
/// A block of text holds no line feed (lines within a block are broken with U+2028 LINE SEPARATOR) and no U+FFFC but at
/// its images, and a table cell no tab: <see cref="TextBlock"/> and <see cref="TableBlock"/> check, so offsets stay
/// unambiguous.
/// </para>
/// </remarks>
public sealed class FlowDocument
{
    private readonly int[] _starts;

    /// <param name="blocks">The blocks, top to bottom; nested structure (a quotation, a list) is already flattened into their margins.</param>
    /// <param name="language">The language the document is in, as a BCP 47 tag, for spans that don't give one; empty for none.</param>
    public FlowDocument(IEnumerable<Block> blocks, string language = "")
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(language);
        Blocks = [.. blocks];
        Language = language;
        _starts = new int[Blocks.Length + 1];
        var text = new StringBuilder();
        for (var i = 0; i < Blocks.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(Blocks[i], nameof(blocks));
            _starts[i] = text.Length;
            Blocks[i].AppendTextTo(text);
            text.Append('\n');
        }
        _starts[Blocks.Length] = text.Length;
        Text = text.ToString();
    }

    public ImmutableArray<Block> Blocks { get; }

    public string Language { get; }

    /// <summary>What the document reads as, which its offsets are into (see the remarks on <see cref="FlowDocument"/>).</summary>
    public string Text { get; }

    /// <summary>The offset of block <paramref name="index"/>'s text in <see cref="Text"/>; the text's length for the end.</summary>
    public int BlockStart(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, Blocks.Length);
        return _starts[index];
    }

    /// <summary>The block the text at <paramref name="offset"/> is in (the line feed after a block is in it); the last block for the end.</summary>
    public int BlockAt(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Text.Length);
        if (Blocks.IsEmpty) return -1;
        var index = Array.BinarySearch(_starts, 0, Blocks.Length, offset);
        return index >= 0 ? index : Math.Min(~index - 1, Blocks.Length - 1);
    }

    /// <summary>
    /// The image drawn at <paramref name="offset"/>, whose U+FFFC stands for it in <see cref="Text"/>: an image
    /// block's, or one in a line of text or a table's cell; null where the text has none.
    /// </summary>
    public ImageSource? ImageAt(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Text.Length);
        if (offset == Text.Length || Text[offset] != '\uFFFC') return null;
        var index = BlockAt(offset);
        var local = offset - _starts[index];
        switch (Blocks[index])
        {
            case ImageBlock image:
                return image.Image;
            case TextBlock text:
                return InlineAt(text, local);
            case TableBlock table:
                var start = 0;
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row)
                    {
                        if (local < start + cell.Text.Length) return InlineAt(cell, local - start);
                        start += cell.Text.Length + 1;
                    }
                }
                return null;
            default:
                return null;
        }

        static ImageSource? InlineAt(TextBlock block, int offset)
        {
            foreach (var image in block.Images)
            {
                if (image.Offset == offset) return image.Image;
            }
            return null;
        }
    }
}

/// <summary>
/// A block of a <see cref="FlowDocument"/>, with the space around it. Lengths are in ems of the document's body text,
/// so they scale with the size it is set at.
/// </summary>
public abstract class Block
{
    private protected Block(BlockSpacing spacing)
    {
        if (!spacing.IsValid) throw new ArgumentException("Spacing is finite, and the space above and below isn't negative.", nameof(spacing));
        Spacing = spacing;
    }

    public BlockSpacing Spacing { get; }

    /// <summary>Writes what the block reads as (see the remarks on <see cref="FlowDocument"/>).</summary>
    private protected abstract void AppendText(StringBuilder text);

    internal void AppendTextTo(StringBuilder text) => AppendText(text);
}

/// <summary>
/// The space around a block, in ems of the body text. The space between two blocks is the larger of the one's below and
/// the other's above (they collapse, as CSS margins do), and none is left at the top of a page.
/// </summary>
/// <param name="Above">Space above the block.</param>
/// <param name="Below">Space below it.</param>
/// <param name="Left">How far it is set in from the column's left edge, as a quotation or a list's items are.</param>
/// <param name="Right">How far it is set in from the right edge.</param>
/// <param name="PageBreakBefore">Whether it starts a new page, as a chapter's title does.</param>
/// <param name="KeepWithNext">Whether it stays on a page with the start of the next block, as a heading does.</param>
public readonly record struct BlockSpacing(float Above = 0, float Below = 0, float Left = 0, float Right = 0, bool PageBreakBefore = false,
    bool KeepWithNext = false)
{
    internal bool IsValid => Above >= 0 && Below >= 0 && float.IsFinite(Above) && float.IsFinite(Below) && float.IsFinite(Left) && float.IsFinite(Right);
}

/// <summary>What a block of text is, for its look (the fonts it takes) and for assistive technology.</summary>
public enum BlockRole : byte
{
    Paragraph,

    /// <summary>A heading, of the level in <see cref="TextBlock.HeadingLevel"/>.</summary>
    Heading,

    /// <summary>An item of a list, whose marker (a bullet, a number) is <see cref="TextBlock.Marker"/>.</summary>
    ListItem,

    /// <summary>Text set as it was written, in the monospaced font, its lines broken where the author broke them (and where they don't fit).</summary>
    Preformatted,

    /// <summary>The caption of an image or a table.</summary>
    Caption,
}

/// <summary>Which of the fonts a layout is given text is set in.</summary>
public enum FontRole : byte
{
    Body,
    Heading,
    Monospace,
}

/// <summary>
/// How a span of text differs from its block's: its size (a multiple of the block's), weight, slant and font, small
/// capitals, a shift off the baseline (in ems of the block's size), and how it is painted. Immutable; spans share
/// styles, and equal styles are one in the layout.
/// </summary>
/// <param name="Paint">
/// An index into the palette the document is drawn with: what that color means (text, a link, a note) is the app's to
/// say.
/// </param>
/// <param name="Language">The span's language as a BCP 47 tag, or null for the document's.</param>
public sealed record SpanStyle(float Scale = 1, float Weight = 400, bool Italic = false, FontRole Font = FontRole.Body, bool SmallCaps = false,
    float BaselineShift = 0, int Paint = 0, TextDecoration Decoration = TextDecoration.None, string? Language = null)
{
    /// <summary>Text as its block sets it.</summary>
    public static SpanStyle Plain { get; } = new();

    internal void Validate()
    {
        if (!(Scale > 0) || !float.IsFinite(Scale)) throw new ArgumentException($"A span's scale is positive and finite, not {Scale}.");
        if (!(Weight is >= 1 and <= 1000)) throw new ArgumentException($"A weight runs from 1 to 1000, not {Weight}.");
        if (!float.IsFinite(BaselineShift)) throw new ArgumentException("A baseline shift is finite.");
        if (Paint < 0) throw new ArgumentException("A paint is an index into a palette: not negative.");
    }
}

/// <summary>A <see cref="SpanStyle"/> from <see cref="Start"/> in its block's text up to the next span's start, or the end.</summary>
public readonly record struct Span(int Start, SpanStyle Style);

/// <summary>
/// An image: <see cref="Source"/> names it for whoever draws the document (a path in a book's archive), which decodes
/// it only when it is to be seen; the layout needs only its size, in pixels, which are logical units at most: an image
/// larger than the space it has is scaled down to fit.
/// </summary>
/// <param name="Description">What it shows, for those who can't see it; empty if it only decorates.</param>
public sealed record ImageSource(string Source, int PixelWidth, int PixelHeight, string Description = "")
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Source);
        ArgumentNullException.ThrowIfNull(Description);
        if (PixelWidth <= 0 || PixelHeight <= 0) throw new ArgumentException($"An image has a size, not {PixelWidth}×{PixelHeight}.");
    }
}

/// <summary>An image in a line of text, at a U+FFFC in its block's text, as an illustrated initial letter is.</summary>
public readonly record struct InlineImage(int Offset, ImageSource Image);

/// <summary>A block of text: a paragraph, a heading, a list item, preformatted text or a caption.</summary>
public sealed class TextBlock : Block
{
    /// <param name="text">The text, with no line feed (U+2028 breaks a line) and no U+FFFC but at <paramref name="images"/>.</param>
    /// <param name="spans">The styles of its spans, the first at 0; none for the block's own throughout.</param>
    /// <param name="scale">The size of its text, as a multiple of the body text's (a heading's is larger).</param>
    /// <param name="alignment">
    /// How its lines are aligned; a reader may set its paragraphs justified (see <see cref="FlowSettings.Justify"/>),
    /// which leaves those set otherwise as they are.
    /// </param>
    /// <param name="firstLineIndent">How far its first line is set in, in ems of the body text.</param>
    /// <param name="lineHeight">Its line height as a multiple of its size; 0 for the reader's (see <see cref="FlowSettings.LineHeight"/>).</param>
    /// <param name="marker">
    /// A list item's marker ("•", "3."), set before its first line, in the space its margin leaves; it isn't part of the
    /// text.
    /// </param>
    public TextBlock(string text, IEnumerable<Span>? spans = null, BlockRole role = BlockRole.Paragraph, int headingLevel = 0, float scale = 1,
        TextAlignment alignment = TextAlignment.Start, float firstLineIndent = 0, float lineHeight = 0, string? marker = null,
        IEnumerable<InlineImage>? images = null, BlockSpacing spacing = default)
        : base(spacing)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains('\n', StringComparison.Ordinal)) throw new ArgumentException("A block's text has no line feed: U+2028 breaks a line in it.", nameof(text));
        if (role is < BlockRole.Paragraph or > BlockRole.Caption) throw new ArgumentOutOfRangeException(nameof(role), role, null);
        if (role == BlockRole.Heading ? headingLevel is < 1 or > 6 : headingLevel != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(headingLevel), headingLevel, "A heading's level is 1 to 6; other blocks have none.");
        }
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale), scale, "A scale is positive and finite.");
        if (alignment is < TextAlignment.Start or > TextAlignment.Justify) throw new ArgumentOutOfRangeException(nameof(alignment), alignment, null);
        if (!float.IsFinite(firstLineIndent)) throw new ArgumentOutOfRangeException(nameof(firstLineIndent), firstLineIndent, "An indent is finite.");
        if (!(lineHeight >= 0) || !float.IsFinite(lineHeight)) throw new ArgumentOutOfRangeException(nameof(lineHeight), lineHeight, "A line height is finite and not negative.");
        Text = text;
        Spans = spans is null ? [] : [.. spans];
        for (var i = 0; i < Spans.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(Spans[i].Style, nameof(spans));
            Spans[i].Style.Validate();
            if (i == 0 ? Spans[i].Start != 0 : Spans[i].Start <= Spans[i - 1].Start || Spans[i].Start >= text.Length)
            {
                throw new ArgumentException("The first span starts at 0, and each after the one before, inside the text.", nameof(spans));
            }
        }
        Images = images is null ? [] : [.. images];
        var image = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\uFFFC') continue;
            if (image == Images.Length || Images[image].Offset != i)
            {
                throw new ArgumentException($"The text has a U+FFFC at {i} with no image there; each image is at one, in order.", nameof(images));
            }
            ArgumentNullException.ThrowIfNull(Images[image].Image, nameof(images));
            Images[image].Image.Validate();
            image++;
        }
        if (image != Images.Length) throw new ArgumentException("Each image is at a U+FFFC in the text, in order.", nameof(images));
        Role = role;
        HeadingLevel = headingLevel;
        Scale = scale;
        Alignment = alignment;
        FirstLineIndent = firstLineIndent;
        LineHeight = lineHeight;
        Marker = marker;
    }

    public string Text { get; }

    public ImmutableArray<Span> Spans { get; }

    public BlockRole Role { get; }

    /// <summary>1 to 6 for a heading; 0 for other blocks.</summary>
    public int HeadingLevel { get; }

    public float Scale { get; }

    public TextAlignment Alignment { get; }

    public float FirstLineIndent { get; }

    public float LineHeight { get; }

    public string? Marker { get; }

    public ImmutableArray<InlineImage> Images { get; }

    private protected override void AppendText(StringBuilder text) => text.Append(Text);
}

/// <summary>An image on its own, as wide as its pixels or the column, whichever is less, and no taller than a page.</summary>
public sealed class ImageBlock : Block
{
    public ImageBlock(ImageSource image, BlockSpacing spacing = default)
        : base(spacing)
    {
        ArgumentNullException.ThrowIfNull(image);
        image.Validate();
        Image = image;
    }

    public ImageSource Image { get; }

    private protected override void AppendText(StringBuilder text) => text.Append('\uFFFC');
}

/// <summary>A rule across the column, as between a book's sections.</summary>
public sealed class RuleBlock : Block
{
    /// <param name="width">How much of the column it spans, from 0 to 1; centered.</param>
    public RuleBlock(float width = 1, BlockSpacing spacing = default)
        : base(spacing)
    {
        if (!(width is > 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(width), width, "A rule spans more than none of the column, and no more than all of it.");
        Width = width;
    }

    public float Width { get; }

    private protected override void AppendText(StringBuilder text)
    {
    }
}

/// <summary>
/// A table of text: rows of cells, the columns as wide as their text needs, sharing the column's width when that is
/// not enough. A row is never split between pages.
/// </summary>
public sealed class TableBlock : Block
{
    /// <param name="rows">The rows, each of cells; a row with fewer cells than the widest leaves the rest empty.</param>
    public TableBlock(IEnumerable<IEnumerable<TextBlock>> rows, BlockSpacing spacing = default)
        : base(spacing)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Rows = [.. rows.Select(row => row is null ? throw new ArgumentNullException(nameof(rows)) : row.ToImmutableArray())];
        foreach (var row in Rows)
        {
            if (row.IsEmpty) throw new ArgumentException("A row has a cell at least.", nameof(rows));
            foreach (var cell in row)
            {
                ArgumentNullException.ThrowIfNull(cell, nameof(rows));
                if (cell.Text.Contains('\t', StringComparison.Ordinal)) throw new ArgumentException("A cell's text has no tab.", nameof(rows));
                if (cell.Role is not (BlockRole.Paragraph or BlockRole.Heading)) throw new ArgumentException("A cell is a paragraph or a heading.", nameof(rows));
            }
            Columns = Math.Max(Columns, row.Length);
        }
        if (Rows.IsEmpty) throw new ArgumentException("A table has a row at least.", nameof(rows));
    }

    public ImmutableArray<ImmutableArray<TextBlock>> Rows { get; }

    /// <summary>How many cells the widest row has.</summary>
    public int Columns { get; }

    /// <summary>The offset of row <paramref name="row"/>'s cell <paramref name="column"/> in the block's text.</summary>
    public int CellStart(int row, int column)
    {
        var offset = 0;
        for (var r = 0; r < row; r++)
        {
            foreach (var cell in Rows[r]) offset += cell.Text.Length + 1;
        }
        for (var c = 0; c < column; c++) offset += Rows[row][c].Text.Length + 1;
        return offset;
    }

    private protected override void AppendText(StringBuilder text)
    {
        for (var r = 0; r < Rows.Length; r++)
        {
            for (var c = 0; c < Rows[r].Length; c++)
            {
                if (c > 0) text.Append('\t');
                text.Append(Rows[r][c].Text);
            }
            // Rows but the last end with a line feed; the last one's is the block's own.
            if (r < Rows.Length - 1) text.Append('\n');
        }
    }
}
