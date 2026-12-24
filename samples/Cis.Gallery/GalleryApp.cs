using Cis.Platform;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>The gallery app: one gallery window, optionally driven by a scripted run.</summary>
public sealed class GalleryApp(GalleryRun? run) : Application
{
    public GalleryRun? Run => run;

    /// <summary>What the gallery's window shows, which a scripted run drives too (switching pages and themes).</summary>
    public GalleryState State { get; } = new();

    private string? _pictures;

    /// <summary>
    /// The full path of the app's icon as a file, for a notification to show: made the first time, in a folder of this
    /// run's that only the user can open. It stays until the app exits: on Windows and Linux the system reads a
    /// notification's picture as it shows it, and may again in its list of them.
    /// </summary>
    /// <exception cref="IOException">It can't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">It can't be written.</exception>
    public string NotificationPicture()
    {
        if (_pictures is null)
        {
            var folder = Directory.CreateTempSubdirectory("cis-gallery-").FullName;
            _pictures = folder;
            AppIcon.CopyTo(Path.Combine(folder, "icon.png"));
        }
        return Path.Combine(_pictures, "icon.png");
    }

    public override void OnExiting()
    {
        base.OnExiting();
        if (_pictures is not { } folder) return;
        _pictures = null;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The system is reading it still: it is in the temporary folder, which the system clears.
        }
    }

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        About = new AboutInfo
        {
            Name = "Cis Gallery",
            Credits = "Every control of Cis, the C# framework for native apps, on a page of its own.",
            Copyright = "© 2026 Cis contributors",
            Website = new Uri("https://github.com/ahpxex/Cis"),
        };
        MenuBar = () => GalleryMenus.Bar(State);
        // A scripted run needs its window seen to get frames: above other apps' windows, it keeps going while the
        // machine is in use.
        var window = GalleryWindow.Create(State, topmost: run is not null);
        if (run is not null)
        {
            window.Rendering += _ => run.OnFrame(window);
            window.ShownChanged += run.OnVisibilityChanged;
        }
        window.Open(this);
        run?.OnStarted(this, window);
    }
}
