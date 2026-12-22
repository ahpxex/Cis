using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// Global shortcuts (<see cref="IGlobalShortcuts"/>) as Windows' hot keys: <c>RegisterHotKey</c> to the platform's
/// hidden window, each pressing a <c>WM_HOTKEY</c> with the registration's id, once however long the keys are held
/// (<c>MOD_NOREPEAT</c>).
/// </summary>
/// <remarks>
/// <para>
/// A key that types a character is the key that types it in the layout active as the shortcut is registered
/// (<see cref="KeyCodes.Locate"/>): Control+Alt+Z is at Y's place on a German keyboard. Meta is the Windows key.
/// </para>
/// <para>
/// Windows says only that the keys are held already, not by whom. Its own shortcuts with the Windows key (Win+E,
/// Win+D, Win+L...) are held by Explorer and the logon, which are the system; and Windows reserves the Windows key's
/// shortcuts for itself. So a shortcut with the Windows key that is held is the system's, any other another app's; one
/// with F12 is the system's alone, as Windows keeps F12 for the debugger at all times.
/// </para>
/// </remarks>
internal sealed class WinGlobalShortcuts(WinPlatform platform) : IGlobalShortcuts
{
    private readonly WinPlatform _platform = platform;

    // Ids of the app's hot keys: RegisterHotKey takes 0x0000 to 0xBFFF from an application.
    private const int LastId = 0xBFFF;

    private readonly Dictionary<int, Registration> _registrations = [];
    private int _lastId;

    public IGlobalShortcut? TryRegister(MenuShortcut shortcut, Action pressed, out GlobalShortcutStatus status, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(pressed);
        GlobalShortcutRules.Check(shortcut);
        _platform.Dispatcher.VerifyAccess();
        if (!KeyCodes.Locate(shortcut.Key, GetKeyboardLayout(0), out _, out _, out var virtualKey) || virtualKey == 0)
        {
            throw new ArgumentException($"The keyboard layout has no key for {shortcut.Key}.", nameof(shortcut));
        }
        var modifiers = ModifiersOf(shortcut.Modifiers);
        foreach (var held in _registrations.Values)
        {
            if (held.VirtualKey == virtualKey && held.Modifiers == modifiers)
            {
                status = GlobalShortcutStatus.TakenByThisApp;
                return null;
            }
        }
        if (shortcut.Key == Key.F12)
        {
            status = GlobalShortcutStatus.TakenBySystem;
            return null;
        }
        var id = NextId();
        if (RegisterHotKey(_platform.HiddenWindow, id, modifiers | MOD_NOREPEAT, (uint)virtualKey) == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ERROR_HOTKEY_ALREADY_REGISTERED) throw new InvalidOperationException($"Windows didn't register the hot key {shortcut.Modifiers}+{shortcut.Key} (error {error}).");
            status = (modifiers & MOD_WIN) != 0 ? GlobalShortcutStatus.TakenBySystem : GlobalShortcutStatus.TakenByAnotherApp;
            return null;
        }
        var registration = new Registration(this, shortcut, pressed, id, virtualKey, modifiers);
        _registrations.Add(id, registration);
        status = GlobalShortcutStatus.Registered;
        return registration;
    }

    /// <summary>The hot key's modifiers of <paramref name="modifiers"/>.</summary>
    internal static uint ModifiersOf(KeyModifiers modifiers) =>
        ((modifiers & KeyModifiers.Meta) != 0 ? MOD_WIN : 0) |
        ((modifiers & KeyModifiers.Shift) != 0 ? MOD_SHIFT : 0) |
        ((modifiers & KeyModifiers.Alt) != 0 ? MOD_ALT : 0) |
        ((modifiers & KeyModifiers.Control) != 0 ? MOD_CONTROL : 0);

    /// <summary>The id <paramref name="shortcut"/>, one of this app's, is registered with: the tests send its message.</summary>
    internal static int IdOf(IGlobalShortcut shortcut) => ((Registration)shortcut).Id;

    /// <summary>A free id, the ids going round past the last.</summary>
    private int NextId()
    {
        do
        {
            _lastId = _lastId == LastId ? 1 : _lastId + 1;
        }
        while (_registrations.ContainsKey(_lastId));
        return _lastId;
    }

    /// <summary>A hot key was pressed (<c>WM_HOTKEY</c>, to the hidden window): its registration's action runs, unless the app failed.</summary>
    internal void Pressed(int id)
    {
        if (_registrations.TryGetValue(id, out var registration) && !_platform.Failed) registration.Pressed();
    }

    /// <summary>Gives every hot key up, as the run ends (the hidden window goes with it).</summary>
    internal void ReleaseAll()
    {
        foreach (var registration in _registrations.Values.ToArray()) registration.Dispose();
    }

    private sealed class Registration(WinGlobalShortcuts owner, MenuShortcut shortcut, Action pressed, int id, int virtualKey, uint modifiers) : IGlobalShortcut
    {
        private bool _disposed;

        public MenuShortcut Shortcut => shortcut;

        public Action Pressed => pressed;

        // The system takes no shortcut back that it gave.
        public event Action? Ended
        {
            add { }
            remove { }
        }

        public int Id => id;

        public int VirtualKey => virtualKey;

        public uint Modifiers => modifiers;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._registrations.Remove(id);
            _ = UnregisterHotKey(owner._platform.HiddenWindow, id);
        }
    }
}
