using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The system's own dialogs and panels: the app's alert, and the color and font panels, which stay open beside the
// app's windows and tell it each pick; the UI draws them where the system has none.
public partial class Application
{
    // The app's alert while the UI draws it (where the system has no message box).
    private DrawnAlert? _drawnAlert;
    // The color and font panels the UI draws where the system has none, made when first shown.
    private DrawnColorPanel? _drawnColorPanel;
    private DrawnAboutWindow? _drawnAbout;
    private AboutInfo? _about;
    private DrawnFontPanel? _drawnFontPanel;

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

    /// <summary>
    /// What the app's About window says of it: its name and version where they differ from what the system knows, who
    /// made it, its page. Set it, before launch or after, for the app's menus to have an About command where the platform
    /// adds none of its own.
    /// </summary>
    /// <remarks>
    /// On macOS the application menu always has one, which says what the bundle knows of the app and what is set here.
    /// Elsewhere (<see cref="IPlatform.AboutPanel"/> null) the menu bar the windows draw has "About" and the app's name
    /// after the app's own commands (<c>ApplicationMenu(...)</c>), once this is set; an app without a menu bar calls
    /// <see cref="ShowAbout"/>.
    /// </remarks>
    public AboutInfo? About
    {
        get => _about;
        set
        {
            _about = value;
            ApplyAbout();
        }
    }

    /// <summary>
    /// Opens the window telling of the app (<see cref="About"/>), or brings it forward: the system's where it has one
    /// (macOS), else one the app draws, with its <see cref="Icon"/>, name and version.
    /// </summary>
    /// <returns>False before launch: nothing is shown.</returns>
    public bool ShowAbout()
    {
        if (_platform is not { } platform) return false;
        if (platform.AboutPanel is { } panel)
        {
            panel.Show();
        }
        else
        {
            (_drawnAbout ??= new DrawnAboutWindow(this)).Show(AboutWithDefaults(platform));
        }
        return true;
    }

    /// <summary>What the About window drawn says: the app's info, what it leaves empty as the system knows it.</summary>
    private AboutInfo AboutWithDefaults(IPlatform platform)
    {
        var info = _about ?? new AboutInfo();
        var identity = platform.Identity;
        return info with
        {
            Name = info.Name.Length > 0 ? info.Name : identity.Name,
            // What follows a plus says which build it is (a commit), not which version.
            Version = info.Version.Length > 0 ? info.Version : identity.Version?.Split('+')[0] ?? "",
        };
    }

    /// <summary>Has the system's panel, or the menus the windows draw, follow <see cref="About"/>.</summary>
    private void ApplyAbout()
    {
        if (_platform is not { } platform) return;
        if (platform.AboutPanel is { } panel) panel.Info = _about ?? new AboutInfo();
        if (_menuBarModel is { } menus)
        {
            menus.About.Text = $"About {AboutWithDefaults(platform).Name}";
            menus.About.IsVisible = _about is not null && platform.AboutPanel is null;
        }
    }

    /// <summary>
    /// The window a panel of the app's own belongs to: the standard one with the keyboard, else the main window, else the
    /// first standard window open; and in <paramref name="keyboard"/> the window that has the keyboard, of any kind.
    /// </summary>
    internal Window? PanelOwner(out Window? keyboard)
    {
        keyboard = null;
        Window? first = null;
        foreach (var window in _windows)
        {
            if (!window.IsOpen) continue;
            if (window.HasFocus) keyboard = window;
            if (window.Kind == WindowKind.Standard) first ??= window;
        }
        return keyboard is { Kind: WindowKind.Standard } ? keyboard
            : MainWindow is { IsOpen: true, Kind: WindowKind.Standard } main ? main
            : first;
    }

    /// <summary>
    /// Whether the app can show a color panel (<see cref="ShowColorPanel(Color, Action{Color}, bool, Action?)"/>): once
    /// it has launched, the system's or one it draws; false before launch.
    /// </summary>
    public bool HasColorPanel => _platform is not null;

    /// <summary>
    /// Whether the app can show a font panel (<see cref="ShowFontPanel(FontChoice, Action{FontChoice}, Action?)"/>):
    /// once it has launched, the system's or one it draws; false before launch.
    /// </summary>
    public bool HasFontPanel => _platform is not null;

    /// <summary>The system's color panel, or where it has none the one the app draws; null before launch.</summary>
    internal IColorPanel? ColorPanel => _platform is null ? null : _platform.ColorPanel ?? (_drawnColorPanel ??= new DrawnColorPanel(this));

    /// <summary>The system's font panel, or where it has none the one the app draws; null before launch.</summary>
    internal IFontPanel? FontPanel => _platform is null ? null : _platform.FontPanel ?? (_drawnFontPanel ??= new DrawnFontPanel(this));

    /// <summary>
    /// Opens the color panel on <paramref name="color"/>, or brings it forward on it: <paramref name="changed"/> hears
    /// each color the user picks, as they pick it, until the panel closes or is shown for another caller, when
    /// <paramref name="closed"/> runs. The panel stays open beside the app's windows, which keep the keyboard.
    /// </summary>
    /// <remarks>
    /// The panel is the system's where it has one (macOS). Elsewhere (<see cref="IPlatform.ColorPanel"/> null) the app
    /// draws it: a <see cref="ColorPicker"/> in a tool window titled "Colors" (<see cref="WindowKind.Utility"/>), which
    /// belongs to the app's window with the keyboard (else its main window) and takes its theme. It keeps the same
    /// contract, and also closes, telling <paramref name="closed"/>, when the window it belongs to closes.
    /// </remarks>
    /// <param name="showsAlpha">Whether the user can pick opacity; without it the colors come opaque.</param>
    /// <returns>False before launch: nothing is shown.</returns>
    public bool ShowColorPanel(Color color, Action<Color> changed, bool showsAlpha = false, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (ColorPanel is not { } panel) return false;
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
    public void CloseColorPanel() => (_platform?.ColorPanel ?? _drawnColorPanel)?.Close();

    /// <summary>
    /// Opens the font panel on <paramref name="font"/>, or brings it forward on it: <paramref name="changed"/> hears
    /// each font the user picks, until the panel closes or is shown for another caller, when <paramref name="closed"/>
    /// runs. The family is the system's name for it: match it to a face with the app's <c>FontLibrary</c>, as for any
    /// other family name.
    /// </summary>
    /// <remarks>
    /// The panel is the system's where it has one (macOS). Elsewhere (<see cref="IPlatform.FontPanel"/> null) the app
    /// draws it: a <see cref="FontPicker"/> over the app's installed fonts in a tool window titled "Fonts"
    /// (<see cref="WindowKind.Utility"/>), which belongs to the app's window with the keyboard (else its main window)
    /// and takes its theme. It keeps the same contract, and also closes, telling <paramref name="closed"/>, when the
    /// window it belongs to closes.
    /// </remarks>
    /// <returns>False before launch: nothing is shown.</returns>
    public bool ShowFontPanel(FontChoice font, Action<FontChoice> changed, Action? closed = null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (FontPanel is not { } panel) return false;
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
    public void CloseFontPanel() => (_platform?.FontPanel ?? _drawnFontPanel)?.Close();
}
