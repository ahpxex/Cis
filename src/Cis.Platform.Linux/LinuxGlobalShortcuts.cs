using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Global shortcuts through the desktop portal's GlobalShortcuts (<see cref="GlobalShortcutsPortal"/>): KDE Plasma's,
/// GNOME's from 48, Hyprland's.
/// </summary>
/// <remarks>
/// <para>
/// Each registration is a portal session of its own that binds one shortcut, with the shortcut as its preferred
/// trigger (<see cref="TriggerOf"/>). The desktop decides: it may ask the user, who may take another key or refuse, and
/// it says nothing of shortcuts other apps or the system hold. So <see cref="TryRegister"/> answers at once with
/// <see cref="GlobalShortcutStatus.Registered"/>, or <see cref="GlobalShortcutStatus.TakenByThisApp"/> for a shortcut a
/// registration of the app's holds; that the desktop refused it, or ended it later, the registration tells
/// (<see cref="IGlobalShortcut.Ended"/>), and what it bound instead of the trigger asked for is said in the log. A press reaches the
/// app on the UI thread, with the activation token the portal gave for it kept, so a window the app shows for it comes
/// forward.
/// </para>
/// <para>
/// Disposing a registration closes its session; the platform closes them all as the run ends.
/// </para>
/// </remarks>
internal sealed class LinuxGlobalShortcuts : IGlobalShortcuts, IDisposable
{
    private readonly LinuxPlatform _platform;
    private readonly DBusConnection _connection;
    private readonly GlobalShortcutsPortal _portal;
    private readonly List<Registration> _held = [];
    private bool _disposed;

    /// <summary>Global shortcuts through <paramref name="portal"/>, on <paramref name="connection"/>, which this owns.</summary>
    internal LinuxGlobalShortcuts(LinuxPlatform platform, DBusConnection connection, GlobalShortcutsPortal portal)
    {
        _platform = platform;
        _connection = connection;
        _portal = portal;
    }

    /// <summary>The connection the portal is used on, for the tests.</summary>
    internal DBusConnection Connection => _connection;

    /// <summary>Raised when the portal bound a registration (with the trigger it describes) or refused it (null), for the tests.</summary>
    internal event Action<IGlobalShortcut, string?>? Bound;

    public IGlobalShortcut? TryRegister(MenuShortcut shortcut, Action pressed, out GlobalShortcutStatus status, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(pressed);
        _platform.Dispatcher.VerifyAccess();
        GlobalShortcutRules.Check(shortcut);
        var trigger = TriggerOf(shortcut) ?? throw new ArgumentException($"No key of the keyboard is {shortcut.Key} for a global shortcut.", nameof(shortcut));
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var held in _held)
        {
            if (held.Shortcut == shortcut)
            {
                status = GlobalShortcutStatus.TakenByThisApp;
                return null;
            }
        }
        var registration = new Registration(this, shortcut, trigger, pressed, description);
        _held.Add(registration);
        _platform.Dispatcher.Observe(registration.BindAsync());
        status = GlobalShortcutStatus.Registered;
        return registration;
    }

    /// <summary>
    /// <paramref name="shortcut"/> as a trigger of the XDG shortcuts specification, which the portals take: the
    /// modifiers (<c>CTRL</c>, <c>ALT</c>, <c>SHIFT</c>, <c>LOGO</c>) and the key's keysym name, joined by <c>+</c>
    /// (<c>CTRL+ALT+a</c>); null for a key without a keysym of its own.
    /// </summary>
    internal static string? TriggerOf(MenuShortcut shortcut)
    {
        if (KeysymOf(shortcut.Key) is not { } key) return null;
        var trigger = "";
        if ((shortcut.Modifiers & KeyModifiers.Control) != 0) trigger += "CTRL+";
        if ((shortcut.Modifiers & KeyModifiers.Alt) != 0) trigger += "ALT+";
        if ((shortcut.Modifiers & KeyModifiers.Shift) != 0) trigger += "SHIFT+";
        if ((shortcut.Modifiers & KeyModifiers.Meta) != 0) trigger += "LOGO+";
        return trigger + key;
    }

    /// <summary>The keysym's name (as <c>xkb_keysym_from_name</c> reads it) of the key that means <paramref name="key"/>.</summary>
    internal static string? KeysymOf(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('a' + (key - Key.A))).ToString(),
        >= Key.Digit0 and <= Key.Digit9 => ((char)('0' + (key - Key.Digit0))).ToString(),
        >= Key.F1 and <= Key.F24 => "F" + (key - Key.F1 + 1).ToString(CultureInfo.InvariantCulture),
        >= Key.Numpad0 and <= Key.Numpad9 => "KP_" + (key - Key.Numpad0).ToString(CultureInfo.InvariantCulture),
        Key.Minus => "minus",
        Key.Equal => "equal",
        Key.BracketLeft => "bracketleft",
        Key.BracketRight => "bracketright",
        Key.Backslash or Key.IntlBackslash => "backslash",
        Key.Semicolon => "semicolon",
        Key.Quote => "apostrophe",
        Key.Backquote => "grave",
        Key.Comma => "comma",
        Key.Period => "period",
        Key.Slash => "slash",
        Key.IntlYen => "yen",
        Key.IntlRo => "backslash",
        Key.NumpadClear => "Clear",
        Key.Enter => "Return",
        Key.Tab => "Tab",
        Key.Space => "space",
        Key.Backspace => "BackSpace",
        Key.Escape => "Escape",
        Key.Delete => "Delete",
        Key.Insert => "Insert",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "Page_Up",
        Key.PageDown => "Page_Down",
        Key.ArrowLeft => "Left",
        Key.ArrowRight => "Right",
        Key.ArrowUp => "Up",
        Key.ArrowDown => "Down",
        Key.ContextMenu => "Menu",
        Key.NumpadAdd => "KP_Add",
        Key.NumpadSubtract => "KP_Subtract",
        Key.NumpadMultiply => "KP_Multiply",
        Key.NumpadDivide => "KP_Divide",
        Key.NumpadDecimal => "KP_Decimal",
        Key.NumpadEnter => "KP_Enter",
        Key.NumpadEqual => "KP_Equal",
        Key.NumpadComma => "KP_Separator",
        Key.PrintScreen => "Print",
        Key.ScrollLock => "Scroll_Lock",
        Key.Pause => "Pause",
        Key.Help => "Help",
        Key.AudioVolumeUp => "XF86AudioRaiseVolume",
        Key.AudioVolumeDown => "XF86AudioLowerVolume",
        Key.AudioVolumeMute => "XF86AudioMute",
        _ => null,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var registration in _held.ToArray()) registration.Dispose();
        _portal.Dispose();
        _connection.Dispose();
    }

    private sealed class Registration(LinuxGlobalShortcuts owner, MenuShortcut shortcut, string trigger, Action pressed, string? description) : IGlobalShortcut
    {
        private GlobalShortcutsPortal.Session? _session;
        private bool _disposed;

        public MenuShortcut Shortcut => shortcut;

        public event Action? Ended;

        // The same each time the app runs, whatever it registers before: a desktop keeps by it what the user allowed, and
        // the keys they chose instead, and asks again for one it doesn't know.
        private string Id => "shortcut-" + trigger.Replace('+', '-');

        public async Task BindAsync()
        {
            var platform = owner._platform;
            GlobalShortcutsPortal.Session session;
            try
            {
                session = await owner._portal.CreateSessionAsync().ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                if (!_disposed) Refused(e);
                return;
            }
            if (_disposed || platform.Failed)
            {
                session.Dispose();
                return;
            }
            _session = session;
            session.Activated += OnActivated;
            session.Closed += OnClosed;
            string bound;
            try
            {
                // Attached to the window the user is in, if any: a desktop that asks about the shortcut asks there.
                var parent = await platform.Desktop.ActiveParentWindow().ConfigureAwait(true);
                if (_disposed) return;
                bound = await session.BindAsync(Id, string.IsNullOrWhiteSpace(description) ? LinuxApp.Name : description, trigger, parent).ConfigureAwait(true);
            }
            catch (DBusException e)
            {
                if (!_disposed) Refused(e);
                return;
            }
            if (_disposed) return;
            if (bound.Length > 0 && !string.Equals(bound, trigger, StringComparison.OrdinalIgnoreCase))
                Console.Error.WriteLine($"cis: the desktop bound the global shortcut {trigger} as {bound}.");
            owner.Bound?.Invoke(this, bound);
        }

        private void Refused(DBusException e)
        {
            Console.Error.WriteLine($"cis: the global shortcut {trigger} isn't the app's: {e.Message}");
            owner.Bound?.Invoke(this, null);
            End();
        }

        // The desktop gave it up, not the app: over here too, so the app can ask for the shortcut again.
        private void End()
        {
            var ended = Ended;
            Dispose();
            if (!owner._platform.Failed) ended?.Invoke();
        }

        private void OnActivated(string id, string? token)
        {
            var platform = owner._platform;
            if (_disposed || id != Id || platform.Failed) return;
            if (token is not null) platform.KeepActivationToken(token);
            pressed();
            if (!platform.Failed) platform.UseActivationToken();
        }

        private void OnClosed()
        {
            if (_disposed) return;
            Console.Error.WriteLine($"cis: the desktop ended the global shortcut {trigger}.");
            End();
        }

        public void Dispose()
        {
            if (_disposed) return;
            owner._platform.Dispatcher.VerifyAccess();
            _disposed = true;
            owner._held.Remove(this);
            _session?.Dispose();
        }
    }
}
