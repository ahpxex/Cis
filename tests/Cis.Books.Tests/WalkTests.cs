using Cis.Books.Online;
using Cis.UI.Testing;

namespace Cis.Books.Tests;

/// <summary>The app's walk script, run on its walk book and offline as an agent runs it against a real window.</summary>
public sealed class WalkTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-walk-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void The_walk_script_reads_the_walk_book_through_the_automation_server_offline()
    {
        var library = Path.Combine(_folder.FullName, "library");
        var output = Directory.CreateDirectory(Path.Combine(_folder.FullName, "shots")).FullName;
        using var ui = new BooksHarness(library, [Path.Combine(AppContext.BaseDirectory, "walk.epub")], http: new Offline());

        var replies = AutomationWalk.Run(ui.Platform, ui.App, Path.Combine(AppContext.BaseDirectory, "walk.cis-automate"),
            new Dictionary<string, string> { ["OUT"] = output });

        Assert.Equal("close", replies[^1].Step.Words[0]);
        ui.Platform.RunInRealTime(() => ui.View.IsClosed);
        Assert.Equal(6, Directory.GetFiles(output, "*.png").Length);
    }
}
