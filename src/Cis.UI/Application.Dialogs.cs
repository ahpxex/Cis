using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The system's own dialogs and panels: the app's alert, and the color and font panels, which stay open beside the
// app's windows and tell it each pick.
public partial class Application
{
    // The app's alert while the UI draws it (where the system has no message box).
    private DrawnAlert? _drawnAlert;

    /// <summary>
    /// Asks the user with the system's alert, not attached to any window (for one about a window, use
    /// <see cref="Window.ShowAlertAsync"/>): which button they pressed, and whether they checked the suppression check
    /// box (<see cref="AlertOptions.SuppressionText"/>). No window takes input until it is answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The alert has the system's look, and its order of buttons: the first is the default (Return presses it), a
    /// cancel button answers Escape. For a question inside a window, styled as the app, use <c>Dialog</c> or
    /// <c>Confirm</c>.
    /// </para>
    /// <para>
    /// Where the system has no message box (<see cref="IPlatform.HasAlerts"/> false, as on Linux), the app draws it in
    /// a window of its own, as <see cref="Window.ShowAlertAsync"/> does: the one with the keyboard, else the first open
    /// one without a dialog up. The content of the app's other windows open then is inert until it is answered (seen,
    /// but not used), and the answer is -1 when the window it is drawn in closes first.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The options say nothing, or have no button or two cancel buttons.</exception>
    /// <exception cref="InvalidOperationException">
    /// The app hasn't launched yet, or its alert is up already; where it is drawn, the app has no open window with
    /// content and no dialog up to draw it in.
    /// </exception>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var platform = _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");
        if (platform.HasAlerts) return platform.ShowAlertAsync(options);
        options.Validate();
        if (_drawnAlert is not null) throw new InvalidOperationException("The app's alert is up already.");
        var window = _windows.Find(w => w.HasFocus && CanDrawAlert(w)) ?? _windows.Find(CanDrawAlert)
            ?? throw new InvalidOperationException("The system has no message box (IPlatform.HasAlerts is false), and the app has no open window with content and no dialog up to draw its alert in.");
        var alert = window.DrawAlert(options);
        _drawnAlert = alert;
        // The app's other windows take no input until it is answered: their content is inert meanwhile.
        var held = new List<Element>();
        foreach (var other in _windows)
        {
            if (other == window || other.Content is not { IsInert: false } content) continue;
            content.IsInert = true;
            held.Add(content);
        }
        return Answered(alert, held);
    }

    private static bool CanDrawAlert(Window window) => window.IsOpen && window.Content is not null && !window.IsDialogUp;

    private async Task<AlertResult> Answered(DrawnAlert alert, List<Element> held)
    {
        try
        {
            return await alert.Result.ConfigureAwait(true);
        }
        finally
        {
            foreach (var content in held) content.IsInert = false;
            _drawnAlert = null;
        }
    }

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
