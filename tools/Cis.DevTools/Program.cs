using Cis.Desktop;
using Cis.DevTools;

// cis-devtools --target <socket>: inspects the Cis app serving automation at <socket>, the path its CIS_AUTOMATION was
// set to (which the app must allow: DesktopOptions.AllowAutomation). For example, with Gallery:
//
//   CIS_AUTOMATION=/tmp/cis/gallery.sock dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll &
//   dotnet artifacts/bin/Cis.DevTools/release/Cis.DevTools.dll --target /tmp/cis/gallery.sock
//
// The app may start later, quit or be restarted (dotnet watch restarts it on changes hot reload can't apply): DevTools
// waits for it to serve again. DevTools allows automation itself, at its own CIS_AUTOMATION, which its walk script
// (walk.cis-automate) and agents drive; the target is never taken from CIS_AUTOMATION, so the two can't be mixed up.
//
// A development build of an app that allows automation opens DevTools itself, with the developer tools' shortcut
// (Option-Command-I on the Mac): DesktopApp.Run starts it with --target at the app's socket and --close-with-target,
// which closes DevTools when the app quits (not when it fails, nor when dotnet watch restarts it).

string? target = null;
var closeWithTarget = false;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--target" && i + 1 < args.Length)
    {
        target = args[++i];
    }
    else if (args[i] == "--close-with-target")
    {
        closeWithTarget = true;
    }
    else if (args[i] is "-h" or "--help")
    {
        Console.WriteLine("cis-devtools --target SOCKET [--close-with-target]   (see tools/Cis.DevTools/Program.cs)");
        return 0;
    }
    else
    {
        Console.Error.WriteLine($"cis-devtools: unknown argument '{args[i]}'. Usage: cis-devtools --target SOCKET [--close-with-target]");
        return 2;
    }
}
if (string.IsNullOrEmpty(target))
{
    Console.Error.WriteLine("cis-devtools: say which app to inspect: --target SOCKET, the path the app's CIS_AUTOMATION was set to.");
    return 2;
}
target = Path.GetFullPath(target);
if (Environment.GetEnvironmentVariable("CIS_AUTOMATION") is { Length: > 0 } own && Path.GetFullPath(own) == target)
{
    Console.Error.WriteLine("cis-devtools: --target is DevTools' own automation socket (CIS_AUTOMATION): it would inspect itself.");
    return 2;
}
DesktopApp.Run(new DevToolsApp(target, closeWithTarget), new DesktopOptions { AllowAutomation = true });
return 0;
