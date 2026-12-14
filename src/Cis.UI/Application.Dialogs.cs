using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The system's own dialogs and panels: the app's alert, and the color and font panels, which stay open beside the
// app's windows and tell it each pick.
public partial class Application
{
    /// <summary>
    /// Asks the user with the system's alert, not attached to any window (for one about a window, use
    /// <see cref="Window.ShowAlertAsync"/>): which button they pressed, and whether they checked the suppression check
    /// box (<see cref="AlertOptions.SuppressionText"/>). No window takes input until it is answered.
    /// </summary>
    /// <remarks>
    /// The alert has the system's look, and its order of buttons: the first is the default (Return presses it), a
    /// cancel button answers Escape. For a question inside a window, styled as the app, use <c>Dialog</c> or
    /// <c>Confirm</c>.
    /// </remarks>
    /// <exception cref="ArgumentException">The options say nothing, or have no button or two cancel buttons.</exception>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or its alert is up already.</exception>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options) =>
        (_platform ?? throw new InvalidOperationException("The app hasn't launched yet.")).ShowAlertAsync(options);

    /// <summary>Whether the system has a color panel (<see cref="ShowColorPanel(Color, Action{Color}, bool, Action?)"/>); false before launch.</summary>
    public bool HasColorPanel => _platform?.ColorPanel is not null;

    /// <summary>Whether the system has a font panel (<see cref="ShowFontPanel(FontChoice, Action{FontChoice}, Action?)"/>); false before launch.</summary>
    public bool HasFontPanel => _platform?.FontPanel is not null;

    /// <summary>
    /// Opens the system's color panel on <paramref name="color"/>, or brings it forward on it: <paramref name="changed"/>
    /// hears each color the user picks, as they pick it, until the panel closes or is shown for another caller, when
    /// <paramref name="closed"/> runs. The panel stays open beside the app's windows, which keep the keyboard.
    /// </summary>
    /// <param name="showsAlpha">Whether the user can pick opacity; without it the colors come opaque.</param>
    /// <returns>False where the system has no color panel, or before launch: nothing is shown.</returns>
    public bool ShowColorPanel(Color color, Action<Color> changed, bool showsAlpha = false, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (_platform?.ColorPanel is not { } panel) return false;
        panel.Show(color, showsAlpha, changed, closed);
        return true;
    }

    /// <summary>
    /// Opens the color panel on the value of <paramref name="color"/>, setting the signal to each color the user picks
    /// (<see cref="ShowColorPanel(Color, Action{Color}, bool, Action?)"/>).
    /// </summary>
    public bool ShowColorPanel(Signal<Color> color, bool showsAlpha = false, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(color);
        return ShowColorPanel(color.Peek(), c => color.Value = c, showsAlpha, closed);
    }

    /// <summary>Closes the color panel; whoever showed it last hears it closed. Nothing happens when it isn't open.</summary>
    public void CloseColorPanel() => _platform?.ColorPanel?.Close();

    /// <summary>
    /// Opens the system's font panel on <paramref name="font"/>, or brings it forward on it: <paramref name="changed"/>
    /// hears each font the user picks, until the panel closes or is shown for another caller, when
    /// <paramref name="closed"/> runs. The family is the system's name for it: match it to a face with the app's
    /// <c>FontLibrary</c>, as for any other family name.
    /// </summary>
    /// <returns>False where the system has no font panel, or before launch: nothing is shown.</returns>
    public bool ShowFontPanel(FontChoice font, Action<FontChoice> changed, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (_platform?.FontPanel is not { } panel) return false;
        panel.Show(font, changed, closed);
        return true;
    }

    /// <summary>
    /// Opens the font panel on the value of <paramref name="font"/>, setting the signal to each font the user picks
    /// (<see cref="ShowFontPanel(FontChoice, Action{FontChoice}, Action?)"/>).
    /// </summary>
    public bool ShowFontPanel(Signal<FontChoice> font, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        return ShowFontPanel(font.Peek(), f => font.Value = f, closed);
    }

    /// <summary>Closes the font panel; whoever showed it last hears it closed. Nothing happens when it isn't open.</summary>
    public void CloseFontPanel() => _platform?.FontPanel?.Close();
}
