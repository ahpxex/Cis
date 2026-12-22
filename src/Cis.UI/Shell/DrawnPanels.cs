using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The app's color or font panel where the system has none (<see cref="IPlatform.ColorPanel"/> or
/// <see cref="IPlatform.FontPanel"/> null, as on Windows and Linux): the picker in a tool window of the app's own, kept
/// to the system panel's contract.
/// </summary>
/// <remarks>
/// <para>
/// There is one per app. Shown while it is open, it turns to the new value and caller: the previous caller hears it
/// closed (after the new one took its place, so it may show it again from there). The caller hears each value the
/// user picks as they pick it, and not the ones it shows; it hears it closed once, when the user closes the window, the
/// app closes the panel, or the window it belongs to closes.
/// </para>
/// <para>
/// The window is a <see cref="WindowKind.Utility"/> one (it floats above the app's windows and doesn't keep the app
/// running), belonging to the app's window with the keyboard, else the main window, else the first standard window
/// open; it takes that window's theme, following it. Opening it leaves the keyboard where it was as far as the platform
/// allows: where the system gives a new window the keyboard as it opens, the window that had it gets it back (where it
/// gives it later, as a Wayland compositor may, the panel keeps it).
/// </para>
/// </remarks>
internal abstract class DrawnPanel<T>
{
    private const float Margin = 16;

    private readonly Application _app;
    private Window? _window;
    private Action<T>? _changed;
    private Action? _closed;
    // While the panel shows the value it was given: what the picker reports then isn't the user's.
    private bool _showing;

    protected DrawnPanel(Application app) => _app = app;

    public bool IsOpen => _window is { IsOpen: true };

    /// <summary>The window's title, as the system's panel would have it.</summary>
    protected abstract string Title { get; }

    /// <summary>Makes the picker for a window being opened, which tells <see cref="Picked"/> of each value it holds.</summary>
    protected abstract Element CreatePicker();

    /// <summary>Has the picker show <paramref name="value"/> (it may tell of it: that isn't passed on).</summary>
    protected abstract void ShowValue(T value);

    /// <summary>The picker holds a new value.</summary>
    protected void Picked(T value)
    {
        if (!_showing) _changed?.Invoke(value);
    }

    protected void Open(T value, Action<T> changed, Action? closed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var before = _closed;
        _changed = changed;
        _closed = closed;
        // A new window is fitted to the picker showing the value (with opacity or without) as it opens.
        (Window Panel, Window? Keyboard)? opening = _window is not { IsOpen: true } ? MakeWindow() : null;
        _showing = true;
        try
        {
            ShowValue(value);
        }
        finally
        {
            _showing = false;
        }
        if (opening is { } made)
        {
            made.Panel.Open(_app);
            if (made.Keyboard is { } keyboard) KeepKeyboard(made.Panel, keyboard);
        }
        else
        {
            // An open one fits it again: the picker may need more room now, or less.
            _window?.FitToContentAgain();
        }
        before?.Invoke();
    }

    public void Close() => _window?.Close();

    /// <summary>Makes the panel's window, not yet open, and finds the window with the keyboard to give it back to.</summary>
    private (Window Panel, Window? Keyboard) MakeWindow()
    {
        Window? keyboard = null;
        foreach (var window in _app.Windows)
        {
            if (window.IsOpen && window.HasFocus) keyboard = window;
        }
        var owner = keyboard is { Kind: WindowKind.Standard } ? keyboard
            : _app.MainWindow is { IsOpen: true, Kind: WindowKind.Standard } main ? main
            : FirstStandardWindow();
        var content = new Box(CreatePicker()) { Padding = new Thickness(Margin) };
        var panel = new Window
        {
            Title = Title,
            Kind = WindowKind.Utility,
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            Abilities = WindowAbilities.Close,
            Content = content,
        };
        // The owner's theme, as it changes; the system's appearance without one.
        if (owner is not null) content.Bind(() => owner.ThemeSource.Value, theme => panel.Theme = theme);
        panel.Closed += () => OnWindowClosed(panel);
        _window = panel;
        return (panel, keyboard);
    }

    private Window? FirstStandardWindow()
    {
        foreach (var window in _app.Windows)
        {
            if (window.IsOpen && window.Kind == WindowKind.Standard) return window;
        }
        return null;
    }

    /// <summary>
    /// Where the system gave the panel the keyboard as it opened (at once, or in work it posted then, as Windows does),
    /// <paramref name="keyboard"/> gets it back: the panel opened beside it, it didn't ask for it. The keyboard the
    /// panel takes later (the user pressing it, or switching to it) it keeps.
    /// </summary>
    private static void KeepKeyboard(Window panel, Window keyboard)
    {
        void GiveBack()
        {
            if (keyboard.IsOpen && !keyboard.HasFocus && panel.IsOpen && panel.HasFocus) keyboard.Activate();
        }
        GiveBack();
        // After what the system posted as the window opened.
        keyboard.Dispatcher.Post(GiveBack);
    }

    private void OnWindowClosed(Window window)
    {
        if (!ReferenceEquals(_window, window)) return;
        _window = null;
        OnPickerGone();
        var closed = _closed;
        _changed = null;
        _closed = null;
        closed?.Invoke();
    }

    /// <summary>The window closed, its picker with it.</summary>
    protected abstract void OnPickerGone();
}

/// <summary>The app's color panel where the system has none: a <see cref="ColorPicker"/> in a window titled "Colors".</summary>
internal sealed class DrawnColorPanel(Application app) : DrawnPanel<Color>(app), IColorPanel
{
    private ColorPicker? _picker;
    private bool _showsAlpha;

    protected override string Title => "Colors";

    /// <summary>The picker while the panel is open.</summary>
    internal ColorPicker? Picker => _picker;

    public void Show(Color color, bool showsAlpha, Action<Color> changed, Action? closed)
    {
        _showsAlpha = showsAlpha;
        Open(color, changed, closed);
    }

    protected override Element CreatePicker()
    {
        var picker = new ColorPicker();
        picker.ColorChanged += Picked;
        _picker = picker;
        return picker;
    }

    protected override void ShowValue(Color value)
    {
        var picker = _picker!;
        picker.ShowsAlpha = _showsAlpha;
        // Without opacity to pick the color shows opaque, as the colors picked then come.
        picker.Color = _showsAlpha ? value : value.WithAlpha(1);
    }

    protected override void OnPickerGone() => _picker = null;
}

/// <summary>The app's font panel where the system has none: a <see cref="FontPicker"/> in a window titled "Fonts".</summary>
internal sealed class DrawnFontPanel(Application app) : DrawnPanel<FontChoice>(app), IFontPanel
{
    private FontPicker? _picker;

    protected override string Title => "Fonts";

    /// <summary>The picker while the panel is open.</summary>
    internal FontPicker? Picker => _picker;

    public void Show(FontChoice font, Action<FontChoice> changed, Action? closed) => Open(font, changed, closed);

    protected override Element CreatePicker()
    {
        var picker = new FontPicker();
        picker.FontChanged += Picked;
        _picker = picker;
        return picker;
    }

    protected override void ShowValue(FontChoice value) => _picker!.Font = value;

    protected override void OnPickerGone() => _picker = null;
}
