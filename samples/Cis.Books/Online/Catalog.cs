using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;

namespace Cis.Books.Online;

/// <summary>A book a catalog offers: what it is, where its EPUB is, and its cover.</summary>
/// <param name="Source">The catalog's name for itself, as the library records where a book came from (<see cref="Library.BookOrigin"/>).</param>
/// <param name="SourceId">The catalog's id for the book.</param>
/// <param name="Authors">Its authors, as their names read ("Herman Melville").</param>
/// <param name="Summary">What the catalog says of it, as plain text; null if nothing.</param>
/// <param name="Cover">Its cover image; null if the catalog has none.</param>
public sealed record CatalogBook(string Source, string SourceId, string Title, ImmutableArray<string> Authors, string? Language, string? Summary,
    Uri Epub, Uri? Cover)
{
    /// <summary>Its authors as one line, as the shelf shows them.</summary>
    public string Byline => Authors.IsEmpty ? "Unknown Author" : string.Join(", ", Authors);
}

/// <summary>A page of a catalog's books, and where the next one is.</summary>
/// <param name="Total">How many books the query has in all, if the catalog says.</param>
/// <param name="Next">The next page; null if this is the last.</param>
public sealed record CatalogPage(ImmutableArray<CatalogBook> Books, int? Total, Uri? Next)
{
    public static CatalogPage Empty { get; } = new([], 0, null);
}

/// <summary>Why a catalog couldn't give a page, in words for the user.</summary>
public sealed class CatalogException : Exception
{
    public CatalogException(string message)
        : base(message)
    {
    }

    public CatalogException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>The HTTP status the catalog answered with, if that was what went wrong.</summary>
    public HttpStatusCode? Status { get; init; }
}

/// <summary>An online catalog of free books: its featured books, a search, and further pages of either.</summary>
public interface ICatalog
{
    /// <summary>What the catalog is called, as the sidebar shows it.</summary>
    string Name { get; }

    /// <summary>The name a book from it is recorded under (<see cref="CatalogBook.Source"/>).</summary>
    string Source { get; }

    /// <summary>What the books it shows before anything is searched for are, as the window says it ("Popular free books").</summary>
    string Featuring { get; }

    /// <summary>
    /// Whether it can be searched now. One that can't only shows what it features, and <see cref="Search"/> with words
    /// fails. It may change, as when the user signs in to an account that may search.
    /// </summary>
    bool CanSearch { get; }

    /// <summary>
    /// The books matching <paramref name="query"/> (words of titles and authors), or with an empty one what the catalog
    /// features (the most read, or the newest).
    /// </summary>
    /// <exception cref="CatalogException">It couldn't be reached, or its answer couldn't be read.</exception>
    Task<CatalogPage> Search(string query, CancellationToken cancellation);

    /// <summary>The page at <paramref name="next"/>, from a page's <see cref="CatalogPage.Next"/>.</summary>
    /// <exception cref="CatalogException">It couldn't be reached, or its answer couldn't be read.</exception>
    Task<CatalogPage> Page(Uri next, CancellationToken cancellation);
}

/// <summary>Fetching a catalog's answers: bounded in size, with failures told as <see cref="CatalogException"/>.</summary>
internal static class CatalogHttp
{
    /// <summary>The most a catalog's page may take; a larger answer isn't a page.</summary>
    public const int MaxPageBytes = 8 << 20;

    /// <summary>
    /// The body of a GET of <paramref name="uri"/>, at most <paramref name="limit"/> bytes, sent with
    /// <paramref name="authorization"/> if given (the caller decides which servers may have it).
    /// </summary>
    public static async Task<byte[]> Get(HttpClient http, Uri uri, string name, CancellationToken cancellation, int limit = MaxPageBytes,
        AuthenticationHeaderValue? authorization = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = authorization;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var message = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{name} asks for an account to show this.",
                    HttpStatusCode.NotFound => $"{name} doesn't have this page.",
                    HttpStatusCode.TooManyRequests => $"{name} is busy. Try again in a while.",
                    _ => $"{name} answered with an error ({(int)response.StatusCode}).",
                };
                throw new CatalogException(message) { Status = response.StatusCode };
            }
            return await ReadLimited(response.Content, limit, name, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new CatalogException($"{name} couldn't be reached. Check the connection.", ex);
        }
    }

    private static async Task<byte[]> ReadLimited(HttpContent content, int limit, string name, CancellationToken cancellation)
    {
        if (content.Headers.ContentLength > limit) throw new CatalogException($"{name} sent more than a page.");
        using var stream = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit) throw new CatalogException($"{name} sent more than a page.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>A link from a catalog's answer, made absolute against <paramref name="baseUri"/>; null if it isn't an HTTP(S) link.</summary>
    public static Uri? Link(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href.Trim(), out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? uri : null;
    }
}
