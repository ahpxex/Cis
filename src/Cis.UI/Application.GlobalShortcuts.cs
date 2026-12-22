using Cis.Platform;

namespace Cis.UI;

// Shortcuts the app hears wherever the user is (IPlatform.GlobalShortcuts).
public partial class Application
{
    private readonly List<GlobalShortcut> _globalShortcuts = [];

    /// <summary>Whether the platform has global shortcuts (<see cref="IPlatform.GlobalShortcuts"/>); false before launch.</summary>
    public bool SupportsGlobalShortcuts => _platform?.GlobalShortcuts is not null;

    /// <summary>The global shortcuts the app holds now, in the order it registered them.</summary>
    public IReadOnlyList<GlobalShortcut> GlobalShortcuts => _globalShortcuts;

    /// <summary>
    /// Holds <paramref name="gesture"/> for the app wherever the user is: pressing it calls <paramref name="pressed"/>
    /// while another app is in front too (which then doesn't see the key), until the result is disposed or the app
    /// ends. The app isn't brought forward: <paramref name="pressed"/> does that if it shows something
    /// (<see cref="Window.Activate"/>).
    /// </summary>
    /// <param name="gesture">
    /// The key and modifiers, as a menu command's (<see cref="KeyGesture.Shortcut"/> takes the platform's shortcut
    /// modifier); see <see cref="GlobalShortcutRules.Check"/> for what may be one.
    /// </param>
    /// <param name="pressed">What pressing it calls, on the UI thread, as app code.</param>
    /// <param name="status">
    /// <see cref="GlobalShortcutStatus.Registered"/>, or why not: held already by the app, another app or the system,
    /// or the platform has no global shortcuts. Something to tell the user, who chose the shortcut and can choose another.
    /// Where the desktop asks the user (Linux), their refusal comes later: <see cref="GlobalShortcut.Ended"/>.
    /// </param>
    /// <param name="description">
    /// What it does, in the user's language ("Add a reminder"), shown where the desktop asks the user about it or lists
    /// it (Linux's portal); null for the app's name. macOS and Windows show nothing of it.
    /// </param>
    /// <returns>The shortcut the app holds, which disposing gives up; null when it couldn't.</returns>
    /// <exception cref="ArgumentException">The gesture can't be a global shortcut (<see cref="GlobalShortcutRules.Check"/>).</exception>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public GlobalShortcut? TryRegisterGlobalShortcut(KeyGesture gesture, Action pressed, out GlobalShortcutStatus status, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(pressed);
        if (_platform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        Dispatcher.VerifyAccess();
        var shortcut = new MenuShortcut(gesture.Key, gesture.ModifiersFor(platform.KeyBindings));
        GlobalShortcutRules.Check(shortcut);
        if (platform.GlobalShortcuts is not { } shortcuts)
        {
            status = GlobalShortcutStatus.NotSupported;
            return null;
        }
        if (shortcuts.TryRegister(shortcut, pressed, out status, description) is not { } held) return null;
        var registration = new GlobalShortcut(this, gesture, held);
        _globalShortcuts.Add(registration);
        return registration;
    }

    internal void OnGlobalShortcutDisposed(GlobalShortcut shortcut) => _globalShortcuts.Remove(shortcut);

    /// <summary>Gives up the global shortcuts as the app ends: the platform lets them go with its run.</summary>
    private void ReleaseGlobalShortcuts()
    {
        foreach (var shortcut in _globalShortcuts.ToArray()) shortcut.Dispose();
    }
}

/// <summary>
/// A shortcut the app holds wherever the user is (<see cref="Application.TryRegisterGlobalShortcut"/>); disposing it
/// gives it up, for other apps to have.
/// </summary>
public sealed class GlobalShortcut : IDisposable
{
    private readonly Application _app;
    private readonly IGlobalShortcut _held;
    private bool _disposed;

    internal GlobalShortcut(Application app, KeyGesture gesture, IGlobalShortcut held)
    {
        _app = app;
        Gesture = gesture;
        _held = held;
        held.Ended += OnEnded;
    }

    /// <summary>The key and modifiers, as registered.</summary>
    public KeyGesture Gesture { get; }

    /// <summary>Whether the app still holds it: not disposed, not <see cref="Ended"/>, and the app hasn't ended.</summary>
    public bool IsHeld => !_disposed;

    /// <summary>
    /// Raised once when the desktop refused the shortcut or took it back (<see cref="IGlobalShortcut.Ended"/>), which on
    /// Linux it may do after registering, as it asks the user. The app doesn't hold it any more: what says it is on
    /// should say it is off. Not raised for <see cref="Dispose"/>.
    /// </summary>
    public event Action? Ended;

    private void OnEnded()
    {
        if (_disposed) return;
        Dispose();
        Ended?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _app.OnGlobalShortcutDisposed(this);
        _held.Ended -= OnEnded;
        _held.Dispose();
    }
}
