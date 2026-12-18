using Cis.Platform.Windows;
using Cis.Platform.Windows.WindowTests;

// Exit codes: 0 every check made passed (a line starting "NOT CHECKED:" names each that could not be made here); 1 a
// check failed; 2 the backend threw; 3 stalled (a hang); 4 the window stayed hidden, so nothing could be checked.
// The main thread is a multithreaded COM apartment (Main has no [STAThread]), as an app's is by default: Run makes it a
// single-threaded one for the run, and runs the UI on it.
// A service's window station (a process started over SSH) shows its windows to no one: nothing can be checked.
if (!Native.IsWindowStationVisible())
{
    Console.Error.WriteLine($"window tests: no one sees this process's windows: it has {Native.DescribeProcess()} (a service's, as over SSH); run it in a desktop session");
    return 4;
}
var apartment = Thread.CurrentThread.GetApartmentState();
var script = new WindowScript(Environment.CurrentManagedThreadId);
using (new Timer(_ => script.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
{
    try
    {
        WinPlatform.Run(script);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"The backend failed: {ex}");
        return 2;
    }
}
script.CheckAfterRun(apartment);
var result = script.Report();
// Then the platform again, as many times: these runs have their own watchdog.
var later = new LaterRuns();
later.RunAll();
return Math.Max(result, later.Report());
