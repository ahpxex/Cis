namespace Cis.Platform.Headless;

public sealed partial class HeadlessPlatform
{
    private TaskCompletionSource<AlertResult>? _alert;
    private HeadlessColorPanel? _colorPanel;
    private HeadlessFontPanel? _fontPanel;
    private HeadlessAboutPanel? _aboutPanel;

    /// <summary>
    /// The app's alert up now (<see cref="IPlatform.ShowAlertAsync"/>), or null: answer it with <see cref="AnswerAlert"/>
    /// or <see cref="CancelAlert"/>. While it is up no view has the keyboard or takes input.
    /// </summary>
    public AlertOptions? AlertRequest { get; private set; }

    /// <inheritdoc/>
    public bool HasAlerts => Options.HasAlerts;

    /// <inheritdoc/>
    public Task<AlertResult> ShowAlertAsync(AlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Dispatcher.VerifyAccess();
        if (!Options.HasAlerts) throw new NotSupportedException("The platform has no message box (HeadlessOptions.HasAlerts is false).");
        if (_alert is not null) throw new InvalidOperationException("The app's alert is up already.");
        _alert = new TaskCompletionSource<AlertResult>();
        AlertRequest = options;
        foreach (var view in _views) view.UpdateFocus();
        return _alert.Task;
    }

    /// <summary>Presses the button at <paramref name="button"/> of the app's alert, as the user would; the task completes in posted work.</summary>
    /// <exception cref="InvalidOperationException">No alert is up, the button isn't one of its, or there is no check box to check.</exception>
    public void AnswerAlert(int button, bool suppressed = false)
    {
        var request = AlertRequest ?? throw new InvalidOperationException("The app has no alert up.");
        if ((uint)button >= (uint)request.Buttons.Count)
            throw new InvalidOperationException($"The alert has {request.Buttons.Count} buttons ({string.Join(", ", request.Buttons.Select(b => b.Text))}), not one at {button}.");
        if (suppressed && request.SuppressionText is null) throw new InvalidOperationException("The alert has no suppression check box to check.");
        using var app = EnterAppCode();
        var alert = _alert!;
        _alert = null;
        AlertRequest = null;
        Dispatcher.Post(() => alert.SetResult(new AlertResult(button, suppressed)));
        foreach (var view in _views) view.UpdateFocus();
    }

    /// <summary>Cancels the app's alert with its cancel button, as Escape does.</summary>
    /// <exception cref="InvalidOperationException">No alert is up, or it has no cancel button.</exception>
    public void CancelAlert()
    {
        var request = AlertRequest ?? throw new InvalidOperationException("The app has no alert up.");
        var cancel = request.Buttons.ToList().FindIndex(b => b.IsCancel);
        if (cancel < 0) throw new InvalidOperationException("The alert up has no cancel button: Escape does nothing.");
        AnswerAlert(cancel);
    }

    /// <summary>The color panel, kept in memory; null without <see cref="HeadlessOptions.HasSystemPanels"/>.</summary>
    public HeadlessColorPanel? ColorPanel => Options.HasSystemPanels ? _colorPanel ??= new HeadlessColorPanel(this) : null;

    IColorPanel? IPlatform.ColorPanel => ColorPanel;

    /// <summary>The font panel, kept in memory; null without <see cref="HeadlessOptions.HasSystemPanels"/>.</summary>
    public HeadlessFontPanel? FontPanel => Options.HasSystemPanels ? _fontPanel ??= new HeadlessFontPanel(this) : null;

    IFontPanel? IPlatform.FontPanel => FontPanel;

    /// <summary>The about panel, kept in memory; null without <see cref="HeadlessOptions.HasSystemPanels"/>.</summary>
    public HeadlessAboutPanel? AboutPanel => Options.HasSystemPanels ? _aboutPanel ??= new HeadlessAboutPanel(this) : null;

    IAboutPanel? IPlatform.AboutPanel => AboutPanel;

    /// <inheritdoc/>
    public AppIdentity Identity => Options.Identity;
}

/// <summary>The about panel of a <see cref="HeadlessPlatform"/> (<see cref="IAboutPanel"/>), kept in memory.</summary>
public sealed class HeadlessAboutPanel : IAboutPanel
{
    private readonly HeadlessPlatform _platform;

    internal HeadlessAboutPanel(HeadlessPlatform platform) => _platform = platform;

    /// <inheritdoc/>
    public AboutInfo Info
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            field = value;
        }
    } = new();

    /// <summary>What the panel shows while it is open, as <see cref="Info"/> was when it opened; null while it is closed.</summary>
    public AboutInfo? Shown { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Also how a test chooses the system's own About command, which opens the panel without asking the app.</remarks>
    public void Show()
    {
        _platform.Dispatcher.VerifyAccess();
        Shown = Info;
    }

    /// <summary>Closes the panel, as the user does.</summary>
    public void Close() => Shown = null;
}

/// <summary>
/// A panel of the system's that tells the app each value the user picks (<see cref="IColorPanel"/>,
/// <see cref="IFontPanel"/>), kept in memory: a test picks values as the user would.
/// </summary>
public abstract class HeadlessPanel<T>
{
    private readonly HeadlessPlatform _platform;
    private Action<T>? _changed;
    private Action? _closed;

    private protected HeadlessPanel(HeadlessPlatform platform) => _platform = platform;

    /// <summary>Whether the panel is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>What the panel shows now: what it was opened on, then each value picked.</summary>
    public T? Value { get; private set; }

    /// <summary>How many times the panel was opened or turned to another caller.</summary>
    public int Shown { get; private set; }

    private protected void Open(T value, Action<T> changed, Action? closed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        _platform.Dispatcher.VerifyAccess();
        // Shown for another: the one before hears the panel is no longer its.
        var before = _closed;
        _changed = changed;
        _closed = closed;
        Value = value;
        IsOpen = true;
        Shown++;
        before?.Invoke();
    }

    /// <summary>Picks <paramref name="value"/> in the panel, as the user would: the app hears it at once.</summary>
    /// <exception cref="InvalidOperationException">The panel isn't open.</exception>
    public void Pick(T value)
    {
        if (!IsOpen) throw new InvalidOperationException("The panel isn't open: nothing can be picked in it.");
        using var app = _platform.EnterAppCode();
        Value = value;
        _changed!(value);
    }

    /// <summary>Closes the panel, as the user does with its close button, or the app with <c>Close</c>.</summary>
    public void Close()
    {
        _platform.Dispatcher.VerifyAccess();
        if (!IsOpen) return;
        using var app = _platform.EnterAppCode();
        IsOpen = false;
        var closed = _closed;
        _changed = null;
        _closed = null;
        closed?.Invoke();
    }
}

/// <summary>The color panel of a <see cref="HeadlessPlatform"/>.</summary>
public sealed class HeadlessColorPanel : HeadlessPanel<Color>, IColorPanel
{
    internal HeadlessColorPanel(HeadlessPlatform platform) : base(platform)
    {
    }

    /// <summary>Whether the panel lets the user pick opacity, as the app asked.</summary>
    public bool ShowsAlpha { get; private set; }

    public void Show(Color color, bool showsAlpha, Action<Color> changed, Action? closed = null)
    {
        ShowsAlpha = showsAlpha;
        Open(showsAlpha ? color : color with { A = 1 }, changed, closed);
    }

    /// <inheritdoc cref="HeadlessPanel{T}.Pick"/>
    /// <remarks>Without <see cref="ShowsAlpha"/>, the color comes opaque, as the panel offers no opacity.</remarks>
    public new void Pick(Color color) => base.Pick(ShowsAlpha ? color : color with { A = 1 });
}

/// <summary>The font panel of a <see cref="HeadlessPlatform"/>.</summary>
public sealed class HeadlessFontPanel : HeadlessPanel<FontChoice>, IFontPanel
{
    internal HeadlessFontPanel(HeadlessPlatform platform) : base(platform)
    {
    }

    public void Show(FontChoice font, Action<FontChoice> changed, Action? closed = null) => Open(font, changed, closed);
}
