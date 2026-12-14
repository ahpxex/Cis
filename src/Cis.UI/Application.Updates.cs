namespace Cis.UI;

// Automatic updates (UpdateCenter), set before launch.
public partial class Application
{
    private UpdateCenter? _updates;

    /// <summary>
    /// The app's automatic updates (checking the publisher's feed, downloading, installing as the app quits); null, the
    /// default, where the app has none. Set before launch: as the app launches it removes what earlier runs and updates
    /// left, and as it exits, after <see cref="OnExiting"/>, it installs the update ready.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set once the app launched.</exception>
    public UpdateCenter? Updates
    {
        get => _updates;
        set
        {
            if (_platform is not null) throw new InvalidOperationException("Updates are set before the app launches.");
            _updates = value;
        }
    }
}
