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

    /// <summary>
    /// The developer tools the user opens from any of the app's windows with their shortcut
    /// (<see cref="DeveloperToolsShortcut"/>), which the windows take before their elements while this is set; null,
    /// the default, leaves the shortcut to the elements. <c>DesktopApp.Run</c> sets it in a development build of an
    /// app that allows automation, to tools that inspect the app from a process of their own.
    /// </summary>
    public IDeveloperTools? DeveloperTools { get; set; }

    /// <summary>The window opened at launch, if one was made there.</summary>
    public Window? MainWindow { get; private set; }

    /// <summary>
    /// The app's open windows (those opened with <see cref="Window.Open(Application)"/>), in the order they opened: a
    /// window joins as it opens and leaves once it has closed.
    /// </summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>The UI thread's dispatcher once the app launched; null before.</summary>
    internal Dispatcher? LaunchedDispatcher => _platform?.Dispatcher;

    /// <summary>
    /// Opens <paramref name="url"/> in the app the system has for it, a browser for a web address
    /// (<see cref="IPlatform.OpenUrl"/>); false when the system has nothing to open it with.
    /// </summary>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public bool OpenUrl(Uri url) => Platform.OpenUrl(url);

    /// <summary>How many times hot reload rebuilt the app (<see cref="Reload"/>).</summary>
    internal int Reloads { get; private set; }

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
        HotReload.Register(this);
        OnStarted();
    }

    /// <summary>
    /// Hot reload changed the code of <paramref name="types"/> (none listed: unknown): each open window made with a
    /// content block builds its content again (<see cref="Window.Reload"/>). On the UI thread. A window whose block now
    /// throws keeps what it showed, and the failure is written to the standard error, where <c>dotnet watch</c> shows
    /// it, rather than ending the app over code that is still being written.
    /// </summary>
    internal void Reload(IReadOnlyList<Type> types)
    {
        var windows = _windows.ToArray();
        var reloads = new WindowReload[windows.Length];
        for (var i = 0; i < windows.Length; i++)
        {
            reloads[i] = windows[i].Reload();
            if (reloads[i].Error is { } error)
            {
                Console.Error.WriteLine($"Cis hot reload: window \"{windows[i].Title}\" couldn't build its content again, and shows what it showed: {error}");
            }
        }
        Reloads++;
        Watcher?.OnReloaded(new ReloadReport(Reloads, types, reloads));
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
    public virtual void OnExiting()
    {
    }

    /// <inheritdoc/>
    public virtual void OnUnhandledException(Exception exception)
    {
    }

    /// <summary>
    /// The platform tells of the failure: development tools hear of it first (an automation server shows it with the
    /// app's console output), then <see cref="OnUnhandledException"/>.
    /// </summary>
    void IApplication.OnUnhandledException(Exception exception)
    {
        Failed?.Invoke(exception);
        OnUnhandledException(exception);
    }

    /// <summary>
    /// The user responded to one of the app's notifications (<see cref="IApplication.OnNotificationResponse"/>): the
    /// app has nothing that posts them yet, so there is nothing to tell.
    /// </summary>
    void IApplication.OnNotificationResponse(NotificationResponse response)
    {
    }

    /// <summary>The app failed (see <see cref="IApplication.OnUnhandledException"/>); raised on the thread the platform tells it on.</summary>
    internal event Action<Exception>? Failed;
}
