using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Cis.Books.Online;

/// <summary>
/// Standard Ebooks. Anyone may read its public feed of its fifteen newest books, which can't be searched; its full
/// OPDS catalog, which can, is for members of its Patrons Circle, who give their email address and no password (HTTP
/// Basic). So without a member's address it shows the newest books, and with one the newest and a search of
/// everything it has.
/// </summary>
/// <remarks>
/// <para>
/// The address may change while a page is coming (the user signs in or out): each search or page goes as the account
/// was when it was asked for. The address is the account's only credential, and goes only to standardebooks.org over
/// HTTPS (<see cref="OpdsCatalog"/>).
/// </para>
/// <para>
/// Its addresses were checked against the live site (2026-12-10): the public feed answers 200 with an Atom feed whose
/// entries enclose their EPUBs, and the OPDS feeds answer 401 with <c>WWW-Authenticate: Basic</c> without an account.
/// </para>
/// </remarks>
public sealed class StandardEbooksCatalog : ICatalog
{
    /// <summary>The public feed of the newest books: plain Atom, fifteen books, no search.</summary>
    public static readonly Uri PublicFeed = new("https://standardebooks.org/feeds/atom/new-releases");

    /// <summary>The members' OPDS feed of the newest books.</summary>
    public static readonly Uri PatronsFeed = new("https://standardebooks.org/feeds/opds/new-releases");

    /// <summary>The members' OPDS search of everything.</summary>
    public const string PatronsSearch = "https://standardebooks.org/feeds/opds/all?query={searchTerms}";

    private readonly HttpClient _http;
    private volatile Account _account;

    /// <param name="patron">A Patrons Circle member's email address to use; null to use the public feed.</param>
    public StandardEbooksCatalog(HttpClient http, string? patron = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _account = Make(patron);
    }

    public string Name => "Standard Ebooks";

    public string Source => "standardebooks";

    public string Featuring => "The newest books";

    /// <summary>Whether everything can be searched: only with a member's address.</summary>
    public bool CanSearch => _account.Patron is not null;

    /// <summary>The Patrons Circle member's address in use; null when the public feed is.</summary>
    public string? Patron => _account.Patron;

    /// <summary>Uses <paramref name="patron"/>'s membership from the next search or page on; null goes back to the public feed.</summary>
    /// <exception cref="ArgumentException">It isn't an email address (<see cref="IsAddress"/>).</exception>
    public void Use(string? patron) => _account = Make(patron);

    /// <summary>
    /// Whether <paramref name="text"/> can be a member's address: an email address, with nothing that couldn't go as
    /// the user of HTTP Basic (no colon, no control characters, no spaces).
    /// </summary>
    public static bool IsAddress(string? text)
    {
        if (text is null || text.Length is < 3 or > 254) return false;
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == text.Length - 1 || text.IndexOf('@', at + 1) >= 0) return false;
        foreach (var c in text)
        {
            if (c == ':' || char.IsWhiteSpace(c) || char.IsControl(c)) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether Standard Ebooks takes <paramref name="patron"/> as a member's address: true if its members' feed opens
    /// with it, false if it is refused.
    /// </summary>
    /// <exception cref="ArgumentException">It isn't an email address.</exception>
    /// <exception cref="CatalogException">Standard Ebooks couldn't be reached or answered with another error.</exception>
    public async Task<bool> Accepts(string patron, CancellationToken cancellation)
    {
        var account = Make(patron);
        try
        {
            _ = await account.Feed.Page(PatronsFeed, cancellation).ConfigureAwait(false);
            return true;
        }
        catch (CatalogException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return false;
        }
    }

    public Task<CatalogPage> Search(string query, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(query);
        var account = _account;
        if (account.Patron is null && !string.IsNullOrWhiteSpace(query))
            throw new CatalogException("Searching Standard Ebooks takes a Patrons Circle membership. Without one, it shows its newest books.");
        return Refused(account, account.Feed.Search(query, cancellation));
    }

    public Task<CatalogPage> Page(Uri next, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(next);
        var account = _account;
        return Refused(account, account.Feed.Page(next, cancellation));
    }

    /// <summary>A member's address refused is told as that, not as the catalog asking for an account.</summary>
    private static async Task<CatalogPage> Refused(Account account, Task<CatalogPage> page)
    {
        try
        {
            return await page.ConfigureAwait(false);
        }
        catch (CatalogException ex) when (account.Patron is not null && ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new CatalogException($"Standard Ebooks didn't take “{account.Patron}” as a Patrons Circle member's address. Sign in again, or sign out.", ex)
            {
                Status = ex.Status,
            };
        }
    }

    private Account Make(string? patron)
    {
        if (patron is null) return new Account(null, new OpdsCatalog(_http, Name, Source, Featuring, PublicFeed, search: null));
        if (!IsAddress(patron)) throw new ArgumentException("A Patrons Circle member is known by an email address.", nameof(patron));
        // Basic, with the address as the user and an empty password, as Standard Ebooks asks.
        var credentials = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(patron + ":")));
        return new Account(patron, new OpdsCatalog(_http, Name, Source, Featuring, PatronsFeed, PatronsSearch, credentials));
    }

    /// <summary>How the catalog is read: as a member (with the address) or by anyone.</summary>
    private sealed record Account(string? Patron, OpdsCatalog Feed);
}
