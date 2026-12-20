using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The app opened at login on Linux: outside a sandbox, an autostart entry of the user's
/// (<c>$XDG_CONFIG_HOME/autostart/APPID.desktop</c>, the Desktop Application Autostart Specification), which GNOME,
/// KDE, Xfce and systemd's xdg-autostart-generator all run; in a sandbox, the desktop portal's Background
/// (<c>RequestBackground</c> with <c>autostart</c>), which writes such an entry outside it once the user allows it.
/// </summary>
/// <remarks>
/// <para>
/// The entry is on only while it runs this app's executable, where it is now (an entry left by a copy elsewhere opens
/// another, and this app's is off), and isn't turned off: an entry the user turned off (<c>Hidden=true</c>, or
/// GNOME's <c>X-GNOME-Autostart-enabled=false</c>, as GNOME Tweaks and KDE's settings write it) needs approval, the
/// user having the last word, so asking again leaves it so. Disabling deletes the entry; it is written whole or not at
/// all (beside it, then moved over it).
/// </para>
/// <para>
/// Only an app with an executable of its own is one: run by the <c>dotnet</c> host, a login would open the host, so
/// there is none (<see cref="Create"/> is null), as on macOS and Windows.
/// </para>
/// <para>
/// In a sandbox the portal says nothing of the entry later, so the app keeps the answer it last had (in its own
/// configuration, which the sandbox keeps): enabling asks the user and needs approval until they answered; disabling
/// asks the portal to stop opening it.
/// </para>
/// </remarks>
internal sealed class LinuxLaunchAtLogin : ILaunchAtLogin
{
    private readonly DesktopHost _host;
    private readonly string _executable;
    private readonly string _autostartFolder;
    private readonly string _id;
    private readonly string _name;
    private readonly DesktopOpener? _opener;

    /// <param name="host">The platform's.</param>
    /// <param name="executable">The app's executable's full path.</param>
    /// <param name="autostartFolder">The user's autostart folder (the tests give one of their own).</param>
    /// <param name="id">The entry's name: the app id (<see cref="LinuxApp.Id"/>).</param>
    /// <param name="name">The app's name, as the desktop's settings list it.</param>
    /// <param name="opener">Opens the folder for <see cref="OpenSettings"/> where the desktop has no settings for it; null for none.</param>
    public LinuxLaunchAtLogin(DesktopHost host, string executable, string autostartFolder, string id, string name, DesktopOpener? opener)
    {
        _host = host;
        _executable = executable;
        _autostartFolder = autostartFolder;
        _id = id;
        _name = name;
        _opener = opener;
    }

    /// <summary>The app's, for its executable in the user's autostart folder; null when the <c>dotnet</c> host runs it (see the remarks).</summary>
    public static LinuxLaunchAtLogin? Create(DesktopHost host, DesktopOpener? opener)
    {
        if (LinuxSystemRun.ThisExecutable() is not { } path) return null;
        return new LinuxLaunchAtLogin(host, path, Path.Join(XdgDirectories.Current.ConfigHome, "autostart"), LinuxApp.Id, LinuxPlatform.Identity.Name, opener);
    }

    /// <summary>The entry's file.</summary>
    internal string EntryPath => Path.Join(_autostartFolder, _id + ".desktop");

    /// <summary>Where a sandboxed app keeps the portal's last answer.</summary>
    private string AnswerPath => Path.Join(Path.GetDirectoryName(_autostartFolder)!, "cis", _id + ".autostart");

    public LaunchAtLoginStatus Status
    {
        get
        {
            _host.Dispatcher.VerifyAccess();
            return _host.IsSandboxed ? RememberedStatus() : ReadEntry();
        }
    }

    public LaunchAtLoginStatus Enable()
    {
        _host.Dispatcher.VerifyAccess();
        if (_host.IsSandboxed) return AskPortal(autostart: true);
        var status = ReadEntry();
        if (status != LaunchAtLoginStatus.Off) return status;
        string entry;
        try
        {
            entry = Entry();
        }
        catch (ArgumentException e)
        {
            throw new InvalidOperationException($"The app's executable ({_executable}) can't be run by an autostart entry: {e.Message}", e);
        }
        Write(EntryPath, entry);
        return LaunchAtLoginStatus.On;
    }

    public LaunchAtLoginStatus Disable()
    {
        _host.Dispatcher.VerifyAccess();
        if (_host.IsSandboxed) return AskPortal(autostart: false);
        // Another copy's entry of the same name is that copy's to keep.
        if (IsOurs(EntryPath))
        {
            try
            {
                File.Delete(EntryPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"The app's autostart entry ({EntryPath}) can't be deleted: {e.Message}", e);
            }
        }
        return LaunchAtLoginStatus.Off;
    }

    /// <summary>
    /// KDE's Autostart settings (<c>systemsettings kcm_autostart</c>) or GNOME Tweaks' Startup Applications where the
    /// desktop has them; otherwise the autostart folder itself, in the file manager.
    /// </summary>
    public void OpenSettings()
    {
        _host.Dispatcher.VerifyAccess();
        if (LinuxDesktop.IsKde && Run("systemsettings", "kcm_autostart")) return;
        if (LinuxDesktop.IsGnome && Run("gnome-tweaks", null)) return;
        Directory.CreateDirectory(_autostartFolder);
        _ = _opener?.OpenFile(_autostartFolder);
    }

    /// <summary>The entry's status (see the remarks).</summary>
    private LaunchAtLoginStatus ReadEntry()
    {
        var entry = LinuxDesktopEntry.ReadFile(EntryPath);
        if (!RunsThis(entry)) return LaunchAtLoginStatus.Off;
        var off = entry.TryGetValue("Hidden", out var hidden) && hidden == "true"
            || entry.TryGetValue("X-GNOME-Autostart-enabled", out var enabled) && enabled == "false";
        return off ? LaunchAtLoginStatus.NeedsApproval : LaunchAtLoginStatus.On;
    }

    private bool IsOurs(string path) => RunsThis(LinuxDesktopEntry.ReadFile(path));

    private bool RunsThis(Dictionary<string, string> entry) =>
        entry.TryGetValue("Exec", out var exec) && LinuxDesktopEntry.ProgramOf(exec) == _executable;

    /// <summary>The entry this writes, its values escaped as <see cref="LinuxDesktopEntry"/> writes the app's own.</summary>
    /// <exception cref="ArgumentException">The executable's path holds a control character, which no command can.</exception>
    internal string Entry() => new StringBuilder()
        .Append("[Desktop Entry]\n")
        .Append("Type=Application\n")
        .Append("Name=").Append(LinuxDesktopEntry.EscapeString(_name)).Append('\n')
        .Append("Exec=").Append(LinuxDesktopEntry.EscapeString(LinuxDesktopEntry.QuoteArgument(_executable))).Append('\n')
        .Append("X-GNOME-Autostart-enabled=true\n")
        .ToString();

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> whole: beside it, then moved over it.</summary>
    private static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".cis-new";
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The app's autostart entry ({path}) can't be written: {e.Message}", e);
        }
    }

    private LaunchAtLoginStatus RememberedStatus()
    {
        try
        {
            return File.Exists(AnswerPath) ? File.ReadAllText(AnswerPath).Trim() switch
            {
                "on" => LaunchAtLoginStatus.On,
                "asked" or "denied" => LaunchAtLoginStatus.NeedsApproval,
                _ => LaunchAtLoginStatus.Off,
            } : LaunchAtLoginStatus.Off;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return LaunchAtLoginStatus.Off;
        }
    }

    private void Remember(string answer)
    {
        try
        {
            Write(AnswerPath, answer + "\n");
        }
        catch (InvalidOperationException e)
        {
            _host.Log("The answer about opening at login can't be kept", e);
        }
    }

    /// <summary>Asks the Background portal (see the remarks): needs approval until the user answered.</summary>
    private LaunchAtLoginStatus AskPortal(bool autostart)
    {
        if (_host.Bus is not { } bus || _host.ServicesAsync() is not { IsCompletedSuccessfully: true, Result.Background: not null })
            throw new InvalidOperationException("The desktop portal has no Background interface, which a sandboxed app is opened at login through.");
        Remember(autostart ? "asked" : "off");
        _host.Dispatcher.Observe(RequestBackgroundAsync(bus, autostart));
        return autostart ? LaunchAtLoginStatus.NeedsApproval : LaunchAtLoginStatus.Off;
    }

    private async Task RequestBackgroundAsync(DBusConnection bus, bool autostart)
    {
        try
        {
            var parent = await _host.ActiveParentWindow().ConfigureAwait(true);
            using var request = await PortalRequest.StartAsync(bus, PortalInterfaces.Background, "RequestBackground", "sa{sv}", writer => writer.WriteString(parent),
            [
                KeyValuePair.Create("reason", DBusValue.String($"Open {_name} at login")),
                KeyValuePair.Create("autostart", DBusValue.Boolean(autostart)),
                KeyValuePair.Create("commandline", DBusValue.StringArray(_executable)),
                KeyValuePair.Create("dbus-activatable", DBusValue.Boolean(false)),
            ]).ConfigureAwait(true);
            var response = await request.Response.ConfigureAwait(true);
            if (!autostart) return;
            var allowed = response.Code == PortalResponseCode.Success && response.TryGet("autostart", "b", out var granted) && granted.AsBoolean();
            Remember(allowed ? "on" : "denied");
        }
        catch (DBusException e)
        {
            _host.Log("The desktop portal can't open the app at login", e);
        }
    }

    private bool Run(string program, string? argument)
    {
        if (!LinuxPrograms.IsInstalled(program)) return false;
        var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
        if (argument is not null) start.ArgumentList.Add(argument);
        try
        {
            using var process = System.Diagnostics.Process.Start(start);
            return process is not null;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            _host.Log($"{program} can't be run", e);
            return false;
        }
    }
}
