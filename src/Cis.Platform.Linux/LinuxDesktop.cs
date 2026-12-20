namespace Cis.Platform.Linux;

/// <summary>
/// Which desktop environment the session runs, as <c>XDG_CURRENT_DESKTOP</c> says
/// (<see cref="XdgDirectories.CurrentDesktops"/>), and what follows from it.
/// </summary>
internal static class LinuxDesktop
{
    public static bool IsGnome => Has("GNOME");

    public static bool IsKde => Has("KDE");

    /// <summary>What the system and its places are called on this desktop: GNOME's and KDE's own names, else what each thing is.</summary>
    public static SystemNames Names { get; } = IsGnome ? SystemNames.Gnome : IsKde ? SystemNames.Kde : SystemNames.Linux;

    private static bool Has(string name)
    {
        foreach (var desktop in XdgDirectories.Current.CurrentDesktops)
        {
            if (string.Equals(desktop, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
