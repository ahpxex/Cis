namespace Cis.Platform;

/// <summary>
/// Whether the system opens the app as the user logs in (<see cref="IPlatform.LaunchAtLogin"/>): the app asks, the
/// user has the last word in the system's settings (on macOS, General &gt; Login Items), where they can turn it off, or
/// must allow it first. Called on the UI thread.
/// </summary>
public interface ILaunchAtLogin
{
    /// <summary>
    /// Where it stands now, as the system has it: read again when it matters, the user may have changed it in the
    /// system's settings since (an app reads it again as it becomes active).
    /// </summary>
    LaunchAtLoginStatus Status { get; }

    /// <summary>
    /// Asks the system to open the app at each login from now on. The user may have to allow it first: the status says
    /// so (<see cref="LaunchAtLoginStatus.NeedsApproval"/>), and <see cref="OpenSettings"/> takes them there.
    /// </summary>
    /// <returns>The status after asking.</returns>
    /// <exception cref="InvalidOperationException">The system refused, saying why (an app not signed as the system requires).</exception>
    LaunchAtLoginStatus Enable();

    /// <summary>Asks the system to stop opening the app at login. The app goes on running.</summary>
    /// <returns>The status after asking.</returns>
    /// <exception cref="InvalidOperationException">The system refused, saying why.</exception>
    LaunchAtLoginStatus Disable();

    /// <summary>Opens the system's settings where the user allows apps to open at login.</summary>
    void OpenSettings();
}

/// <summary>Whether the system opens the app at login (<see cref="ILaunchAtLogin.Status"/>).</summary>
public enum LaunchAtLoginStatus : byte
{
    /// <summary>It doesn't: the app never asked, or asked it to stop.</summary>
    Off,

    /// <summary>It does.</summary>
    On,

    /// <summary>The app asked, and the user has to allow it in the system's settings (or turned it off there).</summary>
    NeedsApproval,
}
