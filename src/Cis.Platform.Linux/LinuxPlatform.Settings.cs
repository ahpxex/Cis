using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The session bus, and the user's settings read through the desktop portal on it (<see cref="LinuxSettings"/>), kept as
/// last read and their changes told.
/// </summary>
/// <remarks>
/// <para>
/// The bus is connected as the run starts, its messages delivered on the UI thread. The application is launched once
/// the settings are read, so its first windows open in the user's light or dark and at their text size, or after
/// <see cref="s_settingsWait"/> at the most (a portal the bus has to start may take longer; its settings are then told
/// as changes when they come). Without a session bus or a portal the defaults stand
/// (<see cref="LinuxSettings.Default"/>), and the app runs as well.
/// </para>
/// <para>
/// A change the portal signals is read into the settings again; only what differs is told: each view the scheme,
/// contrast, motion, text size or scroll bars it reports, the application a new accent color
/// (<see cref="SystemEvent.ColorsChanged"/>) or caret blink (<see cref="SystemEvent.InputSettingsChanged"/>).
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    private static readonly TimeSpan s_settingsWait = TimeSpan.FromSeconds(1);

    private DBusConnection? _sessionBus;
    private PortalSettings? _portalSettings;
    private LinuxSettings _settings = LinuxSettings.Default;
    private InputSettings _inputSettings = InputSettings.Default;

    /// <summary>The session bus, its messages delivered on the UI thread; null without one, or before it is connected.</summary>
    internal DBusConnection? SessionBus => _sessionBus;

    /// <summary>The settings as last read.</summary>
    internal LinuxSettings Settings => _settings;

    /// <summary>The user's light or dark appearance, which the views report.</summary>
    internal ColorScheme ColorScheme => _settings.ColorScheme;

    /// <inheritdoc/>
    /// <remarks>The user's accent color, where the desktop gives one (<see cref="LinuxSettings"/>).</remarks>
    public SystemColors? GetSystemColors(ColorScheme scheme)
    {
        _dispatcher?.VerifyAccess();
        return _settings.GetSystemColors(scheme);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The caret's blink and whether the middle button pastes as the desktop says (<see cref="LinuxSettings"/>), key repeat as the compositor
    /// gives it to the keyboard; the rest is <see cref="InputSettings.Default"/>.
    /// </remarks>
    public InputSettings InputSettings
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _inputSettings;
        }
    }

    /// <summary>Connects the session bus and reads the settings, then launches the application (see the remarks).</summary>
    private async Task StartSessionAsync()
    {
        var connecting = _dispatcher!.Observe(ConnectSessionAndShellAsync());
        await Task.WhenAny(Task.WhenAll(connecting, ServicesAsync), Task.Delay(s_settingsWait)).ConfigureAwait(true);
        if (Failed || _stopping) return;
        OnLaunched();
    }

    /// <summary>Connects the bus and opens the portal's settings; what fails leaves the defaults, said once in the log.</summary>
    private async Task ConnectSessionAsync()
    {
        try
        {
            var bus = await DBusConnection.ConnectSessionBusAsync(new DBusConnectionOptions { Context = SynchronizationContext.Current }).ConfigureAwait(true);
            if (_stopping)
            {
                bus.Dispose();
                return;
            }
            _sessionBus = bus;
            StartAccessibility(bus);
            await RegisterWithPortalAsync(bus).ConfigureAwait(true);
            if (_stopping) return;
            ProbeServices(bus);
            var settings = await PortalSettings.OpenAsync(bus, LinuxSettings.Namespaces).ConfigureAwait(true);
            if (_stopping)
            {
                settings.Dispose();
                return;
            }
            _portalSettings = settings;
            if (!settings.IsAvailable) return;
            settings.Changed += OnSettingChanged;
            UpdateSettings();
        }
        catch (DBusException e)
        {
            Log("The desktop's settings can't be read, so the defaults stand", e);
        }
        finally
        {
            // Without a bus there is nothing to read of what it offers.
            if (_sessionBus is null) _services.TrySetResult(DesktopServices.None);
        }
    }

    private void StopSession()
    {
        StopAccessibility();
        StopDesktopServices();
        StopShell();
        _portalSettings?.Dispose();
        _portalSettings = null;
        _sessionBus?.Dispose();
        _sessionBus = null;
    }

    private void OnSettingChanged(string @namespace, string key, DBusValue value)
    {
        if (Failed || _stopping) return;
        UpdateSettings();
    }

    /// <summary>Reads the settings again and tells what changed (see the remarks).</summary>
    private void UpdateSettings()
    {
        if (_portalSettings is not { } portal) return;
        var settings = LinuxSettings.Read(portal.TryGetValue);
        var old = _settings;
        if (settings == old) return;
        _settings = settings;
        if (settings.CursorTheme != old.CursorTheme || settings.CursorSize != old.CursorSize) _wayland?.ConfigureCursorTheme(settings.CursorTheme, settings.CursorSize);
        foreach (var view in _views.ToArray())
        {
            if (Failed) return;
            view.OnSettingsChanged(old, settings);
        }
        // Read before the launch, it is what the application starts with: nothing to tell it.
        if (settings.Accent != old.Accent && _launched && !Failed) _application.OnSystemEvent(SystemEvent.ColorsChanged);
        if (Failed) return;
        UpdateInputSettings();
    }

    /// <summary>The input settings from the desktop's and the keyboard's: the application is told when they changed.</summary>
    internal void UpdateInputSettings()
    {
        var input = InputSettings.Default with { CaretBlink = _settings.CaretBlink, PastesPrimarySelection = _settings.PastesPrimarySelection };
        if (_wayland?.KeyRepeat is { } repeat)
        {
            input = repeat.Interval is { } interval
                ? input with { RepeatDelay = repeat.Delay, RepeatInterval = interval }
                : input with { RepeatDelay = repeat.Delay };
        }
        if (input == _inputSettings) return;
        _inputSettings = input;
        if (_launched && !Failed) _application.OnSystemEvent(SystemEvent.InputSettingsChanged);
    }
}
