namespace Cis.Platform;

/// <summary>
/// Shortcuts the app hears pressed wherever the user is, while another app is in front too
/// (<see cref="IPlatform.GlobalShortcuts"/>): a quick-entry window, a recorder's start and stop. Each is held by the
/// app until disposed, or the app's run ends. Called on the UI thread.
/// </summary>
/// <remarks>
/// A shortcut is one key with modifiers, as menus have them (<see cref="MenuShortcut"/>). The key of a character is
/// found where the keyboard layout active at registration has it, and stays there for as long as the shortcut is held.
/// </remarks>
public interface IGlobalShortcuts
{
    /// <summary>
    /// Holds <paramref name="shortcut"/> for the app: from now on pressing it calls <paramref name="pressed"/>, whichever
    /// app is in front, and the app in front doesn't see the key.
    /// </summary>
    /// <param name="shortcut">The key and modifiers (see <see cref="GlobalShortcutRules.Check"/>).</param>
    /// <param name="pressed">What pressing it calls, on the UI thread, once for each press.</param>
    /// <param name="status">
    /// <see cref="GlobalShortcutStatus.Registered"/>, or who holds the shortcut already: the app (a registration not
    /// yet disposed), another app, or the system (one of its own shortcuts, as the user has them in the Keyboard
    /// settings).
    /// </param>
    /// <param name="description">
    /// What it does, in the user's language ("Add a reminder"), shown where the desktop asks the user about it or lists
    /// it (Linux's portal); null for the app's name. macOS and Windows show nothing of it.
    /// </param>
    /// <returns>The registration, which disposing gives up; null when the shortcut is held already.</returns>
    /// <exception cref="ArgumentException">
    /// The shortcut can't be a global one (<see cref="GlobalShortcutRules.Check"/>), or no key of the keyboard is
    /// its key.
    /// </exception>
    IGlobalShortcut? TryRegister(MenuShortcut shortcut, Action pressed, out GlobalShortcutStatus status, string? description = null);
}

/// <summary>A shortcut the app holds (<see cref="IGlobalShortcuts.TryRegister"/>); disposing it gives it up.</summary>
public interface IGlobalShortcut : IDisposable
{
    /// <summary>The key and modifiers.</summary>
    MenuShortcut Shortcut { get; }

    /// <summary>
    /// Raised once, on the UI thread, when the app no longer holds the shortcut though it didn't give it up: where the
    /// desktop asks the user, who refuses (Linux's portal, which answers after
    /// <see cref="IGlobalShortcuts.TryRegister"/> did), or takes it back later. The registration is over then, and the
    /// shortcut can be registered again. Never raised once disposed; never on macOS and Windows, where a shortcut
    /// registered stays the app's.
    /// </summary>
    event Action? Ended;
}

/// <summary>How registering a global shortcut went (<see cref="IGlobalShortcuts.TryRegister"/>).</summary>
public enum GlobalShortcutStatus : byte
{
    /// <summary>The app holds it now.</summary>
    Registered,

    /// <summary>The app holds it already, through a registration not disposed.</summary>
    TakenByThisApp,

    /// <summary>
    /// Another app holds it. On macOS only an app that holds it as its own (as this one does) is seen; one that merely
    /// listens for it doesn't hear it while this app holds it.
    /// </summary>
    TakenByAnotherApp,

    /// <summary>It is one of the system's own shortcuts, turned on (on macOS, in the Keyboard settings' Keyboard Shortcuts).</summary>
    TakenBySystem,

    /// <summary>The platform has no global shortcuts (<see cref="IPlatform.GlobalShortcuts"/> is null).</summary>
    NotSupported,
}

/// <summary>What a global shortcut may be, the same on every platform.</summary>
public static class GlobalShortcutRules
{
    /// <summary>
    /// Throws unless <paramref name="shortcut"/> can be a global shortcut: a key that isn't a modifier, held with
    /// Control, Alt (Option) or Meta (Command), as any other key does something in every app; a function key (F1 and up)
    /// may be alone or with Shift only.
    /// </summary>
    /// <exception cref="ArgumentException">It can't.</exception>
    public static void Check(MenuShortcut shortcut)
    {
        var key = shortcut.Key;
        if (key is Key.Unidentified or (>= Key.ShiftLeft and <= Key.Fn) or Key.NumLock)
            throw new ArgumentException($"{key} can't be the key of a global shortcut.", nameof(shortcut));
        const KeyModifiers Commanding = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;
        if ((shortcut.Modifiers & Commanding) == 0 && key is not (>= Key.F1 and <= Key.F24))
            throw new ArgumentException($"A global shortcut of {key} needs Control, Alt or Meta held: without them the key does something in every app.", nameof(shortcut));
    }
}
