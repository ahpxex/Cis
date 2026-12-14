using Cis.Books;
using Cis.Books.Online;
using Cis.Desktop;

// See CommandLine for what the app is started with.
var line = CommandLine.Parse(args, Environment.CurrentDirectory, BooksApp.DefaultFolder);
var app = new BooksApp(line.Library, line.Books, line.Offline ? new Offline() : null);
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window. One run per
// library: started again on it (from a shell, open -n), the run hands its books to the one running.
DesktopApp.Run(app, new DesktopOptions { AllowAutomation = true, SingleInstance = line.InstanceId });
