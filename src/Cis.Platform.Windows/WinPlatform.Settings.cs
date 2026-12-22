using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The settings of the user's that views follow (<see cref="WinSettings"/>), kept as last read, and their changes told.</summary>
public sealed partial class WinPlatform
{
    private WinSettings? _settings;
    private Action? _scrollBarSettingChanged;
    private Action? _textScaleSettingChanged;
    private float _textScale = 1;
    private ColorScheme _colorScheme;
    private bool _reducesMotion;
    private ScrollBarStyle _scrollBarStyle = ScrollBarStyle.Always;
    private SystemColors? _lightColors;
    private SystemColors? _darkColors;

    /// <summary>The user's light or dark mode, as views report it (<see cref="IPlatformView.ColorScheme"/>).</summary>
    internal ColorScheme ColorScheme => _colorScheme;

    /// <summary>Whether the user turned Animation effects off (<see cref="IPlatformView.ReducesMotion"/>).</summary>
    internal bool ReducesMotion => _reducesMotion;

    /// <summary>How the user has scroll bars shown (<see cref="IPlatformView.ScrollBarStyle"/>).</summary>
    internal ScrollBarStyle ScrollBarStyle => _scrollBarStyle;

    /// <summary>How much larger than standard the user has text, Text size (<see cref="IPlatformView.TextScale"/>).</summary>
    internal float TextScale => _textScale;

    /// <inheritdoc/>
    /// <remarks>The shades of the user's accent color Windows' own controls use in each mode (see <see cref="WinSettings"/>).</remarks>
    public SystemColors? GetSystemColors(ColorScheme scheme)
    {
        Dispatcher.VerifyAccess();
        return scheme == ColorScheme.Dark ? _darkColors : _lightColors;
    }

    /// <summary>Reads the settings as the run starts, and starts hearing of their changes.</summary>
    private void StartSettings()
    {
        _scrollBarSettingChanged = OnScrollBarSettingChanged;
        _textScaleSettingChanged = OnTextScaleSettingChanged;
        // Told on threads other than the UI thread: the settings are read again on the UI thread.
        _settings = new WinSettings(() => _dispatcher?.Post(_scrollBarSettingChanged), () => _dispatcher?.Post(_textScaleSettingChanged));
        _colorScheme = _settings.ColorScheme;
        _lightColors = _settings.GetColors(ColorScheme.Light);
        _darkColors = _settings.GetColors(ColorScheme.Dark);
        _reducesMotion = WinSettings.ReducesMotion;
        _scrollBarStyle = _settings.ScrollBarStyle;
        _textScale = _settings.TextScale;
        StartContrast();
        _inputSettings = WinInputSettings.Read();
    }

    private void StopSettings()
    {
        _settings?.Stop();
        _settings = null;
    }

    /// <summary>
    /// Windows broadcast that a setting changed (<c>WM_SETTINGCHANGE</c>, to the platform's hidden window):
    /// <paramref name="action"/> the <c>SPI_SET…</c> action of a system parameter, or <paramref name="area"/> the name of
    /// what else changed.
    /// </summary>
    private unsafe void OnSettingChange(nuint action, nint area)
    {
        if (Failed || _settings is null) return;
        // Whichever setting changed: reading them all again is cheap, and tells only a change.
        UpdateInputSettings();
        if (Failed) return;
        if (action == SPI_SETCLIENTAREAANIMATION) UpdateReducesMotion();
        if (action == SPI_SETHIGHCONTRAST) UpdateContrast();
        // The group policy was applied, which may have turned Windows Hello on or off.
        if (area != 0 && MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)area).SequenceEqual("Policy")) _ = _userAuthentication?.Refresh();
        if (area != 0 && MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)area).SequenceEqual("ImmersiveColorSet"))
        {
            UpdateColors();
            if (!Failed) OnTaskbarThemeChanged();
        }
    }

    /// <summary>The user's mode or accent color may have changed: what did is told, views first.</summary>
    private void UpdateColors()
    {
        var scheme = _settings!.ColorScheme;
        var light = _settings.GetColors(ColorScheme.Light);
        var dark = _settings.GetColors(ColorScheme.Dark);
        var colorsChanged = light != _lightColors || dark != _darkColors;
        _lightColors = light;
        _darkColors = dark;
        if (scheme != _colorScheme)
        {
            _colorScheme = scheme;
            foreach (var view in _views.ToArray())
            {
                if (Failed) return;
                view.OnSystemColorSchemeChanged(scheme);
            }
        }
        if (colorsChanged && !Failed) _application.OnSystemEvent(SystemEvent.ColorsChanged);
    }

    private void UpdateReducesMotion()
    {
        var reduces = WinSettings.ReducesMotion;
        if (reduces == _reducesMotion) return;
        _reducesMotion = reduces;
        foreach (var view in _views.ToArray())
        {
            if (Failed) return;
            view.OnSystemReducesMotionChanged(reduces);
        }
    }

    /// <summary>The scroll bar setting's key changed: watched again, and the setting read.</summary>
    private void OnScrollBarSettingChanged()
    {
        if (Failed || _settings is null) return;
        _settings.WatchScrollBars();
        var style = _settings.ScrollBarStyle;
        if (style == _scrollBarStyle) return;
        _scrollBarStyle = style;
        foreach (var view in _views.ToArray())
        {
            if (Failed) return;
            view.OnSystemScrollBarStyleChanged(style);
        }
    }

    /// <summary>The user changed the text size (<c>TextScaleFactorChanged</c>, posted here): read again, and told to the views if it differs.</summary>
    private void OnTextScaleSettingChanged()
    {
        if (Failed || _settings is null) return;
        var scale = _settings.TextScale;
        if (scale == _textScale) return;
        _textScale = scale;
        foreach (var view in _views.ToArray())
        {
            if (Failed) return;
            view.OnSystemTextScaleChanged(scale);
        }
    }
}
