using Cis.Books;
using Cis.Books.Online;
using Cis.Desktop;

// Cis.Books [--library <folder>] [--offline] [book.epub ...]: opens the library (the user's own, unless another folder
// is given) and adds the books named; one book alone is opened to read, as when the user opens it with the app. With
// --offline, nothing is fetched: the book sources answer as with no connection. Automated runs use a scratch library
// and --offline, so they touch neither the user's books nor the sources.
var folder = BooksApp.DefaultFolder;
var imports = new List<string>();
HttpMessageHandler? http = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--library" && i + 1 < args.Length) folder = Path.GetFullPath(args[++i]);
    else if (args[i] == "--offline") http = new Offline();
    else imports.Add(Path.GetFullPath(args[i]));
}
var app = new BooksApp(folder, imports, http);
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(app, new DesktopOptions { AllowAutomation = true });
// The window closed and the loop ended; what the library still has queued is written before the process exits.
app.State?.Finish().GetAwaiter().GetResult();
