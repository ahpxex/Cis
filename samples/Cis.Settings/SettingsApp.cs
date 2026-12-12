using Cis.Graphics;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Settings;

/// <summary>
/// The settings app: one window over the preferences, which are written to <paramref name="storage"/> (if any) half a
/// second after they last changed and when the window closes, timed on the platform's dispatcher (so on a test
/// platform, on the clock the test moves).
/// </summary>
public sealed class SettingsApp(Preferences preferences, PreferencesStorage? storage = null)
    : Application(app => CreateWindow(app, preferences, storage))
{
    /// <summary>How long after the last change the settings are written.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);

    public SettingsApp()
        : this(new Preferences())
    {
    }

    public Preferences Preferences => preferences;

    /// <summary>The section shown; kept outside the window's content, so it stays when hot reload builds it again.</summary>
    public Signal<Section> Section { get; } = new(Settings.Section.General);

    protected override void OnStarted()
    {
        Icon = LoadIcon();
        base.OnStarted();
    }

    private static Window CreateWindow(Application app, Preferences preferences, PreferencesStorage? storage)
    {
        var saver = storage is null ? null : new Saver(preferences, storage, SaveDelay, app.Dispatcher);
        return SettingsWindow.Create(preferences, ((SettingsApp)app).Section, onClosed: () => saver?.Dispose());
    }

    /// <summary>
    /// The app's icon as it shows while it runs: <c>Assets/AppIcon.png</c>, built into the app. <c>Cis.Generators
    /// app-icons</c> draws it, and the <c>.icns</c> beside it that a bundle carries.
    /// </summary>
    private static Bitmap LoadIcon()
    {
        using var stream = typeof(SettingsApp).Assembly.GetManifestResourceStream("AppIcon.png")
            ?? throw new InvalidOperationException("The app's icon isn't built into it (Assets/AppIcon.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return PngDecoder.Decode(png);
    }
}
