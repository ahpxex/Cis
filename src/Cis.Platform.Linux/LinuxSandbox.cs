namespace Cis.Platform.Linux;

/// <summary>Whether the app runs in a sandbox (Flatpak, Snap), which decides how it reaches the desktop's services.</summary>
/// <remarks>
/// Outside a sandbox the app talks to the desktop's services directly where they tell more than the portal does (where
/// a trashed file went) or work for every app (notifications, which the portal shows only for apps it can name). In a
/// sandbox those services are out of reach (another user's files, names on the bus the sandbox doesn't let through), and
/// the desktop portal, made for sandboxed apps, is the way.
/// </remarks>
internal static class LinuxSandbox
{
    private const string FlatpakInfo = "/.flatpak-info";

    /// <summary>Whether the app runs in a Flatpak: Flatpak gives every sandbox <c>/.flatpak-info</c>.</summary>
    public static bool IsFlatpak { get; } = File.Exists(FlatpakInfo);

    /// <summary>Whether the app runs as a Snap: snapd sets <c>SNAP</c> to where the snap is mounted.</summary>
    public static bool IsSnap { get; } = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAP"));

    /// <summary>Whether the app runs in a Flatpak (<see cref="IsFlatpak"/>) or a Snap (<see cref="IsSnap"/>).</summary>
    public static bool IsSandboxed => IsFlatpak || IsSnap;

    /// <summary>
    /// The id the desktop portal knows the sandboxed app by, and keeps its permissions under: a Flatpak's application
    /// id, or <c>snap.</c> and a Snap's instance name; null outside a sandbox, or where the sandbox doesn't say.
    /// </summary>
    public static string? AppId { get; } = IsSandboxed ? ReadAppId(Environment.GetEnvironmentVariable, ReadFlatpakInfo) : null;

    /// <summary>
    /// The portal's id of the app as the sandbox describes it: <c>FLATPAK_ID</c>, else the <c>name</c> of the
    /// <c>[Application]</c> group of the Flatpak's <c>/.flatpak-info</c> (<paramref name="flatpakInfo"/> reads it;
    /// null where there is none), else <c>snap.</c> and <c>SNAP_INSTANCE_NAME</c> (or <c>SNAP_NAME</c>), as
    /// xdg-desktop-portal names them; null for none.
    /// </summary>
    internal static string? ReadAppId(Func<string, string?> environment, Func<string?> flatpakInfo)
    {
        if (environment("FLATPAK_ID") is { Length: > 0 } flatpak) return flatpak;
        if (flatpakInfo() is { } info && ApplicationName(info) is { } name) return name;
        if ((environment("SNAP_INSTANCE_NAME") is { Length: > 0 } instance ? instance : environment("SNAP_NAME")) is { Length: > 0 } snap) return "snap." + snap;
        return null;
    }

    /// <summary>The <c>name</c> of the <c>[Application]</c> group of a <c>.flatpak-info</c> keyfile, or null.</summary>
    internal static string? ApplicationName(string keyFile)
    {
        var inGroup = false;
        foreach (var raw in keyFile.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[')
            {
                inGroup = line == "[Application]";
                continue;
            }
            if (!inGroup) continue;
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && line[..equals].TrimEnd() == "name" && line[(equals + 1)..].Trim() is { Length: > 0 } name) return name;
        }
        return null;
    }

    private static string? ReadFlatpakInfo()
    {
        try
        {
            return File.ReadAllText(FlatpakInfo);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
