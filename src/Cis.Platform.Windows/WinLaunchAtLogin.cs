using Cis.Threading;
using Microsoft.Win32;

namespace Cis.Platform.Windows;

/// <summary>
/// The app opened at login (<see cref="ILaunchAtLogin"/>) as Windows opens programs then: a value of the user's
/// <c>Run</c> key, named for the app, its command the app's executable. Task Manager's Startup apps (and Settings'
/// Apps &gt; Startup) list it, where the user turns it off, which Windows keeps beside it (<c>StartupApproved</c>).
/// </summary>
/// <remarks>
/// <para>
/// It is on only while the value runs this app's executable, where it is now: a copy elsewhere (the app moved, an
/// older install) left one that opens another, and this app's is off. Turned off by the user, it needs approval: the
/// app asked, and the user has the last word, so asking again doesn't turn it back on, and <see cref="OpenSettings"/>
/// takes the user there.
/// </para>
/// <para>
/// Only an app with an executable of its own is one: run by the <c>dotnet</c> host, a login would open the host, not the
/// app, so there is none (<see cref="Create"/> is null), as on macOS outside an app bundle.
/// </para>
/// </remarks>
internal sealed class WinLaunchAtLogin : ILaunchAtLogin
{
    /// <summary>The user's programs opened at login.</summary>
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Which of them the user turned off in Task Manager or Settings: a value of the same name, odd in its first byte when off.</summary>
    internal const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly Dispatcher? _dispatcher;
    private readonly string _name;
    private readonly string _command;
    private readonly string _runKey;
    private readonly string _approvedKey;

    /// <param name="dispatcher">The UI thread's, whose thread each call must be on; null for none (the tests).</param>
    /// <param name="name">The value's name: the app's, as Task Manager lists it.</param>
    /// <param name="command">The command Windows runs: the executable's path, quoted.</param>
    /// <param name="runKey">The key of the programs opened at login, under the user's: the tests give one of their own.</param>
    /// <param name="approvedKey">The key of those the user turned off, under the user's.</param>
    internal WinLaunchAtLogin(Dispatcher? dispatcher, string name, string command, string runKey = RunKey, string approvedKey = ApprovedKey)
    {
        _dispatcher = dispatcher;
        _name = name;
        _command = command;
        _runKey = runKey;
        _approvedKey = approvedKey;
    }

    /// <summary>The app's, named for it and running its executable; null when the <c>dotnet</c> host runs it (see the remarks).</summary>
    public static WinLaunchAtLogin? Create(WinPlatform platform)
    {
        var path = Environment.ProcessPath;
        if (path is null || string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase)) return null;
        return new WinLaunchAtLogin(platform.Dispatcher, WinPlatform.Identity.Name, Command(path));
    }

    /// <summary>The command that runs <paramref name="executable"/>: its path quoted, as Windows splits an unquoted one at its spaces.</summary>
    internal static string Command(string executable) => $"\"{executable}\"";

    public LaunchAtLoginStatus Status
    {
        get
        {
            _dispatcher?.VerifyAccess();
            using var run = Registry.CurrentUser.OpenSubKey(_runKey);
            if (run?.GetValue(_name) is not string command || !string.Equals(command.Trim(), _command, StringComparison.OrdinalIgnoreCase)) return LaunchAtLoginStatus.Off;
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
            return approved?.GetValue(_name) is byte[] { Length: > 0 } state && (state[0] & 1) != 0 ? LaunchAtLoginStatus.NeedsApproval : LaunchAtLoginStatus.On;
        }
    }

    public LaunchAtLoginStatus Enable()
    {
        _dispatcher?.VerifyAccess();
        Change("open the app at login", () =>
        {
            using var run = Registry.CurrentUser.CreateSubKey(_runKey, writable: true);
            run.SetValue(_name, _command, RegistryValueKind.String);
        });
        return Status;
    }

    public LaunchAtLoginStatus Disable()
    {
        _dispatcher?.VerifyAccess();
        Change("stop opening the app at login", () =>
        {
            using var run = Registry.CurrentUser.OpenSubKey(_runKey, writable: true);
            run?.DeleteValue(_name, throwOnMissingValue: false);
        });
        return Status;
    }

    private static void Change(string what, Action change)
    {
        try
        {
            change();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            throw new InvalidOperationException($"Windows didn't {what}: {ex.Message}", ex);
        }
    }

    /// <summary>Settings' Apps &gt; Startup, where the user turns the apps opened at login on and off.</summary>
    public void OpenSettings()
    {
        _dispatcher?.VerifyAccess();
        _ = WinShell.OpenUrl(new Uri("ms-settings:startupapps"));
    }
}
