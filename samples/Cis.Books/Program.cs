using Cis.Books;
using Cis.Books.Online;
using Cis.Desktop;

// See CommandLine for what the app is started with. A run Windows started to open a book from Explorer has the system's
// arguments, not the app's, so it reads none (the book itself comes to FilesOpened).
var line = CommandLine.Parse(DesktopApp.AppArguments(args), Environment.CurrentDirectory, BooksApp.DefaultFolder);
var app = new BooksApp(line.Library, line.Books, line.Offline ? new Offline() : null);
// The window opens where it was last; a run on another library than the user's keeps that beside it.
if (line.Library != BooksApp.DefaultFolder) app.WindowPlacements.File = Path.Combine(line.Library, "window-placements.json");
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window. One run per
// library: started again on it (from a shell, open -n), the run hands its books to the one running.
DesktopApp.Run(app, new DesktopOptions { AllowAutomation = true, SingleInstance = line.InstanceId });
