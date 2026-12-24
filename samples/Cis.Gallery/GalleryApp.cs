using Cis.Platform;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>The gallery app: one gallery window, optionally driven by a scripted run.</summary>
public sealed class GalleryApp(GalleryRun? run) : Application
{
    public GalleryRun? Run => run;

    /// <summary>What the gallery's window shows, which a scripted run drives too (switching pages and themes).</summary>
    public GalleryState State { get; } = new();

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
