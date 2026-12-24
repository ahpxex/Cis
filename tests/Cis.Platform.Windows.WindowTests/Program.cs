using Cis.Platform.Windows;
using Cis.Platform.Windows.WindowTests;
using Cis.Platform.WindowTests;

// Exit codes: 0 every check made passed (a line starting "NOT CHECKED:" names each that could not be made here); 1 a
// check failed; 2 the backend threw; 3 stalled (a hang); 4 the window stayed hidden, so nothing could be checked.
// The main thread is a multithreaded COM apartment (Main has no [STAThread]), as an app's is by default: Run makes it a
// single-threaded one, and runs the UI on it.
// Run as a UI Automation client of another process's window (the accessibility step starts it so), or to write a
// window's tree as UI Automation shows it: see UiaChild.
if (UiaChild.Run(args) is { } client) return client;
// Run as a run of the app a jump list's entry started, handing its command to the run that wrote it (the taskbar step
// starts it so): 0 once one took it, 5 if none did.
if (args is ["--hand-over-tile-command", var tileCommand])
{
    return WinPlatform.HandOverToRunningApp($"tests {WinSystemRun.TileCommandSwitch} \"{tileCommand}\"", Environment.ProcessPath!) ? 0 : 5;
}
// What needs no window, seen by someone or not: sound, speech, videos written, what plays.
if (args is [Sound.Argument]) return WindowlessRun.Run(WinPlatform.Run, Sound.Script);
// A service's window station (a process started over SSH) shows its windows to no one: nothing can be checked.
if (!Native.IsWindowStationVisible())
{
    Console.Error.WriteLine($"window tests: no one sees this process's windows: it has {Native.DescribeProcess()} (a service's, as over SSH); run it in a desktop session");
    return 4;
}
// The web pages' run is one of its own: the engine's processes would be in the way of the script's timing.
if (args is ["--web"])
{
    var web = new WebPages();
    web.Run();
    return web.Report();
}
// The script runs once with each renderer a window has: Direct3D 11 (the swap chain; WARP where there is no GPU, as on
// CI), then the CPU renderer's GDI copies, which CIS_RENDERER=software asks for.
var result = 0;
var renderer = Environment.GetEnvironmentVariable("CIS_RENDERER");
foreach (var software in (ReadOnlySpan<bool>)[false, true])
{
    Environment.SetEnvironmentVariable("CIS_RENDERER", software ? "software" : "d3d11");
    var script = new WindowScript(Environment.CurrentManagedThreadId, software);
    using (new Timer(_ => script.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
    {
        try
        {
            WinPlatform.Run(script);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"The backend failed with {script.Renderer} at the step \"{script.CurrentStep}\": {ex}");
            return 2;
        }
    }
    script.CheckAfterRun();
    result = Math.Max(result, script.Report());
}
Environment.SetEnvironmentVariable("CIS_RENDERER", renderer);
// Then the platform again, as many times: these runs have their own watchdog.
var later = new LaterRuns();
later.RunAll();
return Math.Max(result, later.Report());
