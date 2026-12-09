using System.Collections.Immutable;
using Cis.Reactive;

namespace Cis.Books.Library;

/// <summary>
/// A place in a book's text: which part of its reading order (the spine), and how far into that part's text, in
/// UTF-16 units of the text the part reads as. It doesn't depend on how the text is laid out, so it stays put through
/// a change of window size, type size or reading mode: pages are worked out from it, never the other way round.
/// </summary>
public readonly record struct ReadingPosition(int Part, int Offset) : IComparable<ReadingPosition>
{
    public static ReadingPosition Start => default;

    public int CompareTo(ReadingPosition other) => Part != other.Part ? Part.CompareTo(other.Part) : Offset.CompareTo(other.Offset);

    public static bool operator <(ReadingPosition left, ReadingPosition right) => left.CompareTo(right) < 0;

    public static bool operator >(ReadingPosition left, ReadingPosition right) => left.CompareTo(right) > 0;

    public static bool operator <=(ReadingPosition left, ReadingPosition right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ReadingPosition left, ReadingPosition right) => left.CompareTo(right) >= 0;
}

/// <summary>Where a book came from, when it wasn't a file the user added: a catalog, and the book's id in it.</summary>
public sealed record BookOrigin(string Source, string SourceId);

/// <summary>A place the reader marked, with the words there to tell it by.</summary>
public sealed record Bookmark(long Id, ReadingPosition Position, string Excerpt, DateTimeOffset Created);

/// <summary>The colors a passage is highlighted in, as a marker's.</summary>
public enum HighlightColor
{
    Yellow,
    Green,
    Blue,
    Pink,
    Purple,
}

/// <summary>A passage the reader highlighted, in a part of the book, with their note on it (empty if none).</summary>
/// <param name="Part">The part of the book it is in.</param>
/// <param name="Start">Where in the part's text it starts.</param>
/// <param name="End">Where in the part's text it ends: past the part's end if it went on into the next (as a highlight made elsewhere may).</param>
/// <param name="Excerpt">Its words, on one line, cut short if long.</param>
public sealed record Highlight(long Id, int Part, int Start, int End, HighlightColor Color, string Note, string Excerpt, DateTimeOffset Created)
{
    /// <summary>Where it starts.</summary>
    public ReadingPosition Position => new(Part, Start);
}

/// <summary>
/// A book in the library: what its package says of it, which never changes, and how far the reader got, which
/// does (each a signal, so whatever shows it follows it).
/// </summary>
public sealed class Book
{
    internal Book(long id, BookRecord record)
    {
        Id = id;
        Title = record.Title;
        Authors = record.Authors;
        Language = record.Language;
        Description = record.Description;
        Publisher = record.Publisher;
        Published = record.Published;
        FileName = record.FileName;
        FileHash = record.FileHash;
        FileSize = record.FileSize;
        Origin = record.Origin;
        Added = record.Added;
        HasCover = record.HasCover;
        Opened = new Signal<DateTimeOffset?>(record.Opened);
        Position = new Signal<ReadingPosition?>(record.Position);
        Progress = new Signal<double>(record.Progress);
    }

    /// <summary>The book's row in the library's database.</summary>
    public long Id { get; }

    public string Title { get; }

    /// <summary>Its authors, in the order the book names them.</summary>
    public ImmutableArray<string> Authors { get; }

    /// <summary>Its authors in one line, as a shelf shows them: "Unknown Author" for none.</summary>
    public string Byline => Authors.IsEmpty ? "Unknown Author" : string.Join(", ", Authors);

    public string? Language { get; }

    public string? Description { get; }

    public string? Publisher { get; }

    public string? Published { get; }

    /// <summary>The book's file, relative to the library's folder.</summary>
    public string FileName { get; }

    /// <summary>The SHA-256 of the file, in hex: the same file added twice is one book.</summary>
    public string FileHash { get; }

    public long FileSize { get; }

    public BookOrigin? Origin { get; }

    public DateTimeOffset Added { get; }

    public bool HasCover { get; }

    /// <summary>When it was last opened to read; null if never.</summary>
    public Signal<DateTimeOffset?> Opened { get; }

    /// <summary>Where the reader got to; null if they haven't started.</summary>
    public Signal<ReadingPosition?> Position { get; }

    /// <summary>How much of it is read, from 0 to 1.</summary>
    public Signal<double> Progress { get; }

    public override string ToString() => $"{Title} ({Byline})";
}

/// <summary>A book as the database holds it: what <see cref="Book"/> is made from.</summary>
internal sealed record BookRecord(
    string Title,
    ImmutableArray<string> Authors,
    string? Language,
    string? Description,
    string? Publisher,
    string? Published,
    string FileName,
    string FileHash,
    long FileSize,
    BookOrigin? Origin,
    DateTimeOffset Added,
    bool HasCover,
    DateTimeOffset? Opened = null,
    ReadingPosition? Position = null,
    double Progress = 0);
