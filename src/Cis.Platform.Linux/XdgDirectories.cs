namespace Cis.Platform.Linux;

/// <summary>
/// Where the XDG Base Directory Specification puts the user's and the system's data, configuration, state and cache: the
/// folders the desktop's files (desktop entries, the MIME database, <c>mimeapps.list</c>, the recently used files, the
/// trash, autostart entries) and the app's logs are found in; and the desktops the session runs
/// (<c>XDG_CURRENT_DESKTOP</c>), which choose among desktop-specific files.
/// </summary>
/// <remarks>
/// A variable that is unset, empty or not an absolute path is taken as unset, as the specification asks, and its
/// default stands: <c>~/.local/share</c>, <c>/usr/local/share:/usr/share</c>, <c>~/.config</c>, <c>/etc/xdg</c>,
/// <c>~/.local/state</c> and <c>~/.cache</c>. Relative entries of the lists are dropped the same way. The backend reads the folders from
/// here only (<see cref="Current"/>), and tests give their own.
/// </remarks>
internal sealed class XdgDirectories
{
    /// <param name="variable">Reads an environment variable (the tests give their own).</param>
    /// <param name="home">The user's home folder.</param>
    public XdgDirectories(Func<string, string?> variable, string home)
    {
        ArgumentNullException.ThrowIfNull(variable);
        DataHome = Single(variable("XDG_DATA_HOME")) ?? Path.Combine(home, ".local", "share");
        DataDirs = List(variable("XDG_DATA_DIRS")) ?? ["/usr/local/share", "/usr/share"];
        ConfigHome = Single(variable("XDG_CONFIG_HOME")) ?? Path.Combine(home, ".config");
        ConfigDirs = List(variable("XDG_CONFIG_DIRS")) ?? ["/etc/xdg"];
        StateHome = Single(variable("XDG_STATE_HOME")) ?? Path.Combine(home, ".local", "state");
        CacheHome = Single(variable("XDG_CACHE_HOME")) ?? Path.Combine(home, ".cache");
        CurrentDesktops = (variable("XDG_CURRENT_DESKTOP") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>This process's: from its environment and the user's home.</summary>
    public static XdgDirectories Current { get; } =
        new(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>The user's data folder (<c>$XDG_DATA_HOME</c>).</summary>
    public string DataHome { get; }

    /// <summary>The system's data folders, the most important first (<c>$XDG_DATA_DIRS</c>).</summary>
    public IReadOnlyList<string> DataDirs { get; }

    /// <summary>The user's configuration folder (<c>$XDG_CONFIG_HOME</c>).</summary>
    public string ConfigHome { get; }

    /// <summary>The system's configuration folders, the most important first (<c>$XDG_CONFIG_DIRS</c>).</summary>
    public IReadOnlyList<string> ConfigDirs { get; }

    /// <summary>The user's state folder (<c>$XDG_STATE_HOME</c>): what an app keeps between runs that isn't worth backing up, such as logs.</summary>
    public string StateHome { get; }

    /// <summary>The user's cache folder (<c>$XDG_CACHE_HOME</c>): what can be made again, and other programs of the user's may read.</summary>
    public string CacheHome { get; }

    /// <summary>The desktops <c>XDG_CURRENT_DESKTOP</c> names, the most specific first.</summary>
    public IReadOnlyList<string> CurrentDesktops { get; }

    /// <summary>The user's data folder and then the system's, the order data is looked up in.</summary>
    public IEnumerable<string> DataSearchPath => DataDirs.Prepend(DataHome);

    private static string? Single(string? value) => value is { Length: > 0 } && Path.IsPathFullyQualified(value) ? value : null;

    private static string[]? List(string? value)
    {
        if (value is not { Length: > 0 }) return null;
        string[] list = [.. value.Split(':', StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal)];
        return list.Length > 0 ? list : null;
    }
}
