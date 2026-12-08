using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// An app built from windows of elements: it receives the platform's lifecycle and opens its main window once the
/// platform is ready. Run it with the desktop entry point (<c>DesktopApp.Run</c>).
/// </summary>
public class Application : IApplication
{
    private readonly Func<Window>? _createMainWindow;
    private IPlatform? _platform;
    private FontLibrary? _fonts;

    /// <param name="createMainWindow">Builds the window opened at launch; null to open windows in <see cref="OnStarted"/>.</param>
    public Application(Func<Window>? createMainWindow = null)
    {
        _createMainWindow = createMainWindow;
    }

    /// <summary>The running platform.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public IPlatform Platform => _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>The fonts the app's text is set in: the system's, with its fallback lists.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public FontLibrary Fonts => _fonts ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>The window opened at launch, if one was made there.</summary>
    public Window? MainWindow { get; private set; }

    /// <summary>Takes the platform and opens the main window: override <see cref="OnStarted"/> rather than this.</summary>
    public void OnLaunched(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        _platform = platform;
        _fonts = new FontLibrary(new SystemFontSource(platform.Fonts));
        OnStarted();
    }

    /// <summary>The platform is ready: the default opens the window <c>createMainWindow</c> builds.</summary>
    protected virtual void OnStarted()
    {
        if (_createMainWindow is null) return;
        MainWindow = _createMainWindow();
        MainWindow.Open(this);
    }

    /// <inheritdoc/>
    public virtual void OnSuspended()
    {
    }

    /// <inheritdoc/>
    public virtual void OnResumed()
    {
    }

    /// <inheritdoc/>
    public virtual void OnLowMemory()
    {
    }

    /// <inheritdoc/>
    public virtual void OnUnhandledException(Exception exception)
    {
    }
}
