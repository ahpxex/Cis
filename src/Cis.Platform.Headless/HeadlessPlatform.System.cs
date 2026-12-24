namespace Cis.Platform.Headless;

// What the system tells the app and what it is now, played by the test: screens, the pointer, the user's colors,
// activation and hiding, sleep, the session's lock and power.
public sealed partial class HeadlessPlatform
{
    private IReadOnlyList<Screen>? _screens;
    private SystemColors? _lightColors;
    private SystemColors? _darkColors;
    private bool _colorsSet;
    private InputSettings? _inputSettings;
    private PowerState? _power;
    private ThermalState? _thermalState;
    private bool? _lowPowerMode;
    private bool _idleKnown = true;
    private long _lastInput;
    private AppFolders? _folders;
    private readonly List<HeadlessSleepPrevention> _sleepPreventions = [];
    private readonly List<SystemEvent> _systemEvents = [];

    /// <summary>The screens as they are now: <see cref="SetScreens"/>'s, else the options'.</summary>
    internal IReadOnlyList<Screen> ScreenList => _screens ??= Options.Screens ?? [DefaultScreen()];

    private Screen DefaultScreen()
    {
        var main = Options.MainScreen;
        const float MenuBar = 25;
        var work = new Rect(main.X, main.Y + MenuBar, main.Width, Math.Max(0, main.Height - MenuBar));
        return new Screen("main", "Headless Display", main, work, Options.Scale, 1 / Options.RefreshInterval.TotalSeconds, true);
    }

    /// <inheritdoc/>
    public IReadOnlyList<Screen> Screens => ScreenList;

    /// <summary>
    /// Changes the screens, as connecting, disconnecting or rearranging them does, and tells the application
    /// (<see cref="SystemEvent.ScreensChanged"/>). Views stay where they are.
    /// </summary>
    /// <exception cref="ArgumentException">No screens, or the first isn't the main one, or another is.</exception>
    public void SetScreens(params Screen[] screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (screens.Length == 0) throw new ArgumentException("The system shows the desktop on one screen at least.", nameof(screens));
        for (var i = 0; i < screens.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(screens[i], nameof(screens));
            if (screens[i].IsMain != (i == 0)) throw new ArgumentException("The main screen comes first, and only it is main.", nameof(screens));
        }
        _screens = [.. screens];
        TellSystem(SystemEvent.ScreensChanged);
    }

    /// <inheritdoc/>
    /// <remarks>Where <see cref="MovePointer"/> put it; null (as on a phone) until then, or on a single-view platform.</remarks>
    public Point? PointerPosition { get; private set; }

    /// <summary>Puts the mouse pointer at <paramref name="position"/> on the desktop (<see cref="PointerPosition"/>); views aren't told.</summary>
    public void MovePointer(Point? position) => PointerPosition = position;

    /// <inheritdoc/>
    public SystemColors? GetSystemColors(ColorScheme scheme) => _colorsSet
        ? scheme == ColorScheme.Dark ? _darkColors : _lightColors
        : scheme == ColorScheme.Dark ? Options.DarkSystemColors : Options.LightSystemColors;

    /// <summary>Changes the user's system colors, as choosing another accent color does, and tells the application (<see cref="SystemEvent.ColorsChanged"/>).</summary>
    public void SetSystemColors(SystemColors? light, SystemColors? dark)
    {
        _lightColors = light;
        _darkColors = dark;
        _colorsSet = true;
        TellSystem(SystemEvent.ColorsChanged);
    }

    /// <inheritdoc/>
    /// <remarks>The options' (<see cref="HeadlessOptions.InputSettings"/>) until <see cref="SetInputSettings"/> changes them.</remarks>
    public InputSettings InputSettings => _inputSettings ?? Options.InputSettings;

    /// <summary>
    /// Changes the user's settings of how input behaves, as the user changing one in the system's settings does, and
    /// tells the application (<see cref="SystemEvent.InputSettingsChanged"/>) if they differ from what they were.
    /// </summary>
    public void SetInputSettings(InputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings == InputSettings) return;
        _inputSettings = settings;
        TellSystem(SystemEvent.InputSettingsChanged);
    }

    /// <inheritdoc/>
    /// <remarks>True from <see cref="Launch"/>, as an app launched by the user is; <see cref="SetActive"/> changes it.</remarks>
    public bool IsActive { get; private set; } = true;

    /// <summary>
    /// Makes the app the active one, or not, as the user going to another app and back does, and tells the application
    /// (<see cref="SystemEvent.Activated"/>, <see cref="SystemEvent.Deactivated"/>). Views keep or lose the keyboard as
    /// the test gives it (<see cref="HeadlessView.SetFocus"/>).
    /// </summary>
    public void SetActive(bool active)
    {
        if (active == IsActive) return;
        // Utility panels hide while the app is in the background.
        ChangeShown(() => IsActive = active);
        TellSystem(active ? SystemEvent.Activated : SystemEvent.Deactivated);
    }

    /// <summary>How many times the app asked to become the active one (<see cref="TryActivate"/>).</summary>
    public int ActivationRequests { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// On a multi-view platform a hidden app is shown first (<see cref="SystemEvent.Unhidden"/>), then it becomes the
    /// active one (<see cref="SystemEvent.Activated"/>), as on macOS when the system grants it; on a single-view one,
    /// only counted.
    /// </remarks>
    public bool TryActivate()
    {
        ActivationRequests++;
        if (!SupportsMultipleViews) return false;
        if (IsHidden) TryHide(false);
        SetActive(true);
        return true;
    }

    /// <inheritdoc/>
    public bool IsHidden { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Right away on a multi-view platform: the views can't be seen while it is hidden, and an active app hidden is no
    /// longer active, told after it is hidden (as AppKit tells it). Shown again, it doesn't become active.
    /// </remarks>
    public bool TryHide(bool hidden)
    {
        if (!SupportsMultipleViews) return false;
        if (hidden == IsHidden) return true;
        ChangeShown(() => IsHidden = hidden);
        TellSystem(hidden ? SystemEvent.Hidden : SystemEvent.Unhidden);
        if (hidden) SetActive(false);
        return true;
    }

    /// <summary>
    /// The user asks for the running app again, as clicking its Dock icon does: tells the application
    /// (<see cref="SystemEvent.Reopened"/>), which shows a window if it has none open.
    /// </summary>
    public void Reopen() => TellSystem(SystemEvent.Reopened);

    /// <inheritdoc/>
    /// <remarks>
    /// Kept for the app to read: here the last view closing never ends the app (the test runs the loop and ends it with
    /// <see cref="Exit"/>), so a test checks that the app keeps it as it means to.
    /// </remarks>
    public bool QuitsWithLastView { get; set; } = true;

    /// <inheritdoc/>
    /// <remarks><see cref="Exit"/>.</remarks>
    public bool Quit() => Exit();

    /// <inheritdoc/>
    public ActivationPolicy ActivationPolicy { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Taken on a multi-view platform, refused on a single-view one.</remarks>
    public bool TrySetActivationPolicy(ActivationPolicy policy)
    {
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        if (!SupportsMultipleViews) return false;
        ActivationPolicy = policy;
        return true;
    }

    /// <summary>Whether the computer is asleep (between <see cref="Sleep"/> and <see cref="Wake"/>).</summary>
    public bool IsAsleep { get; private set; }

    /// <summary>
    /// Puts the computer to sleep, as closing the lid does: tells the application (<see cref="SystemEvent.WillSleep"/>),
    /// then the screens sleep too, unless they did. It goes ahead whatever the app keeps awake: <see cref="PreventSleep"/>
    /// holds off only the sleep that comes for want of the user.
    /// </summary>
    public void Sleep()
    {
        if (IsAsleep) return;
        TellSystem(SystemEvent.WillSleep);
        IsAsleep = true;
        SetScreensAsleep(true);
    }

    /// <summary>Wakes the computer and its screens: tells the application (<see cref="SystemEvent.Woke"/>, then <see cref="SystemEvent.ScreensWoke"/>).</summary>
    public void Wake()
    {
        if (!IsAsleep) return;
        IsAsleep = false;
        TellSystem(SystemEvent.Woke);
        SetScreensAsleep(false);
    }

    /// <summary>Whether the screens are asleep: no view can be seen.</summary>
    public bool ScreensAsleep { get; private set; }

    /// <summary>Puts the screens to sleep, or wakes them, and tells the application (<see cref="SystemEvent.ScreensSlept"/>, <see cref="SystemEvent.ScreensWoke"/>).</summary>
    public void SetScreensAsleep(bool asleep)
    {
        if (asleep == ScreensAsleep) return;
        ChangeShown(() => ScreensAsleep = asleep);
        TellSystem(asleep ? SystemEvent.ScreensSlept : SystemEvent.ScreensWoke);
    }

    /// <inheritdoc/>
    public bool IsSessionLocked { get; private set; }

    /// <summary>Locks the session, or unlocks it: no view can be seen while locked. Tells the application (<see cref="SystemEvent.SessionLocked"/>, <see cref="SystemEvent.SessionUnlocked"/>).</summary>
    public void SetSessionLocked(bool locked)
    {
        if (locked == IsSessionLocked) return;
        ChangeShown(() => IsSessionLocked = locked);
        TellSystem(locked ? SystemEvent.SessionLocked : SystemEvent.SessionUnlocked);
    }

    /// <summary>Whether views can be seen at all: the app isn't hidden, the screens aren't asleep and the session isn't locked.</summary>
    internal bool ShowsViews => !IsHidden && !ScreensAsleep && !IsSessionLocked;

    /// <summary>Makes a change to what <see cref="ShowsViews"/> depends on, telling each view whose visibility it changes.</summary>
    internal void ChangeShown(Action change)
    {
        var views = _views.ToArray();
        var were = new bool[views.Length];
        for (var i = 0; i < views.Length; i++) were[i] = views[i].IsVisible;
        change();
        using var app = EnterAppCode();
        for (var i = 0; i < views.Length; i++) views[i].TellVisibility(were[i]);
    }

    /// <inheritdoc/>
    public PowerState Power => _power ?? Options.Power;

    /// <summary>Changes what powers the computer, as unplugging it does, and tells the application (<see cref="SystemEvent.PowerChanged"/>) if that changed it.</summary>
    public void SetPower(PowerState power)
    {
        if (power.BatteryLevel is { } level && !(level is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(power), "A battery's charge is from 0 to 1.");
        if (power == Power) return;
        _power = power;
        TellSystem(SystemEvent.PowerChanged);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The time since the last input the test gave a view, or since the platform started, on its clock
    /// (<see cref="AdvanceTime"/>); <see cref="SetIdleTime"/> sets it, as the user working in another app does.
    /// </remarks>
    public TimeSpan? IdleTime => _idleKnown ? Dispatcher.Time.GetElapsedTime(_lastInput) : null;

    /// <summary>Has the user last used an input device <paramref name="time"/> ago, wherever; null for a system that doesn't say.</summary>
    public void SetIdleTime(TimeSpan? time)
    {
        if (time is { } idle) ArgumentOutOfRangeException.ThrowIfLessThan(idle, TimeSpan.Zero, nameof(time));
        _idleKnown = time is not null;
        _lastInput = Dispatcher.Time.GetTimestamp() - (long)((time ?? TimeSpan.Zero).TotalSeconds * Dispatcher.Time.TimestampFrequency);
    }

    /// <summary>The user used an input device: the test gave a view input.</summary>
    internal void NoteInput() => _lastInput = Dispatcher.Time.GetTimestamp();

    /// <inheritdoc/>
    public ThermalState ThermalState => _thermalState ?? Options.ThermalState;

    /// <summary>Heats the computer up, or cools it down, and tells the application (<see cref="SystemEvent.ThermalStateChanged"/>) if that changed it.</summary>
    public void SetThermalState(ThermalState state)
    {
        if (!Enum.IsDefined(state)) throw new ArgumentOutOfRangeException(nameof(state));
        if (state == ThermalState) return;
        _thermalState = state;
        TellSystem(SystemEvent.ThermalStateChanged);
    }

    /// <inheritdoc/>
    public bool IsLowPowerMode => _lowPowerMode ?? Options.IsLowPowerMode;

    /// <summary>Has the system save power, or not, and tells the application (<see cref="SystemEvent.LowPowerModeChanged"/>) if that changed it.</summary>
    public void SetLowPowerMode(bool on)
    {
        if (on == IsLowPowerMode) return;
        _lowPowerMode = on;
        TellSystem(SystemEvent.LowPowerModeChanged);
    }

    /// <summary>
    /// The user logs out, or shuts the computer down: the application is told (<see cref="SystemEvent.SessionEnding"/>),
    /// then asked to quit as the user's Quit does (<see cref="Exit"/>).
    /// </summary>
    /// <returns>Whether the app ended: false if a view refused to close, which keeps the session.</returns>
    public bool EndSession()
    {
        TellSystem(SystemEvent.SessionEnding);
        return Exit();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> PreferredLanguages => Options.PreferredLanguages;

    /// <inheritdoc/>
    /// <remarks>Data, Cache, State, Logs and Temporary in <see cref="HeadlessOptions.FoldersRoot"/>.</remarks>
    public AppFolders Folders => _folders ??= new AppFolders(Path.Combine(Options.FoldersRoot, "Data"), Path.Combine(Options.FoldersRoot, "Cache"),
        Path.Combine(Options.FoldersRoot, "State"), Path.Combine(Options.FoldersRoot, "Logs"), Path.Combine(Options.FoldersRoot, "Temporary"));

    /// <summary>
    /// The arguments the app has itself opened again with once it exits (<see cref="RelaunchAfterExit"/>); null while it
    /// doesn't, or took it back. Nothing is started.
    /// </summary>
    public IReadOnlyList<string>? RelaunchArguments { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Only noted, in <see cref="RelaunchArguments"/>.</remarks>
    public IRelaunch? RelaunchAfterExit(IReadOnlyList<string> arguments)
    {
        IRelaunch.CheckArguments(arguments);
        if (HasExited) throw new InvalidOperationException("The application has exited.");
        if (!Options.CanRelaunch) return null;
        RelaunchArguments = [.. arguments];
        return new Relaunch(this);
    }

    private sealed class Relaunch(HeadlessPlatform platform) : IRelaunch
    {
        public void Cancel() => platform.RelaunchArguments = null;
    }

    /// <summary>What the app keeps from sleeping now (<see cref="PreventSleep"/>), in the order it asked.</summary>
    public IReadOnlyList<HeadlessSleepPrevention> SleepPreventions => _sleepPreventions;

    /// <inheritdoc/>
    /// <remarks>Listed in <see cref="SleepPreventions"/> until disposed or the app exits.</remarks>
    public IDisposable? PreventSleep(SleepPrevention what, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!Enum.IsDefined(what)) throw new ArgumentOutOfRangeException(nameof(what));
        if (HasExited) throw new InvalidOperationException("The application has exited.");
        var prevention = new HeadlessSleepPrevention(this, what, reason);
        _sleepPreventions.Add(prevention);
        return prevention;
    }

    internal void RemoveSleepPrevention(HeadlessSleepPrevention prevention) => _sleepPreventions.Remove(prevention);

    /// <summary>Lets the computer sleep as the app exits.</summary>
    private void ReleaseSleepPreventions()
    {
        foreach (var prevention in _sleepPreventions.ToArray()) prevention.Dispose();
    }

    /// <summary>How many times the app played the alert sound (<see cref="Beep"/>).</summary>
    public int Beeps { get; private set; }

    /// <inheritdoc/>
    public void Beep() => Beeps++;

    /// <summary>What the application was told (<see cref="IApplication.OnSystemEvent"/>), in order.</summary>
    public IReadOnlyList<SystemEvent> SystemEvents => _systemEvents;

    /// <summary>Tells the application <paramref name="e"/> once it launched and until it exits; before, only the state changes.</summary>
    internal void TellSystem(SystemEvent e)
    {
        if (_application is not { } application || HasExited) return;
        _systemEvents.Add(e);
        using var app = EnterAppCode();
        application.OnSystemEvent(e);
    }
}

/// <summary>What a <see cref="HeadlessPlatform"/>'s app keeps from sleeping (<see cref="HeadlessPlatform.SleepPreventions"/>).</summary>
public sealed class HeadlessSleepPrevention : IDisposable
{
    private readonly HeadlessPlatform _platform;

    internal HeadlessSleepPrevention(HeadlessPlatform platform, SleepPrevention what, string reason)
    {
        _platform = platform;
        What = what;
        Reason = reason;
    }

    public SleepPrevention What { get; }

    public string Reason { get; }

    /// <summary>Whether it was released: disposed, or the app exited.</summary>
    public bool IsReleased { get; private set; }

    public void Dispose()
    {
        if (IsReleased) return;
        IsReleased = true;
        _platform.RemoveSleepPrevention(this);
    }
}
