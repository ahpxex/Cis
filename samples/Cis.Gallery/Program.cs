using System.Diagnostics;
using Cis.Desktop;
using Cis.Gallery;

// --smoke: open the window, render a fixed number of frames (showing every page, then scrolling the long list, and
// resizing the window along the way), then exit with 0, or with non-zero on any failure or if it stops making progress.
// Used by CI and local runs.
// --soak [cycles]: go through everything the gallery changes, cycle after cycle (20 unless given), then exit with 0 if
// memory stayed bounded (see SoakTest). With CIS_REQUIRE_METAL=1 either run also fails if the window didn't render
// with Metal.
var requireMetal = Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") == "1";
GalleryRun? run = null;
if (args.Contains("--smoke"))
{
    run = new SmokeTest(requireMetal) { ProcessStart = Process.GetCurrentProcess().StartTime };
}
else if (Array.IndexOf(args, "--soak") is var soak and >= 0)
{
    var cycles = SoakTest.DefaultCycles;
    if (soak + 1 < args.Length && (!int.TryParse(args[soak + 1], out cycles) || cycles < SoakTest.MinCycles))
    {
        Console.Error.WriteLine($"--soak takes a number of cycles, at least {SoakTest.MinCycles}: {args[soak + 1]}");
        return 64;
    }
    run = new SoakTest(cycles, requireMetal) { ProcessStart = Process.GetCurrentProcess().StartTime };
}
var app = new GalleryApp(run);
using var watchdog = run is null ? null : new Timer(_ => run.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window, and a build
// that isn't published opens DevTools with Option-Command-I. Not in a smoke run or a soak, which measure the app: a
// DevTools left open from an earlier run would attach to them.
DesktopApp.Run(app, new DesktopOptions { AllowAutomation = true, AllowDeveloperTools = run is null });
return run?.ExitCode ?? 0;
