using Cis.Books.Tests.Online;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;

namespace Cis.Books.Tests.EndToEnd;

/// <summary>
/// A folder for one end-to-end test: the library the app keeps there, and the books the test makes to give it. The app
/// is launched over it as many times as the test likes (each run finds what the one before kept), and the folder goes
/// with the test.
/// </summary>
internal sealed class ScratchLibrary : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-e2e-");

    /// <summary>Where the app keeps its library.</summary>
    public string Library => Path.Combine(_folder.FullName, "Library");

    /// <summary>Where the test's own files go: books to add, folders of them.</summary>
    public string Files => _folder.FullName;

    /// <summary>
    /// Writes an EPUB book titled <paramref name="title"/> by <paramref name="author"/> into <paramref name="folder"/>
    /// (the test's files if not given), with <paramref name="chapters"/> chapters if no <paramref name="build"/> says otherwise.
    /// </summary>
    public string Book(string title, string author = "Ada Author", int chapters = 1, string? folder = null, Action<EpubBuilder>? build = null)
    {
        var builder = new EpubBuilder { Title = title, Identifier = $"urn:test:{title}" };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        if (build is null)
        {
            for (var i = 1; i <= chapters; i++) builder.Chapter($"Chapter {i}", $"<h1>Chapter {i}</h1><p>{title}, chapter {i}.</p>");
        }
        else
        {
            build(builder);
        }
        var into = folder ?? Files;
        Directory.CreateDirectory(into);
        return builder.BuildFile(into, $"{title}.epub");
    }

    /// <summary>The app's walk book (four seasons, a link, enough text to turn pages), copied in.</summary>
    public string WalkBook()
    {
        var path = Path.Combine(Files, "walk.epub");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "walk.epub"), path, overwrite: true);
        return path;
    }

    /// <summary>
    /// Launches the app over the library, in the repository's test fonts, on 9 December 2026 at noon, its every frame
    /// checked. The network is <paramref name="http"/>: by default nothing answers, so a test never reaches out.
    /// </summary>
    /// <param name="open">Files the app is opened with, as the Finder opens it with them.</param>
    public AppSession Launch(HttpMessageHandler? http = null, Size? size = null, ColorScheme colorScheme = ColorScheme.Light,
        IReadOnlyList<string>? open = null, HeadlessSecretStore? secrets = null) =>
        AppSession.Launch(new BooksApp(Library, [], http ?? Offline()), new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions
            {
                StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
                ColorScheme = colorScheme,
                Secrets = secrets ?? new(),
            }),
            Size = size,
            OpenFiles = open,
            // Frames a display's refresh apart, so what slides (the reader's pages) gets there.
            Pacing = FramePacing.RefreshInterval,
        });

    /// <summary>A network on which nothing answers.</summary>
    public static FakeHttp Offline() => new((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("No network in tests.")));

    public void Dispose() => _folder.Delete(recursive: true);
}
