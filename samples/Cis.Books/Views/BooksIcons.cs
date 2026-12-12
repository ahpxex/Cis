using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The app's own icons, beside the built-in ones (<see cref="Icons"/>): drawn on the same 16 by 16 grid. They only
/// decorate (each sits beside, or in, something that says the same), so assistive technology skips them.
/// </summary>
public static class BooksIcons
{
    private const string Ring = "M1.5 8A6.5 6.5 0 1 0 14.5 8A6.5 6.5 0 1 0 1.5 8Z";
    private const string Ribbon = "M4 2H12V14.2L8 11L4 14.2Z";

    /// <summary>An open book: what is being read.</summary>
    public static VectorIcon ReadingNow { get; } = VectorIcon.Stroked(
        "M8 4.5C6.5 3.2 4 2.8 1.5 3.2V12.8C4 12.4 6.5 12.8 8 14C9.5 12.8 12 12.4 14.5 12.8V3.2C12 2.8 9.5 3.2 8 4.5ZM8 4.5V14");

    /// <summary>Books standing on a shelf: the whole library.</summary>
    public static VectorIcon Library { get; } = VectorIcon.Stroked(
        "M2.35 2.5H4.15Q4.75 2.5 4.75 3.1V12.9Q4.75 13.5 4.15 13.5H2.35Q1.75 13.5 1.75 12.9V3.1Q1.75 2.5 2.35 2.5Z" +
        "M6.35 2.5H8.15Q8.75 2.5 8.75 3.1V12.9Q8.75 13.5 8.15 13.5H6.35Q5.75 13.5 5.75 12.9V3.1Q5.75 2.5 6.35 2.5Z" +
        "M10.2 3.6L12.9 2.9L15 12.6L12.3 13.3Z");

    /// <summary>A tick in a circle: books read to the end.</summary>
    public static VectorIcon Finished { get; } = VectorIcon.Stroked(Ring + "M5 8.3L7.2 10.5L11.2 5.8");

    /// <summary>A globe: a catalog of books online.</summary>
    public static VectorIcon Catalog { get; } = VectorIcon.Stroked(Ring + "M1.5 8H14.5M8 1.5C4.6 4.6 4.6 11.4 8 14.5M8 1.5C11.4 4.6 11.4 11.4 8 14.5");

    /// <summary>A filled ribbon: a page marked (<see cref="Icons.Bookmark"/> is one not marked).</summary>
    public static VectorIcon Bookmarked { get; } = new(IconPart.Fill(Ribbon), IconPart.Stroke(Ribbon));

    /// <summary>A marker pen over a line: highlighting a passage.</summary>
    public static VectorIcon Highlight { get; } = VectorIcon.Stroked("M10.6 1.8L14.2 5.4L7.4 12.2L3.8 8.6ZM3.8 8.6L2.2 13.8L7.4 12.2");
}
