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
    /// <summary>Whether the app runs in a Flatpak (<c>/.flatpak-info</c>) or a Snap (<c>SNAP</c> set).</summary>
    public static bool IsSandboxed { get; } = File.Exists("/.flatpak-info") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAP"));
}
