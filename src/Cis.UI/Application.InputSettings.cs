using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The user's settings of how input behaves (IPlatform.InputSettings), which the controls follow: kept as the platform
// last told them, tracked, and each window told when they change.
public partial class Application
{
    private readonly Signal<InputSettings> _inputSettings = new(InputSettings.Default);

    /// <summary>
    /// The user's settings of how input behaves (<see cref="IPlatform.InputSettings"/>): the caret's blink, the drag
    /// threshold, the delays of tooltips and submenus, the repeat of a held button, whether access keys are always
    /// underlined; <see cref="InputSettings.Default"/> before launch. Tracked: what reads it follows the user changing
    /// them. Each window gives them as <see cref="Window.InputSettings"/>.
    /// </summary>
    public InputSettings InputSettings => _inputSettings.Value;

    /// <summary><see cref="InputSettings"/>, untracked: for controls reading them as they act (a press moving, a timer starting, a frame).</summary>
    internal InputSettings InputSettingsNow => _inputSettings.Peek();

    /// <summary>Reads the platform's settings, at launch and when it says they changed: each window is told of a change.</summary>
    private void ReadInputSettings(IPlatform platform)
    {
        var settings = platform.InputSettings;
        if (settings == _inputSettings.Peek()) return;
        _inputSettings.Value = settings;
        foreach (var window in _windows.ToArray()) window.OnInputSettingsChanged();
    }
}
