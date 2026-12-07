using Cis.Platform.MacOS;
using Cis.Platform.MacOS.WindowTests;

// Exit codes: 0 every check passed; 1 a check failed; 2 the backend threw; 3 timed out (a hang).
var script = new WindowScript();
using var watchdog = new Timer(_ => script.TimedOut(), null, WindowScript.Timeout, Timeout.InfiniteTimeSpan);
try
{
    MacPlatform.Run(script);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"The backend failed: {ex}");
    return 2;
}
return script.Report();
