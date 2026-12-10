using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Xml.Linq;
using Cis.Books.Epub;

namespace Cis.Books.Online;

/// <summary>
/// A catalog published as an Atom feed: an OPDS 1.2 acquisition feed, or a plain Atom feed whose entries enclose an
/// EPUB (as Standard Ebooks' public feed of its newest books does). Its entries with an EPUB to acquire are its books;
/// entries that only lead to other feeds are left out.
/// </summary>
/// <remarks>
/// <para>
/// The feed is read as untrusted, as a book's own XML is (<see cref="BookXml"/>): no document type, bounded depth and
/// size. A summary given as HTML is read as plain text. A catalog that asks for an account answers 401 or 403, which
/// is told as such (<see cref="CatalogException.Status"/>).
/// </para>
/// <para>
/// An account's credentials go only to the server the featured feed is on, over HTTPS: a feed's links (its next
/// page) may lead anywhere, and the account isn't theirs to see.
/// </para>
/// </remarks>
public sealed class OpdsCatalog : ICatalog
{
    private static readonly XNamespace s_atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace s_dcterms = "http://purl.org/dc/terms/";
    private static readonly XNamespace s_dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace s_media = "http://search.yahoo.com/mrss/";

    private readonly HttpClient _http;
    private readonly Uri _featured;
    private readonly string? _search;
    private readonly AuthenticationHeaderValue? _authorization;

    /// <param name="name">What the catalog is called.</param>
    /// <param name="source">The name its books are recorded under.</param>
    /// <param name="featuring">What the featured feed's books are, as the window says it.</param>
    /// <param name="featured">The feed shown before anything is searched for.</param>
    /// <param name="search">The search feed's address with <c>{searchTerms}</c> where the words go (as OpenSearch writes it); null if it has none.</param>
    /// <param name="authorization">An account's credentials, sent to the featured feed's server only, over HTTPS; null for none.</param>
    public OpdsCatalog(HttpClient http, string name, string source, string featuring, Uri featured, string? search,
        AuthenticationHeaderValue? authorization = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(featuring);
        ArgumentNullException.ThrowIfNull(featured);
        if (search is not null && !search.Contains("{searchTerms}", StringComparison.Ordinal))
            throw new ArgumentException("A search address has {searchTerms} where the words go.", nameof(search));
        if (authorization is not null && featured.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("An account's credentials are only sent over HTTPS.", nameof(authorization));
        _http = http;
        Name = name;
        Source = source;
        Featuring = featuring;
        _featured = featured;
        _search = search;
        _authorization = authorization;
    }

    public string Name { get; }

    public string Source { get; }

    public string Featuring { get; }

    public bool CanSearch => _search is not null;

    public Task<CatalogPage> Search(string query, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query)) return Page(_featured, cancellation);
        if (_search is null) throw new CatalogException($"{Name} can't be searched.");
        return Page(new Uri(_search.Replace("{searchTerms}", Uri.EscapeDataString(query.Trim()), StringComparison.Ordinal)), cancellation);
    }

    public async Task<CatalogPage> Page(Uri next, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(next);
        var data = await CatalogHttp.Get(_http, next, Name, cancellation, authorization: AuthorizationFor(next)).ConfigureAwait(false);
        return Parse(data, next, Name, Source);
    }

    /// <summary>The credentials to send to <paramref name="uri"/>: the account's if it is on the featured feed's server over HTTPS, otherwise none.</summary>
    internal AuthenticationHeaderValue? AuthorizationFor(Uri uri) =>
        _authorization is not null && uri.Scheme == Uri.UriSchemeHttps && Uri.Compare(uri, _featured, UriComponents.SchemeAndServer, UriFormat.UriEscaped,
            StringComparison.OrdinalIgnoreCase) == 0
            ? _authorization
            : null;

    /// <summary>The books in the feed in <paramref name="data"/>, fetched from <paramref name="from"/>.</summary>
    /// <exception cref="CatalogException">It isn't an Atom feed.</exception>
    internal static CatalogPage Parse(byte[] data, Uri from, string name, string source)
    {
        XDocument document;
        try
        {
            document = BookXml.Load(data, from.AbsolutePath);
        }
        catch (InvalidBookException ex)
        {
            throw new CatalogException($"{name} sent something that couldn't be read.", ex);
        }
        if (document.Root is not { } feed || feed.Name != s_atom + "feed") throw new CatalogException($"{name} sent something other than a catalog.");
        var books = ImmutableArray.CreateBuilder<CatalogBook>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in feed.Elements(s_atom + "entry"))
        {
            if (Book(entry, from, source) is { } book && seen.Add(book.SourceId)) books.Add(book);
        }
        var next = Links(feed, from).FirstOrDefault(link => link.Rel == "next").Uri;
        int? total = int.TryParse(feed.Elements().FirstOrDefault(e => e.Name.LocalName == "totalResults")?.Value, out var count) && count >= 0 ? count : null;
        return new CatalogPage(books.ToImmutable(), total, next);
    }

    private static CatalogBook? Book(XElement entry, Uri from, string source)
    {
        var title = Clean(entry.Element(s_atom + "title")?.Value);
        if (title.Length == 0) return null;
        // An OPDS acquisition if there is one, else the first EPUB the entry encloses (a plain Atom feed's way, the
        // first being the one the feed recommends).
        Uri? acquisition = null, enclosure = null, image = null, thumbnail = null;
        foreach (var (rel, type, uri) in Links(entry, from))
        {
            if (uri is null) continue;
            if (acquisition is null && rel.StartsWith("http://opds-spec.org/acquisition", StringComparison.Ordinal) && IsEpub(type)) acquisition = uri;
            else if (enclosure is null && rel == "enclosure" && IsEpub(type)) enclosure = uri;
            else if (image is null && rel == "http://opds-spec.org/image") image = uri;
            else if (thumbnail is null && rel == "http://opds-spec.org/image/thumbnail") thumbnail = uri;
        }
        if ((acquisition ?? enclosure) is not { } epub) return null;
        // Media RSS's thumbnail, as a plain Atom feed gives a cover.
        thumbnail ??= entry.Elements(s_media + "thumbnail").Select(t => CatalogHttp.Link(from, (string?)t.Attribute("url"))).FirstOrDefault(u => u is not null);
        var id = Clean(entry.Element(s_atom + "id")?.Value);
        var authors = entry.Elements(s_atom + "author").Select(author => Clean(author.Element(s_atom + "name")?.Value)).Where(n => n.Length > 0).ToImmutableArray();
        var language = Clean((entry.Element(s_dcterms + "language") ?? entry.Element(s_dc + "language"))?.Value);
        return new CatalogBook(source, id.Length > 0 ? id : epub.AbsoluteUri, title, authors, language.Length > 0 ? language : null, Summary(entry), epub,
            image ?? thumbnail);
    }

    /// <summary>The entry's summary (or content) as plain text; null if it has none.</summary>
    private static string? Summary(XElement entry)
    {
        var element = entry.Element(s_atom + "summary") ?? entry.Element(s_atom + "content");
        if (element is null) return null;
        var type = (string?)element.Attribute("type");
        var text = type switch
        {
            "html" => PlainText.FromMarkup(element.Value),
            // Inline XHTML: its text, as it would read.
            "xhtml" => PlainText.FromMarkup(string.Concat(element.Nodes().Select(node => node.ToString()))),
            _ => Clean(element.Value),
        };
        return text.Length > 0 ? text : null;
    }

    /// <summary>An EPUB's media type, with or without parameters ("application/epub+zip; profile=…").</summary>
    private static bool IsEpub(string type) => type.Split(';')[0].Trim().Equals("application/epub+zip", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string Rel, string Type, Uri? Uri)> Links(XElement element, Uri from) =>
        element.Elements(s_atom + "link").Select(link => (((string?)link.Attribute("rel") ?? "alternate").Trim(), ((string?)link.Attribute("type") ?? "").Trim(),
            CatalogHttp.Link(from, (string?)link.Attribute("href"))));

    private static string Clean(string? text) => text is null ? "" : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
