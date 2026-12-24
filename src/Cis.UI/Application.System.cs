using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// What the system tells the app and what it is now: screens, the pointer, the user's colors, activation and hiding,
// sleep, the session's lock and power. The state is tracked: a binding or computation that reads it runs again when
// the system says it changed.
public partial class Application
{
    private readonly Signal<IReadOnlyList<Screen>> _screens = new([], ReferenceEqualityComparer.Instance);
    private readonly Signal<bool> _isActive = new(false);
    private readonly Signal<bool> _isHidden = new(false);
    private readonly Signal<bool> _sessionLocked = new(false);
    private readonly Signal<PowerState> _power = new(new PowerState(PowerSource.Unknown, null, false));
    private readonly Signal<ThermalState> _thermalState = new(ThermalState.Unknown);
    private readonly Signal<bool> _lowPowerMode = new(false);
    // Bumped when the user's system colors change, so what reads them reads them again.
    private readonly Signal<int> _systemColors = new(0);
    private ActivationPolicy _activationPolicy;
    private bool _quitsWhenLastWindowCloses = true;
    private readonly List<KeepAwake> _keepAwake = [];

    /// <summary>
    /// The screens the desktop is shown on, the main one first (<see cref="IPlatform.Screens"/>); none before launch.
    /// Tracked.
    /// </summary>
    public IReadOnlyList<Screen> Screens => _screens.Value;

    /// <summary>The main screen, the one desktop coordinates start from; null before launch. Tracked.</summary>
    public Screen? MainScreen => _screens.Value is [var main, ..] ? main : null;

    /// <summary>
    /// Where the mouse pointer is on the desktop now, wherever it is (over another app too); null before launch or
    /// where there is no pointer. Not tracked: read it when needed (as a window is placed by it).
    /// </summary>
    public Point? PointerPosition => _platform?.PointerPosition;

    /// <summary>
    /// The colors the user chose for the system (the accent and the text highlight) as they show in
    /// <paramref name="scheme"/>; null before launch or where the system has none. Tracked: a theme computed from it
    /// (<c>Window(theme: scheme => ...)</c>) follows the user's choice.
    /// </summary>
    public SystemColors? GetSystemColors(ColorScheme scheme)
    {
        _ = _systemColors.Value;
        return _platform?.GetSystemColors(scheme);
    }

    /// <summary>Whether the app is the active one, in front and taking the keyboard. Tracked.</summary>
    public bool IsActive => _isActive.Value;

    /// <summary>
    /// Asks for the app to become the active one, in front with its windows (on macOS, which may keep the app the user
    /// works in in front instead). <see cref="Window.Activate"/> brings one window forward with it.
    /// </summary>
    /// <returns>Whether the platform was asked: false before launch or where an app can't ask.</returns>
    public bool Activate() => _platform?.TryActivate() ?? false;

    /// <summary>
    /// Whether the app is hidden, all its windows off screen (on macOS, as Command-H hides it); set it to hide or show
    /// the app. Tracked.
    /// </summary>
    public bool IsHidden
    {
        get => _isHidden.Value;
        set
        {
            if (_platform is not { } platform)
            {
                if (value) throw new InvalidOperationException("The app hasn't launched yet.");
                return;
            }
            if (platform.TryHide(value)) _isHidden.Value = platform.IsHidden;
        }
    }

    /// <summary>
    /// How the app shows itself: an ordinary app in the Dock and the app switcher, one of the menu bar's right
    /// (<see cref="ActivationPolicy.Accessory"/>, with a status item), or not at all. Set before launch, the app takes it
    /// as it launches; where the platform can't change it, it stays <see cref="ActivationPolicy.Regular"/>.
    /// </summary>
    /// <remarks>
    /// A published macOS app that is an accessory from the start declares it in its bundle (<c>CisAppAccessory</c>,
    /// which <c>Cis.targets</c> writes as <c>LSUIElement</c>), so it never shows in the Dock, not even as it launches.
    /// </remarks>
    public ActivationPolicy ActivationPolicy
    {
        get => _platform?.ActivationPolicy ?? _activationPolicy;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _activationPolicy = value;
            _ = _platform?.TrySetActivationPolicy(value);
        }
    }

    /// <summary>
    /// Whether the app ends once its last window closed (true unless set), as an app of windows does. False keeps it
    /// running without any: an app of the menu bar's right (a status item), or one that opens a window again when the
    /// user asks for it (<see cref="SystemEvent.Reopened"/>, as clicking its Dock icon). It then ends with
    /// <see cref="Quit"/>, the user's Quit or the system's ending it. Set before launch, it holds from launch.
    /// </summary>
    public bool QuitsWhenLastWindowCloses
    {
        get => _platform?.QuitsWithLastView ?? _quitsWhenLastWindowCloses;
        set
        {
            _quitsWhenLastWindowCloses = value;
            if (_platform is { } platform) platform.QuitsWithLastView = value;
        }
    }

    /// <summary>
    /// Ends the app as the user choosing Quit does: every window is asked whether it may close (<see cref="Window.Closing"/>);
    /// if all agree they close and the app ends.
    /// </summary>
    /// <returns>Whether the app is ending: false if a window refused to close, which leaves them all open.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public bool Quit() => (_platform ?? throw new InvalidOperationException("The app hasn't launched yet.")).Quit();

    /// <summary>
    /// Quits the app as <see cref="Quit"/> does and opens it again once it has ended, with <paramref name="arguments"/>:
    /// after a setting that takes a new start, or to come back from a fault.
    /// </summary>
    /// <param name="arguments">What the new process is given as its arguments: none unless given (not this one's).</param>
    /// <returns>
    /// Whether the app is ending: false if a window refused to close, or where an app can't be opened again; it goes on
    /// running then, and won't be opened when it does end.
    /// </returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or the system couldn't arrange it.</exception>
    public bool Restart(params IReadOnlyList<string> arguments)
    {
        var platform = _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");
        Dispatcher.VerifyAccess();
        if (platform.RelaunchAfterExit(arguments) is not { } relaunch) return false;
        var ending = false;
        try
        {
            ending = platform.Quit();
        }
        finally
        {
            if (!ending) relaunch.Cancel();
        }
        return ending;
    }

    /// <summary>Whether the user's session is locked, or switched away from: the user isn't at the app. Tracked.</summary>
    public bool IsSessionLocked => _sessionLocked.Value;

    /// <summary>What powers the computer and how charged its battery is. Tracked.</summary>
    public PowerState Power => _power.Value;

    /// <summary>
    /// How hot the computer is: what an app with heavy work slows down by. <see cref="ThermalState.Unknown"/> before
    /// launch and where the platform doesn't say. Tracked.
    /// </summary>
    public ThermalState ThermalState => _thermalState.Value;

    /// <summary>
    /// Whether the system saves power now, at the price of speed: do without what isn't needed too (an animation in the
    /// background, a fetch ahead of time). Tracked.
    /// </summary>
    public bool IsLowPowerMode => _lowPowerMode.Value;

    /// <summary>
    /// How long ago the user last used an input device, in any app; null before launch or where the platform doesn't say.
    /// Not tracked: read it from a timer. On Linux the first reading starts the watching, and may be null.
    /// </summary>
    public TimeSpan? IdleTime => _platform?.IdleTime;

    /// <summary>
    /// The languages the user reads, the best first, as language tags (<c>zh-Hans-CN</c>, <c>en-GB</c>); empty before
    /// launch or where the system doesn't say. Not tracked: apps take a change as they start.
    /// </summary>
    public IReadOnlyList<string> PreferredLanguages => _platform?.PreferredLanguages ?? [];

    /// <summary>
    /// Where the app keeps its files for the user: its data, its cache, its logs, what is temporary. Known before launch
    /// too with <c>DesktopApp.FoldersOf</c>, for state that is loaded before the first window.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public AppFolders Folders => (_platform ?? throw new InvalidOperationException("The app hasn't launched yet.")).Folders;

    /// <summary>
    /// Keeps the computer (or its screens too) from sleeping for want of the user while the app works on: a download,
    /// an export, a video. Until the result is disposed, or the app ends; the user can still put it to sleep.
    /// </summary>
    /// <param name="reason">What the app is doing, which the system shows the user who asks why the computer stays awake.</param>
    /// <returns>What keeps it awake: dispose it when the work is done. Where the platform can't, it does nothing.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public IDisposable PreventSleep(string reason, SleepPrevention what = SleepPrevention.System)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (_platform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        Dispatcher.VerifyAccess();
        var keeper = new KeepAwake(this, platform.PreventSleep(what, reason));
        _keepAwake.Add(keeper);
        return keeper;
    }

    /// <summary>Plays the system's alert sound: for a refusal with nothing to show (a key that does nothing here).</summary>
    public void Beep() => _platform?.Beep();

    /// <summary>
    /// The system told the app something changed (<see cref="IApplication.OnSystemEvent"/>): screens, colors, whether
    /// the app is in front, sleep, the session's lock, power. Raised on the UI thread, by <see cref="OnSystemEvent"/>,
    /// after the tracked state (<see cref="Screens"/>, <see cref="IsActive"/>, <see cref="Power"/>...) took the change.
    /// </summary>
    public event Action<SystemEvent>? SystemEventOccurred;

    /// <summary>The system told the app <paramref name="e"/>: the default raises <see cref="SystemEventOccurred"/>.</summary>
    protected virtual void OnSystemEvent(SystemEvent e) => SystemEventOccurred?.Invoke(e);

    void IApplication.OnSystemEvent(SystemEvent e)
    {
        if (_platform is not { } platform) return;
        if (e == SystemEvent.ScreensChanged) _screens.Value = [.. platform.Screens];
        if (e == SystemEvent.ColorsChanged) _systemColors.Value++;
        if (e == SystemEvent.InputSettingsChanged) ReadInputSettings(platform);
        if (e == SystemEvent.UserAuthenticationChanged) ReadUserAuthentication(platform);
        // The user may have cleared the list, opened documents with the app, or changed its login item meanwhile.
        if (e == SystemEvent.Activated)
        {
            ReadRecentDocuments();
            ReadLaunchAtLogin(platform);
            Permissions.ReadAgain();
        }
        ReadState(platform);
        OnSystemEvent(e);
    }

    /// <summary>Reads what the platform says of the system as the app launches.</summary>
    private void ReadSystem(IPlatform platform)
    {
        _screens.Value = [.. platform.Screens];
        if (_activationPolicy != ActivationPolicy.Regular) _ = platform.TrySetActivationPolicy(_activationPolicy);
        if (!_quitsWhenLastWindowCloses) platform.QuitsWithLastView = false;
        ReadRecentDocuments();
        ReadLaunchAtLogin(platform);
        ReadState(platform);
        ReadInputSettings(platform);
        ReadUserAuthentication(platform);
    }

    private void ReadState(IPlatform platform)
    {
        _isActive.Value = platform.IsActive;
        _isHidden.Value = platform.IsHidden;
        _sessionLocked.Value = platform.IsSessionLocked;
        _power.Value = platform.Power;
        _thermalState.Value = platform.ThermalState;
        _lowPowerMode.Value = platform.IsLowPowerMode;
    }

    /// <summary>Lets the computer sleep as the app ends.</summary>
    private void ReleaseSleepPreventions()
    {
        foreach (var keeper in _keepAwake.ToArray()) keeper.Dispose();
    }

    private sealed class KeepAwake(Application app, IDisposable? prevention) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            app._keepAwake.Remove(this);
            prevention?.Dispose();
        }
    }
}
