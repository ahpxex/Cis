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
    /// <summary>Whether the app runs in a Flatpak: Flatpak gives every sandbox <c>/.flatpak-info</c>.</summary>
    public static bool IsFlatpak { get; } = File.Exists("/.flatpak-info");

    /// <summary>Whether the app runs as a Snap: snapd sets <c>SNAP</c> to where the snap is mounted.</summary>
    public static bool IsSnap { get; } = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAP"));

    /// <summary>Whether the app runs in a Flatpak (<see cref="IsFlatpak"/>) or a Snap (<see cref="IsSnap"/>).</summary>
    public static bool IsSandboxed => IsFlatpak || IsSnap;
}
