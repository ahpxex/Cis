using Cis.Desktop;
using Cis.Gallery;

// --smoke: open the window, render a fixed number of frames (scrolling the long list and resizing the window along the
// way), then exit with 0, or with non-zero on any failure or if it stops making progress. Used by CI and local runs.
// With CIS_REQUIRE_METAL=1 it also fails if the window didn't render with Metal.
var smoke = args.Contains("--smoke");
var app = new GalleryApp(smoke ? new SmokeTest(Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") == "1") : null);
using var watchdog = smoke ? new Timer(_ => app.Smoke!.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)) : null;
DesktopApp.Run(app);
return app.Smoke?.ExitCode ?? 0;
