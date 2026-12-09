using System.Net;
using System.Text;
using Cis.Books.Online;

namespace Cis.Books.Tests.Online;

/// <summary>The online catalogs: reading Gutendex's JSON and OPDS feeds as untrusted answers, and how they fail.</summary>
public sealed class CatalogTests
{
    private static readonly Uri s_from = new("https://gutendex.example/books?search=moby");

    /// <summary>A Gutendex answer as its documentation describes it, with what a server could get wrong among the books.</summary>
    private const string GutendexPage = """
        {
          "count": 4,
          "next": "https://gutendex.example/books?page=2&search=moby",
          "previous": null,
          "results": [
            {
              "id": 2701,
              "title": "Moby Dick; Or,\r\nThe Whale",
              "authors": [{ "name": "Melville, Herman", "birth_year": 1819, "death_year": 1891 }],
              "summaries": ["A whaling voyage.", "Another."],
              "editors": [], "translators": [], "subjects": ["Whaling -- Fiction"], "bookshelves": [],
              "languages": ["en"],
              "copyright": false,
              "media_type": "Text",
              "formats": {
                "text/html; charset=utf-8": "https://www.gutenberg.example/ebooks/2701.html.images",
                "application/epub+zip": "https://www.gutenberg.example/ebooks/2701.epub3.images",
                "image/jpeg": "/cache/epub/2701/pg2701.cover.medium.jpg"
              },
              "download_count": 90000
            },
            { "id": 15, "title": "Moby Dick (no EPUB)", "authors": [], "formats": { "text/plain": "https://x.example/15.txt" } },
            { "id": 16, "authors": [], "formats": { "application/epub+zip": "https://x.example/16.epub" } },
            { "id": 17, "title": "Sneaky", "authors": [{ "name": "Dumas, Alexandre, père" }], "formats": { "application/epub+zip": "javascript:alert(1)" } },
            { "id": 18, "title": "Anonymous", "authors": [{ "name": 3 }], "languages": [5, "fr"], "formats": { "application/epub+zip": "https://x.example/18.epub", "image/jpeg": 4 } },
            "not a book"
          ]
        }
        """;

    [Fact]
    public void Gutendex_books_with_an_epub_are_read_with_their_authors_names_as_they_read()
    {
        var page = GutendexCatalog.Parse(Encoding.UTF8.GetBytes(GutendexPage), s_from, "gutenberg");
        Assert.Equal(4, page.Total);
        Assert.Equal(new Uri("https://gutendex.example/books?page=2&search=moby"), page.Next);
        Assert.Equal(["2701", "18"], page.Books.Select(b => b.SourceId));

        var moby = page.Books[0];
        Assert.Equal("Moby Dick; Or, The Whale", moby.Title);
        Assert.Equal(["Herman Melville"], moby.Authors);
        Assert.Equal("en", moby.Language);
        Assert.Equal("A whaling voyage.", moby.Summary);
        Assert.Equal(new Uri("https://www.gutenberg.example/ebooks/2701.epub3.images"), moby.Epub);
        // A link relative to the answer is made absolute against it.
        Assert.Equal(new Uri("https://gutendex.example/cache/epub/2701/pg2701.cover.medium.jpg"), moby.Cover);

        var anonymous = page.Books[1];
        Assert.Empty(anonymous.Authors);
        Assert.Equal("Unknown Author", anonymous.Byline);
        Assert.Equal("fr", anonymous.Language);
        Assert.Null(anonymous.Cover);
    }

    [Theory]
    [InlineData("Melville, Herman", "Herman Melville")]
    [InlineData("Shelley, Mary Wollstonecraft", "Mary Wollstonecraft Shelley")]
    [InlineData("Dumas, Alexandre, père", "Dumas, Alexandre, père")]
    [InlineData("Homer", "Homer")]
    [InlineData("Anonymous,", "Anonymous,")]
    public void A_gutenberg_name_is_turned_round_only_when_it_is_last_then_first(string name, string read) =>
        Assert.Equal(read, GutendexCatalog.AsRead(name));

    [Theory]
    [InlineData("")]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "results": 3 }""")]
    [InlineData("""{ "results": [ """)]
    public void A_gutendex_answer_that_isnt_a_page_of_books_is_a_catalog_failure(string body) =>
        Assert.Throws<CatalogException>(() => GutendexCatalog.Parse(Encoding.UTF8.GetBytes(body), s_from, "gutenberg"));

    [Fact]
    public void Gutendex_answers_nested_past_its_depth_are_refused()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 100)) + string.Concat(Enumerable.Repeat("]", 100));
        Assert.Throws<CatalogException>(() => GutendexCatalog.Parse(Encoding.UTF8.GetBytes($$"""{ "results": {{deep}} }"""), s_from, "gutenberg"));
    }

    [Fact]
    public async Task A_search_asks_for_books_with_an_epub_having_the_words_and_with_none_the_most_read()
    {
        using var http = new FakeHttp(_ => FakeHttp.Ok("""{ "count": 0, "next": null, "results": [] }"""));
        var catalog = new GutendexCatalog(http.Client(), new Uri("https://gutendex.example/"));
        await catalog.Search("  moby   dick & co ", CancellationToken.None);
        await catalog.Search("", CancellationToken.None);
        Assert.Equal("https://gutendex.example/books?mime_type=application%2Fepub&search=moby%20%20%20dick%20%26%20co", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("https://gutendex.example/books?mime_type=application%2Fepub", http.Requests[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task A_catalog_that_cant_be_reached_asks_for_an_account_or_sends_too_much_is_told_in_words()
    {
        using var unreachable = new FakeHttp((_, _) => throw new HttpRequestException("No route to host"));
        var failure = await Assert.ThrowsAsync<CatalogException>(() => new GutendexCatalog(unreachable.Client()).Search("x", CancellationToken.None));
        Assert.Equal("Project Gutenberg couldn't be reached. Check the connection.", failure.Message);

        using var locked = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        failure = await Assert.ThrowsAsync<CatalogException>(() => OpdsCatalog.StandardEbooks(locked.Client()).Search("x", CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, failure.Status);
        Assert.Equal("Standard Ebooks asks for an account to show this.", failure.Message);

        using var flood = new FakeHttp(_ => FakeHttp.Ok(new byte[CatalogHttp.MaxPageBytes + 1]));
        failure = await Assert.ThrowsAsync<CatalogException>(() => new GutendexCatalog(flood.Client()).Search("x", CancellationToken.None));
        Assert.Equal("Project Gutenberg sent more than a page.", failure.Message);

        // Sent without its length, it is stopped once it passes a page.
        using var stream = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream()) });
        failure = await Assert.ThrowsAsync<CatalogException>(() => new GutendexCatalog(stream.Client()).Search("x", CancellationToken.None));
        Assert.Equal("Project Gutenberg sent more than a page.", failure.Message);
    }

    private const string OpdsFeed = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:dc="http://purl.org/dc/terms/" xmlns:opensearch="http://a9.com/-/spec/opensearch/1.1/">
          <id>https://ebooks.example/feeds/opds/new-releases</id>
          <title>New releases</title>
          <link rel="next" href="/feeds/opds/new-releases?page=2" type="application/atom+xml;profile=opds-catalog;kind=acquisition"/>
          <opensearch:totalResults>120</opensearch:totalResults>
          <entry>
            <id>https://ebooks.example/ebooks/jane-austen/emma</id>
            <title>Emma</title>
            <author><name>Jane Austen</name></author>
            <dc:language>en-GB</dc:language>
            <summary type="html">&lt;p&gt;Handsome, clever, &lt;i&gt;and&lt;/i&gt; rich.&lt;/p&gt;</summary>
            <link rel="http://opds-spec.org/image/thumbnail" href="/images/emma-thumb.jpg" type="image/jpeg"/>
            <link rel="http://opds-spec.org/image" href="/images/emma.jpg" type="image/jpeg"/>
            <link rel="http://opds-spec.org/acquisition/open-access" href="/ebooks/jane-austen/emma/downloads/emma.kepub.epub" type="application/kepub+zip"/>
            <link rel="http://opds-spec.org/acquisition/open-access" href="/ebooks/jane-austen/emma/downloads/emma.epub" type="application/epub+zip"/>
          </entry>
          <entry>
            <id>https://ebooks.example/subjects/fiction</id>
            <title>Fiction</title>
            <link rel="subsection" href="/feeds/opds/subjects/fiction" type="application/atom+xml;profile=opds-catalog"/>
          </entry>
          <entry>
            <id>https://ebooks.example/ebooks/two-authors</id>
            <title>  Two
              Authors </title>
            <author><name>One</name></author><author><name>Two</name></author>
            <content type="xhtml"><div xmlns="http://www.w3.org/1999/xhtml"><p>A <b>joint</b> work.</p></div></content>
            <link rel="http://opds-spec.org/acquisition" href="https://ebooks.example/two.epub" type="application/epub+zip; profile=x"/>
          </entry>
        </feed>
        """;

    [Fact]
    public void An_opds_feeds_books_are_its_entries_with_an_epub_to_acquire()
    {
        var page = OpdsCatalog.Parse(Encoding.UTF8.GetBytes(OpdsFeed), new Uri("https://ebooks.example/feeds/opds/new-releases"), "Ebooks", "ebooks");
        Assert.Equal(120, page.Total);
        Assert.Equal(new Uri("https://ebooks.example/feeds/opds/new-releases?page=2"), page.Next);
        Assert.Equal(["Emma", "Two Authors"], page.Books.Select(b => b.Title));

        var emma = page.Books[0];
        Assert.Equal("https://ebooks.example/ebooks/jane-austen/emma", emma.SourceId);
        Assert.Equal(["Jane Austen"], emma.Authors);
        Assert.Equal("en-GB", emma.Language);
        Assert.Equal("Handsome, clever, and rich.", emma.Summary);
        // The EPUB, not the Kobo one; the full image, not the thumbnail.
        Assert.Equal(new Uri("https://ebooks.example/ebooks/jane-austen/emma/downloads/emma.epub"), emma.Epub);
        Assert.Equal(new Uri("https://ebooks.example/images/emma.jpg"), emma.Cover);

        var two = page.Books[1];
        Assert.Equal("One, Two", two.Byline);
        Assert.Equal("A joint work.", two.Summary);
        Assert.Null(two.Cover);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("<html><body>Bad gateway</body></html>")]
    [InlineData("<feed xmlns=\"http://www.w3.org/2005/Atom\"><entry>")]
    public void An_answer_that_isnt_an_atom_feed_is_a_catalog_failure(string body) =>
        Assert.Throws<CatalogException>(() => OpdsCatalog.Parse(Encoding.UTF8.GetBytes(body), new Uri("https://ebooks.example/"), "Ebooks", "ebooks"));

    [Fact]
    public void A_feeds_document_type_is_neither_loaded_nor_expanded()
    {
        const string Bomb = """
            <?xml version="1.0"?>
            <!DOCTYPE feed [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;"><!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;"><!ENTITY ext SYSTEM "file:///etc/passwd">]>
            <feed xmlns="http://www.w3.org/2005/Atom"><entry><id>x</id><title>Plain&c;&ext;</title>
            <link rel="http://opds-spec.org/acquisition" href="https://e.example/x.epub" type="application/epub+zip"/></entry></feed>
            """;
        var book = Assert.Single(OpdsCatalog.Parse(Encoding.UTF8.GetBytes(Bomb), new Uri("https://ebooks.example/"), "Ebooks", "ebooks").Books);
        // Entities it declares read as nothing: no billion a's, no file.
        Assert.Equal("Plain", book.Title);
    }

    [Fact]
    public void Mutated_answers_only_ever_fail_as_catalog_failures()
    {
        var random = new Random(1234);
        var seeds = new[] { Encoding.UTF8.GetBytes(GutendexPage), Encoding.UTF8.GetBytes(OpdsFeed) };
        for (var round = 0; round < 2000; round++)
        {
            var seed = seeds[round % 2];
            var data = seed.ToArray();
            for (var edits = random.Next(1, 8); edits > 0; edits--)
            {
                switch (random.Next(3))
                {
                    case 0: data[random.Next(data.Length)] = (byte)random.Next(256); break;
                    case 1: data = data[..random.Next(data.Length)]; break;
                    default:
                        var at = random.Next(data.Length);
                        data = [.. data[..at], .. data[at..].Skip(random.Next(1, 20))];
                        break;
                }
                if (data.Length == 0) break;
            }
            try
            {
                if (round % 2 == 0) _ = GutendexCatalog.Parse(data, s_from, "gutenberg");
                else _ = OpdsCatalog.Parse(data, new Uri("https://ebooks.example/"), "Ebooks", "ebooks");
            }
            catch (CatalogException)
            {
            }
        }
    }

    /// <summary>A body that never ends, as a server gone wrong sends.</summary>
    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => count;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
