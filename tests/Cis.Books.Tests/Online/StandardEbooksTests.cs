using System.Net;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;

namespace Cis.Books.Tests.Online;

/// <summary>
/// Standard Ebooks as the user meets it: its newest books from its public feed, with no search, then signing in to
/// its Patrons Circle (a refused address told, a member's taken and kept for next time) to search everything, and
/// signing out. The server is in memory: its public feed is the one recorded from the live site, its members' feeds
/// answer 401 without a member's address, as the live ones do.
/// </summary>
public sealed class StandardEbooksTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-standard-ebooks-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    /// <summary>"member@example.com:" in Base64, as HTTP Basic sends it.</summary>
    private const string Member = "bWVtYmVyQGV4YW1wbGUuY29tOg==";

    private readonly List<string> _asked = [];

    private FakeHttp Server() => new(request =>
    {
        var uri = request.RequestUri!;
        lock (_asked) _asked.Add(uri.PathAndQuery);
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

    private BooksHarness Open(FakeHttp server)
    {
        var ui = new BooksHarness(Library, size: new Size(900, 600), http: server);
        ui.WaitFor(ui.State.Opening);
        return ui;
    }

    private static CatalogBrowser Catalog(BooksHarness ui) => Assert.Single(ui.State.Catalogs, c => c.Catalog == ui.State.StandardEbooks);

    /// <summary>Replaces what the focused box holds with <paramref name="text"/> and submits it.</summary>
    private static void Type(BooksHarness ui, string text)
    {
        // Select All goes to the box as the platform's editing command, not as a key the window uses.
        ui.Press(Key.A, ui.Platform.KeyBindings.ShortcutModifier());
        ui.View.SendText(text);
        ui.Press(Key.Enter);
    }

    [Fact]
    public void Without_a_membership_the_newest_books_show_and_a_members_address_lets_everything_be_searched_until_signing_out()
    {
        using var server = Server();
        using (var ui = Open(server))
        {
            ui.Show("Standard Ebooks");
            var catalog = Catalog(ui);
            ui.WaitUntil(() => catalog.Books.Peek().Length == 3 && !catalog.Loading.Peek());
            Assert.Equal(["When We Were Very Young", "The Italian", "An Enquiry Concerning the Principles of Morals"], ui.Books());
            Assert.True(ui.Has("The newest books"));
            Assert.Equal(["/feeds/atom/new-releases"], _asked.Where(a => a.StartsWith("/feeds/", StringComparison.Ordinal)));
            // Nothing to search with, here or from the library's search.
            Assert.False(ui.Has("Search Standard Ebooks"));
            Assert.True(ui.Has("These are Standard Ebooks’ newest books. Members of its Patrons Circle can search everything it has. "
                + "Standard Ebooks is made by volunteers and paid for by donations: if you can, give at standardebooks.org/donate."));

            ui.Click("Sign In…");
            Type(ui, "not an address");
            Assert.True(ui.Has("Give the email address you joined the Patrons Circle with."));
            Type(ui, "stranger@example.com");
            ui.WaitUntil(() => !ui.State.SigningIn.Peek());
            Assert.True(ui.Has("Standard Ebooks didn't take “stranger@example.com” as a Patrons Circle member's address."));
            Assert.Null(ui.State.Patron.Peek());
            // Escape puts the box and the refusal away, as Cancel does.
            ui.Press(Key.Escape);
            Assert.False(ui.Has("Standard Ebooks didn't take “stranger@example.com” as a Patrons Circle member's address."));
            Assert.Null(ui.State.SignInProblem.Peek());
            Assert.True(ui.Has("Sign In…"));

            ui.Click("Sign In…");
            Type(ui, "member@example.com");
            ui.WaitUntil(() => ui.State.Patron.Peek() is not null && catalog.Books.Peek().Length == 4 && !catalog.Loading.Peek());
            Assert.True(ui.Has("Signed in to the Patrons Circle as member@example.com: everything Standard Ebooks has can be searched."));
            Assert.Equal(["Emma", "Persuasion", "The Italian", "Middlemarch"], ui.Books());
            Assert.Null(ui.State.SignInProblem.Peek());

            ui.Click("Search Standard Ebooks");
            ui.View.SendText("emma");
            ui.Press(Key.Enter);
            ui.WaitUntil(() => !catalog.Loading.Peek());
            Assert.Equal(["Emma"], ui.Books());
            Assert.Contains("/feeds/opds/all?query=emma", _asked);
        }

        // Kept for next time: searched from the library at once, signed in.
        using (var ui = Open(server))
        {
            Assert.Equal("member@example.com", ui.State.Patron.Peek());
            ui.Click("Search Library");
            ui.View.SendText("emma");
            ui.Frames();
            ui.Click("Search Standard Ebooks for “emma”");
            var catalog = Catalog(ui);
            ui.WaitUntil(() => !catalog.Loading.Peek());
            Assert.Equal(["Emma"], ui.Books());

            // Signed out, the newest books again, and the search goes with the account.
            ui.Click("Sign Out");
            ui.WaitUntil(() => catalog.Books.Peek().Length == 3 && !catalog.Loading.Peek());
            Assert.Null(ui.State.Patron.Peek());
            Assert.Equal("", catalog.Query.Peek());
            Assert.False(ui.Has("Search Standard Ebooks"));
            Assert.Equal("When We Were Very Young", ui.Books()[0]);
        }

        using (var ui = Open(server))
        {
            Assert.Null(ui.State.Patron.Peek());
            Assert.False(ui.State.StandardEbooks.CanSearch);
        }
    }

    [Fact]
    public void Closing_the_window_while_signing_in_stops_asking_and_keeps_nothing()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Standard Ebooks takes its time over the address, answering only once the question is withdrawn.
        using var server = new FakeHttp(async (request, cancellation) =>
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/feeds/opds/", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            asked.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellation);
            }
            catch (OperationCanceledException)
            {
                stopped.TrySetResult();
                throw;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using (var ui = Open(server))
        {
            // Started as the app's own events start it, so it carries on on the UI thread.
            ui.Do(() =>
            {
                _ = ui.State.SignIn("member@example.com");
                return Task.CompletedTask;
            });
            Assert.True(SpinWait.SpinUntil(() => asked.Task.IsCompleted, HeadlessPlatform.DefaultWait), "Standard Ebooks was never asked.");
            ui.View.Dispose();
            Assert.True(SpinWait.SpinUntil(() => stopped.Task.IsCompleted, HeadlessPlatform.DefaultWait), "The question wasn't withdrawn as the window closed.");
            ui.Platform.RunUntil(() => !ui.State.SigningIn.Peek());
            Assert.Null(ui.State.Patron.Peek());
            Assert.Null(ui.State.SignInProblem.Peek());
        }

        using var again = Open(server);
        Assert.Null(again.State.Patron.Peek());
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
