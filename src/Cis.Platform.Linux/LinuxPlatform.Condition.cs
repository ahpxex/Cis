using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// How the computer and its user are doing (idle, saving power, the session about to end), the user's languages, the
/// app's folders, and having the app opened again.
/// </summary>
/// <remarks>
/// <para>
/// Saving power is the power-saver profile of power-profiles-daemon on the system bus (or TuneD in its place), which
/// GNOME's and KDE's power menus set; in a sandbox, the desktop portal's word on it. No service on Linux says how hot the
/// computer is for apps to go by.
/// </para>
/// <para>
/// The session's end is heard from two sides: logind says that the computer shuts down or restarts
/// (<c>PrepareForShutdown</c>), which the delay lock it is told of sleep by holds off for a moment; and the desktop
/// portal's session monitor says that the user logs out, where the desktop asks its apps first (GNOME). Told once for
/// both.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    private static readonly (string Name, string Path)[] s_powerProfiles =
    [
        ("org.freedesktop.UPower.PowerProfiles", "/org/freedesktop/UPower/PowerProfiles"),
        ("net.hadess.PowerProfiles", "/net/hadess/PowerProfiles"),
    ];

    /// <summary>The variables that name the locale of messages, the first set one deciding.</summary>
    private static readonly string[] s_messageLocales = ["LC_ALL", "LC_MESSAGES", "LANG"];

    private LinuxIdleTime? _idleTime;
    private bool _lowPowerMode;
    private bool _sessionEnding;

    /// <inheritdoc/>
    /// <remarks>Followed from the first reading on (<see cref="LinuxIdleTime"/>).</remarks>
    public TimeSpan? IdleTime
    {
        get
        {
            Dispatcher.VerifyAccess();
            if (_idleTime is null && !_stopping)
            {
                _idleTime = new LinuxIdleTime(TimeProvider.System, Log);
                if (_wayland is { IdleNotifier: not 0 } wayland) _idleTime.Watch(wayland.IdleNotifier, wayland.IdleNotifierVersion, wayland.Seats.Select(seat => seat.Proxy));
                else if (_sessionBus is { } bus) Dispatcher.Observe(_idleTime.WatchMutterAsync(bus));
            }
            return _idleTime?.Current;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Always unknown: the kernel's sensors say temperatures, not what an app should do about them.</remarks>
    public ThermalState ThermalState => ThermalState.Unknown;

    /// <inheritdoc/>
    public bool IsLowPowerMode => _lowPowerMode;

    /// <summary>Reads whether the power saver profile is on, and follows it: from the daemon on <paramref name="systemBus"/>.</summary>
    private async Task WatchPowerProfileAsync(DBusConnection systemBus)
    {
        foreach (var (name, path) in s_powerProfiles)
        {
            if (await FollowLowPowerAsync(systemBus, name, path, name, "ActiveProfile", static value => value.Type == DBusType.String && value.AsString() == "power-saver").ConfigureAwait(true)) return;
        }
    }

    /// <summary>The same from the desktop portal on <paramref name="sessionBus"/>, for a sandboxed app.</summary>
    private Task<bool> WatchPortalPowerProfileAsync(DBusConnection sessionBus) =>
        FollowLowPowerAsync(sessionBus, PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.PowerProfileMonitor, "power-saver-enabled",
            static value => value.Type == DBusType.Boolean && value.AsBoolean());

    /// <returns>Whether the service is there.</returns>
    private async Task<bool> FollowLowPowerAsync(DBusConnection bus, string service, string path, string @interface, string property, Func<DBusValue, bool> isOn)
    {
        IDisposable? match = null;
        try
        {
            var rule = new DBusMatchRule { Sender = service, Path = path, Interface = DBusConnection.PropertiesInterface, Member = "PropertiesChanged" };
            rule.Args[0] = @interface;
            match = await bus.AddMatchAsync(rule, signal =>
            {
                if (_stopping || !signal.HasSignature("sa{sv}as")) return;
                var reader = signal.GetReader();
                _ = reader.ReadString();
                var changed = reader.ReadValue("a{sv}");
                if (changed.TryGetValue(property, out var value)) SetLowPowerMode(isOn(value.WithoutVariants()));
            }).ConfigureAwait(true);
            var properties = await GetAllAsync(bus, service, path, @interface).ConfigureAwait(true);
            if (!properties.TryGetValue(property, out var now))
            {
                match.Dispose();
                return false;
            }
            if (KeepMatch(match)) SetLowPowerMode(isOn(now.WithoutVariants()));
            return true;
        }
        catch (DBusException e)
        {
            match?.Dispose();
            // xdg-desktop-portal answers InvalidArgs for an interface it doesn't have.
            if (!_stopping && !e.IsAbsence && e.ErrorName is not (DBusErrors.InvalidArgs or DBusErrors.UnknownInterface or DBusErrors.UnknownObject)) Log("The power profile can't be followed", e);
            return false;
        }
    }

    private void SetLowPowerMode(bool on)
    {
        if (_stopping || on == _lowPowerMode) return;
        _lowPowerMode = on;
        TellSystem(SystemEvent.LowPowerModeChanged);
    }

    /// <summary>The computer is about to shut down or restart, or that was called off (<c>PrepareForShutdown</c>).</summary>
    private void OnPrepareForShutdown(DBusMessage signal)
    {
        if (_stopping || !signal.HasSignature("b")) return;
        var reader = signal.GetReader();
        TellSessionEnding(reader.ReadBoolean());
        // As for sleep: the lock is let go once what the app posted on being told ran.
        if (_sessionEnding) _dispatcher!.Post(ReleaseSleepDelay);
        else if (_systemBus is { } bus) _dispatcher!.Observe(TakeSleepDelayAsync(bus));
    }

    private void TellSessionEnding(bool ending)
    {
        if (ending == _sessionEnding) return;
        _sessionEnding = ending;
        if (ending) TellSystem(SystemEvent.SessionEnding);
    }

    /// <summary>
    /// Follows the desktop's session with the portal's monitor (<c>org.freedesktop.portal.Inhibit.CreateMonitor</c>,
    /// whose version 3 tells of its end): asked whether the session may end, the app is told, and the portal answered
    /// once what the app posted then ran.
    /// </summary>
    private async Task WatchPortalSessionAsync(DBusConnection bus)
    {
        try
        {
            var changes = new DBusMatchRule { Sender = PortalRequest.PortalName, Path = PortalRequest.PortalPath, Interface = PortalInterfaces.Inhibit, Member = "StateChanged" };
            if (!KeepMatch(await bus.AddMatchAsync(changes, signal => OnPortalSessionChanged(bus, signal)).ConfigureAwait(true))) return;
            using var request = await PortalRequest.StartAsync(bus, PortalInterfaces.Inhibit, "CreateMonitor", "sa{sv}", static call => call.WriteString(""),
                [KeyValuePair.Create("session_handle_token", DBusValue.String(PortalRequest.NewToken()))]).ConfigureAwait(true);
            // Refused, there is nothing more to hear; the monitor ends with the connection.
            _ = await request.Response.ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (!_stopping && !e.IsAbsence) Log("The desktop's session can't be followed", e);
        }
    }

    private void OnPortalSessionChanged(DBusConnection bus, DBusMessage signal)
    {
        if (_stopping || !signal.HasSignature("oa{sv}")) return;
        var reader = signal.GetReader();
        var session = reader.ReadObjectPath();
        if (!reader.ReadValue("a{sv}").TryGetValue("session-state", out var value) || value.WithoutVariants() is not { Type: DBusType.UInt32 } state) return;
        // 1 running, 2 asked whether it may end, 3 ending.
        TellSessionEnding(state.AsUInt32() is 2 or 3);
        if (state.AsUInt32() != 2) return;
        _dispatcher!.Post(() => _dispatcher!.Observe(AnswerAsync()));

        async Task AnswerAsync()
        {
            var answer = DBusMessageWriter.MethodCall(PortalRequest.PortalName, PortalRequest.PortalPath, PortalInterfaces.Inhibit, "QueryEndResponse", "o");
            answer.WriteObjectPath(session);
            try
            {
                await bus.CallAsync(answer, static _ => 0).ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                if (!_stopping && !e.IsAbsence) Log("The desktop's question whether the session may end couldn't be answered", e);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The environment's, as gettext reads it: <c>LANGUAGE</c>'s list, then the locale of messages (<c>LC_ALL</c>,
    /// <c>LC_MESSAGES</c>, <c>LANG</c>). None in the C locale, which names no language.
    /// </remarks>
    public IReadOnlyList<string> PreferredLanguages => LanguagesOf(Environment.GetEnvironmentVariable);

    /// <summary>The languages <paramref name="variable"/>'s environment names, as language tags, the first first, each once.</summary>
    internal static IReadOnlyList<string> LanguagesOf(Func<string, string?> variable)
    {
        var locale = s_messageLocales.Select(variable).FirstOrDefault(value => !string.IsNullOrEmpty(value));
        // gettext ignores LANGUAGE in the C locale.
        if (TagOf(locale) is not { } own) return [];
        var tags = new List<string>();
        foreach (var name in (variable("LANGUAGE") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TagOf(name) is { } tag && !tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) tags.Add(tag);
        }
        if (!tags.Contains(own, StringComparer.OrdinalIgnoreCase)) tags.Add(own);
        return tags;
    }

    /// <summary>
    /// The language tag of a POSIX locale's name, <c>language[_territory][.codeset][@modifier]</c>: <c>zh_TW.UTF-8</c> is
    /// <c>zh-TW</c>, <c>sr_RS@latin</c> is <c>sr-Latn-RS</c>; null for the C locale, no name, and what isn't one.
    /// </summary>
    internal static string? TagOf(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return null;
        var modifier = "";
        if (locale.IndexOf('@', StringComparison.Ordinal) is >= 0 and var at) (locale, modifier) = (locale[..at], locale[(at + 1)..]);
        if (locale.IndexOf('.', StringComparison.Ordinal) is >= 0 and var dot) locale = locale[..dot];
        if (locale is "C" or "POSIX") return null;
        var parts = locale.Split('_', '-');
        foreach (var part in parts)
        {
            if (part.Length is < 2 or > 8 || !part.All(char.IsAsciiLetterOrDigit)) return null;
        }
        if (parts[0].Length > 3 || !parts[0].All(char.IsAsciiLetter)) return null;
        var script = modifier.ToLowerInvariant() switch
        {
            "latin" => "Latn",
            "cyrillic" => "Cyrl",
            "devanagari" => "Deva",
            _ => null,
        };
        var tag = parts[0].ToLowerInvariant();
        if (script is not null) tag += "-" + script;
        for (var i = 1; i < parts.Length; i++) tag += "-" + (parts[i].Length == 2 ? parts[i].ToUpperInvariant() : parts[i]);
        return tag;
    }

    /// <inheritdoc/>
    /// <remarks><see cref="FoldersOf(string)"/> the app's name (<see cref="Identity"/>).</remarks>
    public AppFolders Folders => FoldersOf(Identity.Name);

    /// <summary>
    /// The folders of the app named <paramref name="appName"/>, by the XDG Base Directory Specification: in the user's data
    /// and cache folders, what it remembers in the state folder, its logs in there (<see cref="LogsFolder(string)"/>), and what is temporary in its
    /// cache folder. A Flatpak gives its app those variables, pointing into its own folder. Callable before a run, on any thread.
    /// </summary>
    /// <remarks>
    /// Temporary files aren't in <c>/tmp</c>: every user of the computer writes there, so another could make the app's
    /// folder first, or a link in its place, and read or swap what the app puts in it. Nor in <c>$XDG_RUNTIME_DIR</c>,
    /// which is the user's alone but kept in memory and small, no place for a download or a video being written. The user's
    /// cache folder is both theirs alone and on the disk; what is left in it stays until the app or the user removes it.
    /// </remarks>
    public static AppFolders FoldersOf(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        return FoldersOf(appName, XdgDirectories.Current);
    }

    /// <summary>As the other overload, in <paramref name="dirs"/>.</summary>
    internal static AppFolders FoldersOf(string appName, XdgDirectories dirs)
    {
        var name = FolderName(appName);
        var cache = Path.Combine(dirs.CacheHome, name);
        return new AppFolders(Path.Combine(dirs.DataHome, name), cache, Path.Combine(dirs.StateHome, name), LogsFolder(appName, dirs), Path.Combine(cache, "Temporary"));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The helper <see cref="LinuxRelaunch"/> an update uses, running the same executable (or the <c>dotnet</c> host with
    /// the app's assembly). In a Flatpak every process ends with the app's first, the helper too, so null there.
    /// </remarks>
    public IRelaunch? RelaunchAfterExit(IReadOnlyList<string> arguments)
    {
        IRelaunch.CheckArguments(arguments);
        Dispatcher.VerifyAccess();
        if (LinuxSandbox.IsFlatpak || Environment.ProcessPath is not { } process) return null;
        var commandLine = Environment.GetCommandLineArgs();
        return LinuxSystemRun.ThisExecutable() is null && commandLine.Length > 0
            ? LinuxRelaunch.Start(process, [Path.GetFullPath(commandLine[0]), .. arguments])
            : LinuxRelaunch.Start(process, arguments);
    }
}
