using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>Sizes of paper, in points (1/72 inch), upright.</summary>
public static class PaperSizes
{
    /// <summary>ISO A4: 210 × 297 mm.</summary>
    public static Size A4 { get; } = new(595.2756f, 841.8898f);

    /// <summary>ISO A5: 148 × 210 mm.</summary>
    public static Size A5 { get; } = new(419.5276f, 595.2756f);

    /// <summary>US Letter: 8.5 × 11 in.</summary>
    public static Size Letter { get; } = new(612, 792);

    /// <summary>US Legal: 8.5 × 14 in.</summary>
    public static Size Legal { get; } = new(612, 1008);

    /// <summary>
    /// The paper people use where the user's region is: Letter in the United States and the other countries that measure
    /// in inches, A4 elsewhere.
    /// </summary>
    public static Size ForCurrentRegion => RegionInfo.CurrentRegion.IsMetric ? A4 : Letter;
}

/// <summary>Which page of how many is being made (<see cref="PrintDocument.Footer"/>).</summary>
/// <param name="Number">The page's number, from 1.</param>
/// <param name="Count">How many pages the document has.</param>
public readonly record struct PageNumber(int Number, int Count);

/// <summary>
/// Draws page <paramref name="page"/> (from 0) of a document on paper of <paramref name="size"/> into
/// <paramref name="context"/>, in points from the paper's top-left corner, y down; returns whether another page follows.
/// </summary>
public delegate bool PagePainter(int page, DrawingContext context, Size size);

/// <summary>
/// A document to print or export as PDF (<see cref="Window.PrintAsync(PrintDocument)"/>, <see cref="Window.ExportPdfAsync"/>): pages
/// built from a content block, as the window's are, or drawn by the app.
/// </summary>
/// <remarks>
/// <para>
/// Built from a block, the elements it makes flow down the pages: each is laid out across the paper inside its
/// <see cref="Margins"/> (at that width, as tall as it wants), one under another with <see cref="Spacing"/> between,
/// and one that doesn't fit what is left of a page starts the next; one taller than a whole page is cut across as many
/// pages as it takes. So the block's elements are where pages may break: a list's rows, a heading with what it heads.
/// </para>
/// <para>
/// The pages are laid out on their own, at the paper's size and a scale of 1 (a point a unit), apart from any window
/// and its size: in the window's fonts, in <see cref="Theme"/> (the window's theme, when it is light; else
/// <see cref="Theme.Light"/>), on white paper. They are built when the document is made into pages and gone after, as
/// they are drawn then: what they show is what the state is then, and what would load or move later doesn't show.
/// Values the window's content provides (<c>Provide</c>) don't reach them.
/// </para>
/// </remarks>
public sealed class PrintDocument
{
    /// <summary>A document whose pages <paramref name="content"/> builds: the elements it makes flow down the pages.</summary>
    public PrintDocument(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Content = content;
    }

    /// <summary>A document whose pages <paramref name="pages"/> draws, one after another while it says another follows.</summary>
    public PrintDocument(PagePainter pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        Painter = pages;
    }

    /// <summary>The block that builds what flows down the pages; null for a document the app draws.</summary>
    public Content? Content { get; }

    /// <summary>What draws the pages, for a document the app draws; else null.</summary>
    public PagePainter? Painter { get; }

    /// <summary>
    /// The document's title: the PDF's, and the print job's name, as the print panel and the printer's queue show it.
    /// The window's title unless set.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>Who made the document, as the PDF says.</summary>
    public string? Author { get; init; }

    /// <summary>The language of its text, as a BCP 47 tag ("en-US"), as the PDF says, for readers that read it out.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The size of the paper, in points: wider than tall for landscape. The paper of the user's region
    /// (<see cref="PaperSizes.ForCurrentRegion"/>) unless set. Printed on other paper the user picks, each page is scaled to
    /// fit it (macOS, Windows), or the document is made again for it (Linux), its block run or its pages drawn anew.
    /// </summary>
    public Size PaperSize { get; init; } = PaperSizes.ForCurrentRegion;

    /// <summary>The margins of a page built from a block, in points, inside which its elements flow; 54 (three quarters of an inch) on every side unless set.</summary>
    public Thickness Margins { get; init; } = new(54);

    /// <summary>The space between one element and the next on a page built from a block, in points.</summary>
    public float Spacing { get; init; }

    /// <summary>
    /// What the pages are drawn in: <see cref="Theme.Light"/>, or the window's theme when it is light, unless set. A
    /// page is white paper, so a dark theme's light text would hardly show on it.
    /// </summary>
    public Theme? Theme { get; init; }

    /// <summary>
    /// What is at the foot of each page built from a block, in its bottom margin (laid out across the page inside the
    /// side margins): the page's number, the document's title. None unless set.
    /// </summary>
    public Func<PageNumber, Content>? Footer { get; init; }

    /// <summary>How the pages go on the paper when printed: landscape when the paper is wider than tall, portrait otherwise.</summary>
    public PrintOrientation Orientation => PaperSize.Width > PaperSize.Height ? PrintOrientation.Landscape : PrintOrientation.Portrait;

    /// <summary>Throws unless the document's pages can be made.</summary>
    /// <exception cref="ArgumentException">The paper has no size, or the margins leave no room on it.</exception>
    internal void Validate() => Validate(PaperSize);

    /// <summary><see cref="Validate()"/>, for the document on <paramref name="paper"/>.</summary>
    internal void Validate(Size paper)
    {
        if (!(paper.Width > 0 && paper.Height > 0) || !float.IsFinite(paper.Width) || !float.IsFinite(paper.Height))
        {
            throw new ArgumentException($"A document's paper has a size: {paper} has none.");
        }
        if (Content is null) return;
        if (Margins.Left < 0 || Margins.Top < 0 || Margins.Right < 0 || Margins.Bottom < 0 ||
            !(paper.Width - Margins.Left - Margins.Right > 0) || !(paper.Height - Margins.Top - Margins.Bottom > 0))
        {
            throw new ArgumentException($"A document's margins leave room on its paper: {Margins} leave none on {paper}.");
        }
        if (Spacing < 0 || !float.IsFinite(Spacing)) throw new ArgumentException($"The space between a document's elements is none or more: {Spacing}.");
    }
}
