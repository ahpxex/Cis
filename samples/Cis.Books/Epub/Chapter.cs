using System.Collections.Immutable;
using Cis.Text;

namespace Cis.Books.Epub;

/// <summary>What the palette a chapter is drawn with holds at each index its spans name.</summary>
public static class BookPaint
{
    public const int Text = 0;

    public const int Link = 1;

    /// <summary>How many paints a chapter uses.</summary>
    public const int Count = 2;
}

/// <summary>
/// A link in a chapter's text, from <see cref="Start"/> to <see cref="End"/>: to a place in the book (a part's
/// <see cref="Path"/> in the archive, and a <see cref="Fragment"/> in it, if it names one), or to a
/// <see cref="Url"/> outside it.
/// </summary>
public readonly record struct ChapterLink(int Start, int End, string? Path, string? Fragment, string? Url);

/// <summary>
/// A part of a book converted to a <see cref="FlowDocument"/>, with where its ids are in the document's text (for the
/// table of contents and links to land on) and its links. Immutable; made off the UI thread.
/// </summary>
public sealed class Chapter
{
    private readonly Dictionary<string, int> _anchors;

    internal Chapter(string path, FlowDocument document, Dictionary<string, int> anchors, ImmutableArray<ChapterLink> links)
    {
        Path = path;
        Document = document;
        _anchors = anchors;
        Links = links;
    }

    /// <summary>Where the part is in the book's archive.</summary>
    public string Path { get; }

    public FlowDocument Document { get; }

    /// <summary>The offset in the text of each id in the part (and each <c>&lt;a name&gt;</c>): where its element's text starts.</summary>
    public IReadOnlyDictionary<string, int> Anchors => _anchors;

    /// <summary>The links, by where they start.</summary>
    public ImmutableArray<ChapterLink> Links { get; }

    /// <summary>The offset a link to <paramref name="fragment"/> in the part lands on: its start for none; null for an id the part doesn't have.</summary>
    public int? OffsetOf(string? fragment) => fragment is null ? 0 : _anchors.TryGetValue(fragment, out var offset) ? offset : null;

    /// <summary>The link the character at <paramref name="offset"/> is in, if it is in one (the innermost, where links nest).</summary>
    public ChapterLink? LinkAt(int offset)
    {
        ChapterLink? found = null;
        foreach (var link in Links)
        {
            if (link.Start > offset) break;
            if (offset < link.End && (found is null || link.Start >= found.Value.Start)) found = link;
        }
        return found;
    }
}
