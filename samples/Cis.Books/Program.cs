using Cis.Books;
using Cis.Desktop;

// Cis.Books [--library <folder>] [book.epub ...]: opens the library (the user's own, unless another folder is given)
// and adds the books named; one book alone is opened to read, as when the user opens it with the app.
var folder = BooksApp.DefaultFolder;
var imports = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--library" && i + 1 < args.Length) folder = args[++i];
    else imports.Add(Path.GetFullPath(args[i]));
}
var app = new BooksApp(folder, imports);
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(app, new DesktopOptions { AllowAutomation = true });
// The window closed and the loop ended; what the library still has queued is written before the process exits.
app.State?.Finish().GetAwaiter().GetResult();
