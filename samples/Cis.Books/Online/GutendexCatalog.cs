using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Cis.Books.Online;

/// <summary>
/// Project Gutenberg's books, through a Gutendex server (a JSON catalog of them): the most downloaded, or those whose
/// titles and authors have the words searched for, each with its EPUB and cover on Project Gutenberg.
/// </summary>
/// <remarks>
/// Gutendex asks those who use it a lot to run their own server, so the server is given (<see cref="DefaultServer"/>
/// is its public one). Its answers are read as untrusted: bounded in size, and a book without an EPUB or a title is
/// left out rather than failing the page.
/// </remarks>
public sealed class GutendexCatalog : ICatalog
{
    /// <summary>The public Gutendex server.</summary>
    public static readonly Uri DefaultServer = new("https://gutendex.com/");

    private readonly HttpClient _http;
    private readonly Uri _server;

    public GutendexCatalog(HttpClient http, Uri? server = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _server = server ?? DefaultServer;
    }

    public string Name => "Project Gutenberg";

    public string Source => "gutenberg";

    public string Featuring => "Popular free books";

    public bool CanSearch => true;

    public Task<CatalogPage> Search(string query, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Only books with an EPUB; with no words, the most downloaded (Gutendex's own order).
        var path = "books?mime_type=application%2Fepub";
        if (!string.IsNullOrWhiteSpace(query)) path += "&search=" + Uri.EscapeDataString(query.Trim());
        return Page(new Uri(_server, path), cancellation);
    }

    public async Task<CatalogPage> Page(Uri next, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(next);
        var data = await CatalogHttp.Get(_http, next, Name, cancellation).ConfigureAwait(false);
        return Parse(data, next, Source);
    }

    /// <summary>A page of books from Gutendex's JSON in <paramref name="data"/>, fetched from <paramref name="from"/>.</summary>
    /// <exception cref="CatalogException">It isn't a page of books.</exception>
    internal static CatalogPage Parse(byte[] data, Uri from, string source)
    {
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Project Gutenberg's catalog sent something other than a list of books.");
            var books = ImmutableArray.CreateBuilder<CatalogBook>();
            foreach (var result in results.EnumerateArray())
            {
                if (Book(result, from, source) is { } book) books.Add(book);
            }
            int? total = root.TryGetProperty("count", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) && n >= 0 ? n : null;
            var next = root.TryGetProperty("next", out var link) && link.ValueKind == JsonValueKind.String ? CatalogHttp.Link(from, link.GetString()) : null;
            return new CatalogPage(books.ToImmutable(), total, next);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // A string's UTF-8 is checked as it is read, which throws InvalidOperationException.
            throw new CatalogException("Project Gutenberg's catalog sent something that couldn't be read.", ex);
        }
    }

    private static CatalogBook? Book(JsonElement result, Uri from, string source)
    {
        if (result.ValueKind != JsonValueKind.Object) return null;
        if (!result.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.Number || !idValue.TryGetInt64(out var id) || id <= 0) return null;
        var title = Text(result, "title");
        if (title is null) return null;
        if (!result.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Object) return null;
        Uri? epub = null, cover = null;
        foreach (var format in formats.EnumerateObject())
        {
            if (format.Value.ValueKind != JsonValueKind.String) continue;
            // A type may carry parameters ("text/html; charset=utf-8").
            var type = format.Name.Split(';')[0].Trim();
            if (epub is null && type.Equals("application/epub+zip", StringComparison.OrdinalIgnoreCase)) epub = CatalogHttp.Link(from, format.Value.GetString());
            else if (cover is null && type.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase)) cover = CatalogHttp.Link(from, format.Value.GetString());
        }
        if (epub is null) return null;
        var authors = ImmutableArray.CreateBuilder<string>();
        if (result.TryGetProperty("authors", out var people) && people.ValueKind == JsonValueKind.Array)
        {
            foreach (var person in people.EnumerateArray())
            {
                if (person.ValueKind == JsonValueKind.Object && Text(person, "name") is { } name) authors.Add(AsRead(name));
            }
        }
        var language = First(result, "languages");
        var summary = First(result, "summaries");
        return new CatalogBook(source, id.ToString(CultureInfo.InvariantCulture), title, authors.ToImmutable(), language, summary, epub, cover);
    }

    /// <summary>A name as it reads: Gutenberg's "Melville, Herman" as "Herman Melville"; one with more commas, as it is.</summary>
    internal static string AsRead(string name)
    {
        var parts = name.Split(',');
        if (parts.Length != 2) return name;
        var (last, first) = (parts[0].Trim(), parts[1].Trim());
        return first.Length == 0 || last.Length == 0 ? name : $"{first} {last}";
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && Clean(value.GetString()) is { Length: > 0 } text ? text : null;

    private static string? First(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array) return null;
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind == JsonValueKind.String && Clean(value.GetString()) is { Length: > 0 } text) return text;
        }
        return null;
    }

    /// <summary>Whitespace runs (line breaks in long titles) as one space, the ends trimmed.</summary>
    private static string? Clean(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
