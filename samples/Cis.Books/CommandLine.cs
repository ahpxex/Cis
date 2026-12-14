namespace Cis.Books;

/// <summary>
/// What the app is started with: <c>Cis.Books [--library &lt;folder&gt;] [--offline] [book.epub ...]</c>. The library is
/// the user's own unless another folder is given; the books named are added, one alone opened to read, as when the user
/// opens it with the app; with <c>--offline</c> nothing is fetched (the book sources answer as with no connection).
/// Automated runs use a scratch library and <c>--offline</c>, so they touch neither the user's books nor the sources.
/// </summary>
/// <param name="Library">The library's folder, a full path.</param>
/// <param name="Books">The books (or folders of them) to add, full paths.</param>
internal sealed record CommandLine(string Library, IReadOnlyList<string> Books, bool Offline)
{
    /// <summary>
    /// Reads <paramref name="arguments"/>, relative paths among them from <paramref name="workingDirectory"/>: this run's
    /// own, or another's that handed itself over (<see cref="Cis.Platform.SecondInstance"/>). What isn't a path is left
    /// out: it can't name a book.
    /// </summary>
    public static CommandLine Parse(IReadOnlyList<string> arguments, string workingDirectory, string defaultLibrary)
    {
        var library = defaultLibrary;
        var books = new List<string>();
        var offline = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--library" && i + 1 < arguments.Count) library = FullPath(arguments[++i]) ?? library;
            else if (arguments[i] == "--offline") offline = true;
            else if (FullPath(arguments[i]) is { } book) books.Add(book);
        }
        return new CommandLine(library, books, offline);

        string? FullPath(string path) =>
            path.Length == 0 || path.Contains('\0') ? null : Path.GetFullPath(path, workingDirectory);
    }

    /// <summary>
    /// The id the app runs as a single instance under (<see cref="Cis.Desktop.DesktopOptions.SingleInstance"/>): the
    /// app's and its library's, so that a run on another library (a test's scratch one) runs beside the user's.
    /// </summary>
    public string InstanceId => "io.github.ahpxex.cis.books:" + Library;
}
