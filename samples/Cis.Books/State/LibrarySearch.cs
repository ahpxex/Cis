using System.Globalization;
using Cis.Books.Library;

namespace Cis.Books;

/// <summary>
/// What a search of the library finds: the books whose title or authors hold every word searched for, wherever in them,
/// whatever the case, accents or width ("bronte" finds "Brontë", "jane emma" finds Jane Austen's Emma).
/// </summary>
public static class LibrarySearch
{
    private const CompareOptions Loose =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;

    /// <summary>The words of <paramref name="query"/>, split at white space: none for a query of only spaces.</summary>
    public static string[] Words(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether <paramref name="book"/>'s title or authors hold each of <paramref name="words"/>; any book, for no words.</summary>
    public static bool Matches(Book book, ReadOnlySpan<string> words)
    {
        ArgumentNullException.ThrowIfNull(book);
        foreach (var word in words)
        {
            if (!Holds(book.Title, word) && !book.Authors.Any(author => Holds(author, word))) return false;
        }
        return true;
    }

    private static bool Holds(string text, string word) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, Loose) >= 0;
}
