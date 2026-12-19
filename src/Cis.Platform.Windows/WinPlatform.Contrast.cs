namespace Cis.Platform.Windows;

/// <summary>What the user asks of contrast (<see cref="WinContrast"/>), kept as last read, and its changes told.</summary>
public sealed partial class WinPlatform
{
    private ContrastPreference _contrast;

    /// <summary>Whether a contrast theme is on, and its colors (<see cref="IPlatformView.Contrast"/>).</summary>
    internal ContrastPreference Contrast => _contrast;

    /// <summary>Reads it as the run starts; its changes come with the broadcasts the hidden window gets.</summary>
    private void StartContrast() => _contrast = WinContrast.Read();

    /// <summary>
    /// A contrast theme may have been turned on or off, or another chosen, or the system colors changed
    /// (<c>WM_SETTINGCHANGE</c> with <c>SPI_SETHIGHCONTRAST</c>, <c>WM_SYSCOLORCHANGE</c>, both of which a switch sends):
    /// read again, and told to the views if it differs. A switch sends both, so the second finds nothing new.
    /// </summary>
    private void UpdateContrast()
    {
        if (Failed) return;
        var contrast = WinContrast.Read();
        if (contrast == _contrast) return;
        _contrast = contrast;
        foreach (var view in _views.ToArray())
        {
            if (Failed) return;
            view.OnSystemContrastChanged(contrast);
        }
    }
}
