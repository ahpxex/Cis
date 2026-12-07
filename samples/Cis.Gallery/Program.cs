using Cis.Desktop;
using Cis.Gallery;

// --smoke: open the window, render a fixed number of frames (resizing it along the way), then exit with 0, or with
// non-zero on any failure or if it does not finish in time. Used by CI and local acceptance runs.
var smoke = args.Contains("--smoke");
var app = new GalleryApp(smoke ? new SmokeTest() : null);
using var watchdog = smoke ? new Timer(_ => app.Smoke!.TimedOut(), null, SmokeTest.Timeout, Timeout.InfiniteTimeSpan) : null;
DesktopApp.Run(app);
return app.Smoke?.ExitCode ?? 0;
