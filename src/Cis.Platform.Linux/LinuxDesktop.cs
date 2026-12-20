namespace Cis.Platform.Linux;

/// <summary>Which desktop environment the session runs, as <c>XDG_CURRENT_DESKTOP</c> says, and what follows from it.</summary>
internal static class LinuxDesktop
{
    /// <summary>The desktops named in <c>XDG_CURRENT_DESKTOP</c> (a colon-separated list, the most specific first).</summary>
    public static IReadOnlyList<string> Current { get; } =
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool IsGnome => Has("GNOME");

    public static bool IsKde => Has("KDE");

    /// <summary>What the system and its places are called on this desktop: GNOME's and KDE's own names, else what each thing is.</summary>
    public static SystemNames Names { get; } = IsGnome ? SystemNames.Gnome : IsKde ? SystemNames.Kde : SystemNames.Linux;

    private static bool Has(string name)
    {
        foreach (var desktop in Current)
        {
            if (string.Equals(desktop, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
