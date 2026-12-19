namespace Cis.Platform.Windows;

/// <summary>The user's settings of how input behaves (<see cref="WinInputSettings"/>), kept as last read, and their changes told.</summary>
public sealed partial class WinPlatform
{
    private InputSettings _inputSettings = InputSettings.Default;

    /// <inheritdoc/>
    /// <remarks>
    /// Read where Windows keeps them (see <see cref="WinInputSettings"/>) as the run starts, and again after each
    /// broadcast of a changed setting (<c>WM_SETTINGCHANGE</c>, whatever it names) and each time the app becomes the
    /// active one: Windows broadcasts the changes of the system parameters, but not one of the caret's blink rate
    /// (<c>SetCaretBlinkTime</c>), which the user changes in another app, Control Panel, so that it has changed by the
    /// time they come back.
    /// </remarks>
    public InputSettings InputSettings
    {
        get
        {
            Dispatcher.VerifyAccess();
            return _inputSettings;
        }
    }

    /// <summary>Reads the settings again: the app is told if they changed.</summary>
    private void UpdateInputSettings()
    {
        var settings = WinInputSettings.Read();
        if (settings == _inputSettings) return;
        _inputSettings = settings;
        Tell(SystemEvent.InputSettingsChanged);
    }
}
