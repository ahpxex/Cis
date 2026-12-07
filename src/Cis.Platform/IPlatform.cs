namespace Cis.Platform;

/// <summary>
/// The application side of the platform contract, implemented by the UI layer. The platform owns the process
/// lifecycle (on mobile the operating system launches, suspends and kills apps), so it calls in; every call arrives
/// on the UI thread.
/// </summary>
/// <remarks>A platform backend's entry point creates the platform, starts its event loop and calls <see cref="OnLaunched"/>.</remarks>
public interface IApplication
{
    /// <summary>The platform is ready. Create the first view here with <see cref="IPlatform.CreateView"/>.</summary>
    void OnLaunched(IPlatform platform);

    /// <summary>
    /// The app moved to the background. On mobile it may be terminated afterwards without further notice, so persist
    /// state now; rendering stops until <see cref="OnResumed"/>.
    /// </summary>
    void OnSuspended();

    void OnResumed();

    /// <summary>The system is short of memory: release caches that can be rebuilt.</summary>
    void OnLowMemory();
}

/// <summary>Services of the running platform backend.</summary>
public interface IPlatform
{
    /// <summary>
    /// Whether the app can have several views at once (desktop windows). When false (phones), the first view fills
    /// the app's screen and creating another throws <see cref="NotSupportedException"/>.
    /// </summary>
    bool SupportsMultipleViews { get; }

    /// <summary>
    /// Creates a view: a window on desktop, the app's screen on mobile. The handler receives the view's events on the
    /// UI thread until <see cref="IViewHandler.OnClosed"/>.
    /// </summary>
    /// <remarks>
    /// The handler is not called during this method: the view's initial metrics are in <see cref="IPlatformView.Metrics"/>,
    /// and the view requests its first frame itself, so the first <see cref="IViewHandler.OnFrame"/> follows without a
    /// call to <see cref="IPlatformView.RequestFrame"/>.
    /// </remarks>
    IPlatformView CreateView(ViewOptions options, IViewHandler handler);

    IClipboard Clipboard { get; }

    /// <summary>The fonts installed on the system; usable from any thread.</summary>
    ISystemFonts Fonts { get; }
}

/// <summary>Initial settings of a view. Desktop backends apply them to the window; mobile backends ignore them.</summary>
public sealed record ViewOptions
{
    public string Title { get; init; } = "";

    /// <summary>Initial content size in logical units.</summary>
    public Size Size { get; init; } = new(800, 600);
}
