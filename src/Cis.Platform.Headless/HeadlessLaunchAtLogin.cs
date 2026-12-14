namespace Cis.Platform.Headless;

/// <summary>
/// Whether the system opens the app at login (<see cref="IPlatform.LaunchAtLogin"/>), kept in memory: the test plays
/// the user in the system's settings (<see cref="Approve"/>, <see cref="TurnOffInSettings"/>).
/// </summary>
public sealed class HeadlessLaunchAtLogin : ILaunchAtLogin
{
    private readonly HeadlessPlatform _platform;
    private LaunchAtLoginStatus _status;

    internal HeadlessLaunchAtLogin(HeadlessPlatform platform) => _platform = platform;

    /// <inheritdoc/>
    public LaunchAtLoginStatus Status
    {
        get
        {
            _platform.Dispatcher.VerifyAccess();
            return _status;
        }
    }

    /// <summary>How many times the app opened the system's settings for it (<see cref="OpenSettings"/>).</summary>
    public int SettingsOpened { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// On, or waiting for the user with <see cref="HeadlessOptions.LaunchAtLoginNeedsApproval"/>; refused (thrown)
    /// with <see cref="HeadlessOptions.RefusesLaunchAtLogin"/>, as macOS refuses an app not signed as it requires.
    /// </remarks>
    public LaunchAtLoginStatus Enable()
    {
        _platform.Dispatcher.VerifyAccess();
        if (_platform.Options.RefusesLaunchAtLogin) throw new InvalidOperationException("The system didn't open the app at login: the app isn't signed as it requires.");
        if (_status == LaunchAtLoginStatus.Off) _status = _platform.Options.LaunchAtLoginNeedsApproval ? LaunchAtLoginStatus.NeedsApproval : LaunchAtLoginStatus.On;
        return _status;
    }

    /// <inheritdoc/>
    public LaunchAtLoginStatus Disable()
    {
        _platform.Dispatcher.VerifyAccess();
        _status = LaunchAtLoginStatus.Off;
        return _status;
    }

    /// <inheritdoc/>
    public void OpenSettings()
    {
        _platform.Dispatcher.VerifyAccess();
        SettingsOpened++;
    }

    /// <summary>The user allows the app to open at login in the system's settings: on, if it asked.</summary>
    public void Approve()
    {
        if (_status == LaunchAtLoginStatus.NeedsApproval) _status = LaunchAtLoginStatus.On;
    }

    /// <summary>
    /// The user turns the app off in the system's settings: it then waits for them to allow it again. (What macOS
    /// reports for that, waiting or not registered, is still to be seen on a real login item; the app handles both.)
    /// </summary>
    public void TurnOffInSettings()
    {
        if (_status == LaunchAtLoginStatus.On) _status = LaunchAtLoginStatus.NeedsApproval;
    }
}
