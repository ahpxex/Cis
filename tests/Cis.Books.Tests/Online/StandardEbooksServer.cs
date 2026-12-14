using System.Net;
using Cis.Testing;

namespace Cis.Books.Tests.Online;

/// <summary>
/// Standard Ebooks in memory: its public feed of new releases is the one recorded from the live site; its members'
/// OPDS feeds answer 401 without a member's address (member@example.com), as the live ones do, and hold Emma,
/// Persuasion, The Italian and Middlemarch, a search for "emma" just Emma; covers are solid squares.
/// </summary>
internal sealed class StandardEbooksServer
{
    /// <summary>"member@example.com:" in Base64, as HTTP Basic sends it.</summary>
    public const string Member = "bWVtYmVyQGV4YW1wbGUuY29tOg==";

    /// <summary>The path and query of every request, in order.</summary>
    public List<string> Asked { get; } = [];

    public FakeHttp Http() => new(request =>
    {
        var uri = request.RequestUri!;
        lock (Asked) Asked.Add(uri.PathAndQuery);
        if (uri.AbsolutePath == "/feeds/atom/new-releases")
            return FakeHttp.Ok(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Online", "StandardEbooksNewReleases.xml")), "application/atom+xml");
        if (uri.AbsolutePath.StartsWith("/feeds/opds/", StringComparison.Ordinal))
        {
            if (request.Headers.Authorization is not { Scheme: "Basic", Parameter: Member })
            {
                var refused = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                refused.Headers.WwwAuthenticate.ParseAdd("Basic realm=\"Enter your Patrons Circle email address and leave the password empty.\"");
                return refused;
            }
            return FakeHttp.Ok(uri.Query.Contains("query=emma", StringComparison.Ordinal)
                ? Feed(("emma", "Emma", "Jane Austen"))
                : Feed(("emma", "Emma", "Jane Austen"), ("persuasion", "Persuasion", "Jane Austen"), ("the-italian", "The Italian", "Ann Radcliffe"),
                    ("middlemarch", "Middlemarch", "George Eliot")), "application/atom+xml");
        }
        if (uri.AbsolutePath.EndsWith("/cover-thumbnail.jpg", StringComparison.Ordinal)) return FakeHttp.Ok(Solid(70, 105), "image/png");
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    });

    private static string Feed(params (string Id, string Title, string Author)[] books) => $"""
        <feed xmlns="http://www.w3.org/2005/Atom">
          <title>Standard Ebooks</title>
          {string.Concat(books.Select(b => $"""
            <entry>
              <id>https://standardebooks.org/ebooks/{b.Id}</id><title>{b.Title}</title><author><name>{b.Author}</name></author>
              <link rel="http://opds-spec.org/acquisition/open-access" type="application/epub+zip" href="/ebooks/{b.Id}/downloads/{b.Id}.epub"/>
            </entry>
            """))}
        </feed>
        """;

    private static byte[] Solid(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (120, 40, 40, 255);
        return Png.Encode(width, height, rgba);
    }
}
