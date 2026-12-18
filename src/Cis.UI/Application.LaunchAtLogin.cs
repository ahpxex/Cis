using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// Whether the system opens the app as the user logs in (IPlatform.LaunchAtLogin).
public partial class Application
{
    private readonly Signal<LaunchAtLoginStatus?> _launchAtLogin = new(null);

    /// <summary>
    /// Whether the system opens the app as the user logs in, as it has it; null before launch or where the app can't
    /// ask (on macOS, outside its app bundle). Tracked: read again as the app becomes active, as the user may have
    /// changed it in the system's settings meanwhile.
    /// </summary>
    public LaunchAtLoginStatus? LaunchAtLogin => _launchAtLogin.Value;

    /// <summary>
    /// Asks the system to open the app at each login from now on, or to stop. Turned on, the user may have to allow it
    /// in the system's settings first (<see cref="LaunchAtLoginStatus.NeedsApproval"/>):
    /// <see cref="OpenLoginItemsSettings"/> takes them there.
    /// </summary>
    /// <returns>Where it stands after asking.</returns>
    /// <exception cref="InvalidOperationException">
    /// The app can't ask (<see cref="LaunchAtLogin"/> is null), or the system refused, saying why.
    /// </exception>
    public LaunchAtLoginStatus SetLaunchAtLogin(bool on)
    {
        if (_platform?.LaunchAtLogin is not { } login) throw new InvalidOperationException("The app can't ask to be opened at login here: it isn't run as the installed app (its bundle on macOS, its own executable on Windows).");
        Dispatcher.VerifyAccess();
        try
        {
            return on ? login.Enable() : login.Disable();
        }
        finally
        {
            _launchAtLogin.Value = login.Status;
        }
    }

    /// <summary>Opens the system's settings where the user allows apps to open at login; nothing where the app can't ask.</summary>
    public void OpenLoginItemsSettings() => _platform?.LaunchAtLogin?.OpenSettings();

    /// <summary>Reads where opening at login stands, as the app launches and becomes active.</summary>
    private void ReadLaunchAtLogin(IPlatform platform) => _launchAtLogin.Value = platform.LaunchAtLogin?.Status;
}
