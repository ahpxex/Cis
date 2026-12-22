namespace Cis.Platform.Headless;

/// <summary>
/// The global shortcuts of a <see cref="HeadlessPlatform"/> (<see cref="IPlatform.GlobalShortcuts"/>), held in memory:
/// the test presses them (<see cref="Press"/>), and plays the other apps that hold some
/// (<see cref="HoldInAnotherApp"/>); the system's own are <see cref="HeadlessOptions.SystemShortcuts"/>.
/// </summary>
public sealed class HeadlessGlobalShortcuts : IGlobalShortcuts
{
    private readonly HeadlessPlatform _platform;
    private readonly List<Registration> _registered = [];
    private readonly HashSet<MenuShortcut> _elsewhere = [];

    internal HeadlessGlobalShortcuts(HeadlessPlatform platform) => _platform = platform;

    /// <summary>The shortcuts the app holds now, in the order it registered them.</summary>
    public IReadOnlyList<MenuShortcut> Registered => [.. _registered.Select(registration => registration.Shortcut)];

    /// <summary>What the app says <paramref name="shortcut"/> does, as the user would be shown it; null when it says nothing, or doesn't hold it.</summary>
    public string? DescriptionOf(MenuShortcut shortcut) => _registered.Find(registration => registration.Shortcut == shortcut)?.Description;

    /// <inheritdoc/>
    public IGlobalShortcut? TryRegister(MenuShortcut shortcut, Action pressed, out GlobalShortcutStatus status, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(pressed);
        GlobalShortcutRules.Check(shortcut);
        _platform.Dispatcher.VerifyAccess();
        if (_platform.HasExited) throw new InvalidOperationException("The application has exited.");
        status = _registered.Exists(registration => registration.Shortcut == shortcut) ? GlobalShortcutStatus.TakenByThisApp
            : _platform.Options.SystemShortcuts.Contains(shortcut) ? GlobalShortcutStatus.TakenBySystem
            : _elsewhere.Contains(shortcut) ? GlobalShortcutStatus.TakenByAnotherApp
            : GlobalShortcutStatus.Registered;
        if (status != GlobalShortcutStatus.Registered) return null;
        var registration = new Registration(this, shortcut, pressed, description);
        _registered.Add(registration);
        return registration;
    }

    /// <summary>
    /// Presses <paramref name="shortcut"/> as the user does, wherever they are: the app hears it if it holds it, as app
    /// code (<see cref="HeadlessPlatform.RunAsApp(Action)"/>). Pressed is one press: the key down and up.
    /// </summary>
    /// <returns>Whether the app holds it, and so heard it.</returns>
    public bool Press(MenuShortcut shortcut)
    {
        _platform.Dispatcher.VerifyAccess();
        if (_platform.HasExited) return false;
        var registration = _registered.Find(registration => registration.Shortcut == shortcut);
        if (registration is null) return false;
        _platform.RunAsApp(registration.Pressed);
        return true;
    }

    /// <summary>
    /// Refuses <paramref name="shortcut"/>, or takes it back, as a desktop does that asks its user (Linux's portal): the
    /// app no longer holds it, and its registration says so (<see cref="IGlobalShortcut.Ended"/>), as app code.
    /// </summary>
    /// <returns>Whether the app held it.</returns>
    public bool Refuse(MenuShortcut shortcut)
    {
        _platform.Dispatcher.VerifyAccess();
        if (_registered.Find(registration => registration.Shortcut == shortcut) is not { } registration) return false;
        _registered.Remove(registration);
        _platform.RunAsApp(registration.End);
        return true;
    }

    /// <summary>
    /// Has another app hold <paramref name="shortcut"/> as its own from now on: the app can't register it
    /// (<see cref="GlobalShortcutStatus.TakenByAnotherApp"/>), and one it registered before keeps it, as a real system
    /// gives a shortcut to whoever took it first.
    /// </summary>
    public void HoldInAnotherApp(MenuShortcut shortcut) => _elsewhere.Add(shortcut);

    /// <summary>The other app gives <paramref name="shortcut"/> up (it quit): the app can register it again.</summary>
    public void ReleaseInAnotherApp(MenuShortcut shortcut) => _elsewhere.Remove(shortcut);

    /// <summary>Gives up every shortcut the app holds, as its run ends.</summary>
    internal void ReleaseAll()
    {
        foreach (var registration in _registered.ToArray()) registration.Dispose();
    }

    private sealed class Registration(HeadlessGlobalShortcuts owner, MenuShortcut shortcut, Action pressed, string? description) : IGlobalShortcut
    {
        public MenuShortcut Shortcut => shortcut;

        public Action Pressed => pressed;

        public string? Description => description;

        public event Action? Ended;

        public void End() => Ended?.Invoke();

        public void Dispose() => owner._registered.Remove(this);
    }
}
