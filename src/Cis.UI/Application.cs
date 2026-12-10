using Cis.Graphics;
using Cis.Platform;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// An app built from windows of elements: it receives the platform's lifecycle and opens its main window once the
/// platform is ready. Run it with the desktop entry point (<c>DesktopApp.Run</c>).
/// </summary>
public class Application : IApplication
{
    private readonly Func<Application, Window>? _createMainWindow;
    private readonly List<Window> _windows = new();
    private IPlatform? _platform;
    private FontLibrary? _fonts;
    private Bitmap? _icon;

    /// <param name="createMainWindow">Builds the window opened at launch; null to open windows in <see cref="OnStarted"/>.</param>
    public Application(Func<Window>? createMainWindow = null)
    {
        if (createMainWindow is not null) _createMainWindow = _ => createMainWindow();
    }

    /// <param name="createMainWindow">
    /// Builds the window opened at launch from the application, which by then has its <see cref="Platform"/> and
    /// <see cref="Dispatcher"/>.
    /// </param>
    public Application(Func<Application, Window> createMainWindow)
    {
        ArgumentNullException.ThrowIfNull(createMainWindow);
        _createMainWindow = createMainWindow;
    }

    /// <summary>The running platform.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public IPlatform Platform => _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>The UI thread's work queue, and the timers on it: the platform's (<see cref="IPlatform.Dispatcher"/>).</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public Dispatcher Dispatcher => Platform.Dispatcher;

    /// <summary>The fonts the app's text is set in: the system's, with its fallback lists.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public FontLibrary Fonts => _fonts ?? throw new InvalidOperationException("The app hasn't launched yet.");

    /// <summary>
    /// The picture the system shows for the app while it runs if the app wasn't installed with an icon of its own: the
    /// Dock and the app switcher on macOS (<see cref="IPlatform.SetApplicationIcon"/>), for an app run outside a bundle
    /// (<c>dotnet run</c>, a bare executable), which would otherwise show a generic icon. Set before launch, it shows
    /// from the start. An app installed with an icon (<see cref="IPlatform.HasInstalledIcon"/>, a bundle's on macOS)
    /// keeps that one, which the system draws as it draws other apps' icons, so the app looks the same running as it
    /// does in Finder and in the Dock before it starts. Null, the default, leaves the installed or generic icon.
    /// </summary>
    /// <remarks>A square picture, drawn as it is to be shown, 512 or 1024 pixels on a side: the system scales it down.</remarks>
    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            if (_platform is { HasInstalledIcon: false }) _platform.SetApplicationIcon(value);
        }
    }

    /// <summary>The window opened at launch, if one was made there.</summary>
    public Window? MainWindow { get; private set; }

    /// <summary>
    /// The app's open windows (those opened with <see cref="Window.Open(Application)"/>), in the order they opened: a
    /// window joins as it opens and leaves once it has closed.
    /// </summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>What a development tool listening to the app is told (see <see cref="IAppWatcher"/>); null while none listens.</summary>
    internal IAppWatcher? Watcher { get; set; }

    internal void OnWindowOpened(Window window)
    {
        _windows.Add(window);
        Watcher?.OnWindowsChanged();
    }

    internal void OnWindowClosed(Window window)
    {
        _windows.Remove(window);
        Watcher?.OnWindowsChanged();
    }

    /// <summary>Takes the platform and opens the main window: override <see cref="OnStarted"/> rather than this.</summary>
    public void OnLaunched(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        _platform = platform;
        _fonts = new FontLibrary(new SystemFontSource(platform.Fonts));
        if (_icon is not null && !platform.HasInstalledIcon) platform.SetApplicationIcon(_icon);
        OnStarted();
    }

    /// <summary>The platform is ready: the default opens the window <c>createMainWindow</c> builds.</summary>
    protected virtual void OnStarted()
    {
        if (_createMainWindow is null) return;
        MainWindow = _createMainWindow(this);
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
