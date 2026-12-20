using Cis.Platform.Linux;
using Cis.Platform.Linux.WindowTests;

// Exit codes: 0 every check made passed (a line starting "NOT CHECKED:" names each that could not be made here); 1 a
// check failed; 2 the backend threw; 3 stalled (a hang); 4 no compositor with virtual input devices to run in.
// Run it in a wlroots compositor (sway) that floats the window, with WAYLAND_DISPLAY (and SWAYSOCK) set:
// Cis.Platform.Linux.Tests starts a headless sway for it.
using var devices = InputDevices.Create(out var missing);
if (devices is null)
{
    Console.Error.WriteLine($"window tests: nothing can be checked: {missing}");
    return 4;
}
var script = new WindowScript(devices);
using (new Timer(_ => script.CheckProgress(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
{
    try
    {
        LinuxPlatform.Run(script);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"The backend failed at the step \"{script.CurrentStep}\": {ex}");
        return 2;
    }
}
return script.Report();
