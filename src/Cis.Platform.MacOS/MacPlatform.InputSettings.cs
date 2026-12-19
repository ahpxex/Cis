using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

// The user's settings of how input behaves (MacInputSettings), kept as last read, and their changes told.
public sealed partial class MacPlatform
{
    private InputSettings _inputSettings = InputSettings.Default;

    /// <inheritdoc/>
    /// <remarks>
    /// Read where macOS keeps them (see <see cref="MacInputSettings"/>) as the run starts, again each time the app
    /// becomes the active one, and when the Accessibility setting of the caret's blink changes (its notification). The
    /// user changes the others in System Settings (or with <c>defaults</c> in Terminal), another app, and macOS announces
    /// none of them; they have changed by the time the user comes back, and an app in the background has no caret, tooltip
    /// or press of the user's to follow them with meanwhile.
    /// </remarks>
    public InputSettings InputSettings
    {
        get
        {
            Dispatcher.VerifyAccess();
            return _inputSettings;
        }
    }

    /// <summary>Starts following the settings: read now, and the Accessibility setting's changes heard (the delegate's <c>cisInputSettingsChanged:</c>).</summary>
    private void ObserveInputSettings()
    {
        _inputSettings = MacInputSettings.Read();
        if (MacInputSettings.NonBlinkingChangedNotification is not 0 and var name)
        {
            Msg.SendVoid(DefaultCenter(), Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get("cisInputSettingsChanged:"), name, 0);
        }
    }

    /// <summary>Reads the settings again: the app is told if they changed.</summary>
    private void UpdateInputSettings()
    {
        var settings = MacInputSettings.Read();
        if (settings == _inputSettings) return;
        _inputSettings = settings;
        TellSystem(SystemEvent.InputSettingsChanged);
    }
}
