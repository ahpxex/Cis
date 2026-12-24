using Cis.Platform.MacOS;
using Cis.Platform.MacOS.WindowTests;
using Cis.Platform.WindowTests;

// Exit codes: 0 every check made passed (a line starting "NOT CHECKED:" names each that could not be made here); 1 a
// check failed; 2 the backend threw; 3 stalled (a hang); 4 the window stayed hidden (the screen is locked or asleep), so
// nothing could be checked.
// Run again by the global shortcuts step, to be another app holding a hot key.
if (args is [WindowScript.HoldHotKeyArgument, var code, var modifiers])
    return WindowScript.HoldHotKey(uint.Parse(code, System.Globalization.CultureInfo.InvariantCulture), uint.Parse(modifiers, System.Globalization.CultureInfo.InvariantCulture));

// What needs the main thread but no window: sound, speech, videos written, what plays.
if (args is [Sound.Argument]) return WindowlessRun.Run(MacPlatform.Run, Sound.Script);

// The web pages' run, which needs no window on screen, is one of its own.
if (args is ["--web"])
{
    var web = new WebPages();
    web.Run();
    return web.Report();
}

var script = new WindowScript();
using (new Timer(_ => script.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
{
    try
    {
        MacPlatform.Run(script);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"The backend failed: {ex}");
        return 2;
    }
}
var result = script.Report();
// Then the platform again, as many times: these runs have their own watchdog.
var later = new LaterRuns();
later.RunAll();
return Math.Max(result, later.Report());
