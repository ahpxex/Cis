using Cis.Books.Tests.Online;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.UI;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Books.Tests.EndToEnd;

/// <summary>
/// Getting books from the app's sources, end to end, as the user does and only through what the window shows and
/// assistive technology reads: Project Gutenberg's popular books and a search of them, a search of the library carried
/// on there, a book got, read, or stopped on its way, a source that can't be reached or a download it refuses (read
/// out as well as shown); and
/// Standard Ebooks' newest books, then signing in to its Patrons Circle to search all it has, kept in the keychain for
/// next time until signing out. The sources are servers in memory (<see cref="Gutendex"/>, <see cref="StandardEbooksServer"/>).
/// </summary>
public sealed class SourcesTests : IDisposable
{
    private readonly ScratchLibrary _scratch = new();

    public void Dispose() => _scratch.Dispose();

    /// <summary>A place in the sidebar: a shelf of the library, or a source.</summary>
    private static Locator Place(AppSession ui, string name) => ui.GetByRole(AccessibilityRole.ListItem, name, LabelMatch.Prefix);

    /// <summary>The books shown, the library's or a source's.</summary>
    private static Locator Books(AppSession ui) => ui.GetByRole(AccessibilityRole.List, "Books").GetByRole(AccessibilityRole.ListItem);

    private static AppSession Gutenberg(ScratchLibrary scratch, Gutendex source)
    {
        var ui = scratch.Launch(http: source.Http());
        Place(ui, "Project Gutenberg").Click();
        return ui;
    }

    [Fact]
    public void Project_Gutenberg_shows_its_popular_books_page_after_page_and_finds_what_is_searched_for()
    {
        var source = new Gutendex();
        using var ui = _scratch.Launch(http: source.Http());
        // Nothing is asked of a source until it is shown.
        Assert.Empty(source.Asked);

        Place(ui, "Project Gutenberg").Click();
        Expect(ui.GetByText("Popular free books")).ToBeVisible();
        // The first page, then the next as its end comes into view.
        Expect(Books(ui)).ToHaveLabels("Emma", "Moby Dick", "Pride and Prejudice");
        // Each read with its author.
        Expect(ui.GetByRole(AccessibilityRole.Button, "About Moby Dick, by Herman Melville")).ToBeVisible();

        var search = ui.GetByRole(AccessibilityRole.TextField, "Search Project Gutenberg");
        search.Fill("persuasion");
        search.Press(Key.Enter);
        Expect(ui.GetByText("1 book for “persuasion”")).ToBeVisible();
        Expect(Books(ui)).ToHaveLabels("Persuasion");

        // The library is a click away, and the source keeps its place.
        Place(ui, "All Books").Click();
        Expect(ui.GetByText("No Books Yet")).ToBeVisible();
        Place(ui, "Project Gutenberg").Click();
        Expect(Books(ui)).ToHaveLabels("Persuasion");
        Expect(search).ToHaveValue("persuasion");
    }

    [Fact]
    public void What_the_library_doesnt_have_is_looked_for_in_a_source_with_the_same_words()
    {
        var source = new Gutendex();
        using var ui = _scratch.Launch(http: source.Http());
        var library = ui.GetByRole(AccessibilityRole.TextField, "Search Library");
        library.Fill("persuasion");
        Expect(ui.GetByText("No books in your library", LabelMatch.Prefix)).ToBeVisible();
        // Nothing is asked of a source while only the library is searched.
        Assert.Empty(source.Asked);

        ui.GetByRole(AccessibilityRole.Button, "Search Project Gutenberg for “persuasion”").Click();
        Expect(ui.GetByText("1 book for “persuasion”")).ToBeVisible();
        Expect(Books(ui)).ToHaveLabels("Persuasion");
        // The words move to the source's own box.
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Search Project Gutenberg")).ToHaveValue("persuasion");
        Expect(library).ToHaveValue("");
        Expect(Place(ui, "Project Gutenberg")).ToBeSelected();
    }

    [Fact]
    public void A_book_got_comes_into_the_library_and_reads()
    {
        using var ui = Gutenberg(_scratch, new Gutendex());
        ui.GetByRole(AccessibilityRole.Button, "Get Emma").Click();
        ui.GetByRole(AccessibilityRole.Button, "Read Emma").Click();
        Expect(ui.GetByRole(AccessibilityRole.TextArea, "Emma")).ToHaveValue("Emma goes on, part 0.", LabelMatch.Prefix);

        ui.GetByRole(AccessibilityRole.Button, "‹ Library").Click();
        Place(ui, "All Books").Click();
        Expect(Books(ui)).ToHaveLabels("Emma");
    }

    [Fact]
    public void A_download_says_how_far_it_has_come_and_a_click_stops_it()
    {
        // The source holds the book at half until let through, which it never is here.
        using var gate = new SemaphoreSlim(0);
        using var ui = Gutenberg(_scratch, new Gutendex { Gate = gate });
        ui.GetByRole(AccessibilityRole.Button, "Get Emma").Click();

        var stop = ui.GetByRole(AccessibilityRole.Button, "Stop getting Emma, 50% downloaded");
        Expect(stop).ToBeVisible();
        Expect(Place(ui, "Project Gutenberg, 1 book coming")).ToBeVisible();

        stop.Click();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Get Emma")).ToBeVisible();
        Expect(Place(ui, "Project Gutenberg, 1 book coming")).ToBeHidden();
        Place(ui, "All Books").Click();
        Expect(ui.GetByText("No Books Yet")).ToBeVisible();
    }

    [Fact]
    public void A_source_that_cant_be_reached_says_so_and_is_tried_again()
    {
        var source = new Gutendex { Down = true };
        using var ui = Gutenberg(_scratch, source);
        Expect(ui.GetByText("Project Gutenberg couldn't be reached. Check the connection.")).ToBeVisible();
        Expect(Books(ui)).ToHaveCount(0);

        source.Down = false;
        ui.GetByRole(AccessibilityRole.Button, "Try Again").Click();
        Expect(Books(ui)).ToHaveLabels("Emma", "Moby Dick", "Pride and Prejudice");
        Expect(ui.GetByText("Project Gutenberg couldn't be reached. Check the connection.")).ToBeHidden();
    }

    [Fact]
    public void A_books_details_say_what_it_is_and_get_it_and_a_refused_download_says_why()
    {
        const string Frankenstein = "Frankenstein; Or, The Modern Prometheus";
        using var ui = Gutenberg(_scratch, new Gutendex { Refusing = true });

        ui.GetByRole(AccessibilityRole.Button, "About Emma, by Jane Austen").Click();
        var details = ui.GetByRole(AccessibilityRole.Dialog, "About Emma");
        Expect(details.GetByText("A novel about Emma.")).ToBeVisible();
        Expect(details.GetByText("English")).ToBeVisible();
        details.GetByRole(AccessibilityRole.Button, "Get Emma").Click();
        Expect(details.GetByRole(AccessibilityRole.Button, "Read Emma")).ToBeVisible();
        ui.Press(Key.Escape);
        Expect(details).ToBeHidden();

        // What the source sent instead of the book is said beside the button, and why in the details.
        ui.GetByRole(AccessibilityRole.Button, $"Get {Frankenstein}").Click();
        Expect(ui.GetByRole(AccessibilityRole.Button, $"Try again to get {Frankenstein}")).ToBeVisible();
        Expect(ui.GetByText("Failed: The server sent a web page instead of the book.")).ToBeVisible();
        // Read out too, wherever the user is by then.
        Assert.Contains(ui.View.Announcements, said => said.Message == $"“{Frankenstein}” couldn't be downloaded: The server sent a web page instead of the book."
            && said.Priority == AnnouncementPriority.Assertive);
        ui.GetByRole(AccessibilityRole.Button, $"About {Frankenstein}, by Mary Wollstonecraft Shelley").Click();
        var refused = ui.GetByRole(AccessibilityRole.Dialog, $"About {Frankenstein}");
        Expect(refused.GetByText("The server sent a web page instead of the book.")).ToBeVisible();
        Expect(refused.GetByRole(AccessibilityRole.Button, $"Try again to get {Frankenstein}")).ToBeVisible();
    }

    [Fact]
    public void Standard_Ebooks_shows_its_newest_books_and_a_members_address_searches_everything_until_signing_out()
    {
        var server = new StandardEbooksServer();
        var keychain = new HeadlessSecretStore();
        var kept = (AppState.PatronService, Path.GetFullPath(_scratch.Library));
        static Locator Address(AppSession ui) => ui.GetByRole(AccessibilityRole.TextField, "Patrons Circle email address");
        using (var ui = _scratch.Launch(http: server.Http(), secrets: keychain))
        {
            Place(ui, "Standard Ebooks").Click();
            Expect(ui.GetByText("The newest books")).ToBeVisible();
            Expect(Books(ui)).ToHaveLabels("When We Were Very Young", "The Italian", "An Enquiry Concerning the Principles of Morals");
            // Nothing to search with until signed in.
            Expect(ui.GetByRole(AccessibilityRole.TextField, "Search Standard Ebooks")).ToHaveCount(0);

            ui.GetByRole(AccessibilityRole.Button, "Sign In…").Click();
            Expect(Address(ui)).ToBeFocused();
            Address(ui).Fill("not an address");
            Address(ui).Press(Key.Enter);
            const string NotAnAddress = "Give the email address you joined the Patrons Circle with.";
            Expect(ui.GetByText(NotAnAddress)).ToBeVisible();
            // Read out as it comes, where the user is typing.
            Assert.Contains(ui.View.Announcements, a => a.Message == NotAnAddress && a.Priority == AnnouncementPriority.Assertive);

            Address(ui).Fill("stranger@example.com");
            Address(ui).Press(Key.Enter);
            const string Refused = "Standard Ebooks didn't take “stranger@example.com” as a Patrons Circle member's address.";
            Expect(ui.GetByText(Refused)).ToBeVisible();
            // Escape puts the box and the refusal away.
            ui.Press(Key.Escape);
            Expect(ui.GetByText(Refused)).ToBeHidden();
            Expect(Address(ui)).ToBeHidden();

            ui.GetByRole(AccessibilityRole.Button, "Sign In…").Click();
            Address(ui).Fill("member@example.com");
            ui.GetByRole(AccessibilityRole.Button, "Sign In").Click();
            Expect(ui.GetByText("Signed in to the Patrons Circle as member@example.com: everything Standard Ebooks has can be searched.")).ToBeVisible();
            Expect(Books(ui)).ToHaveLabels("Emma", "Persuasion", "The Italian", "Middlemarch");
            ui.WaitUntil(() => keychain.Items.ContainsKey(kept));
            Assert.Equal("member@example.com", keychain.Items[kept]);

            var search = ui.GetByRole(AccessibilityRole.TextField, "Search Standard Ebooks");
            search.Fill("emma");
            search.Press(Key.Enter);
            Expect(Books(ui)).ToHaveLabels("Emma");
        }

        // Signed in next time, from the keychain; signing out forgets the address.
        using (var ui = _scratch.Launch(http: server.Http(), secrets: keychain))
        {
            Place(ui, "Standard Ebooks").Click();
            Expect(ui.GetByRole(AccessibilityRole.TextField, "Search Standard Ebooks")).ToBeVisible();
            ui.GetByRole(AccessibilityRole.Button, "Sign Out").Click();
            Expect(ui.GetByRole(AccessibilityRole.Button, "Sign In…")).ToBeVisible();
            Expect(ui.GetByRole(AccessibilityRole.TextField, "Search Standard Ebooks")).ToHaveCount(0);
            Expect(Books(ui).First).ToHaveLabel("When We Were Very Young");
            ui.WaitUntil(() => !keychain.Items.ContainsKey(kept));
        }
    }
}
