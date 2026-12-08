using Cis.UI;

namespace Cis.Gallery;

/// <summary>The gallery app: one window showing <see cref="GalleryPage"/>, optionally driven by a scripted run.</summary>
public sealed class GalleryApp(GalleryRun? run) : Application
{
    public GalleryRun? Run => run;

    protected override void OnStarted()
    {
        // A scripted run needs its window seen to get frames: above other apps' windows, it keeps going while the
        // machine is in use.
        var window = new Window { Title = "Cis Gallery", InitialSize = new Size(1000, 680), IsTopmost = run is not null };
        var page = new GalleryPage(window);
        window.Content = page.Root;
        window.Rendering += timing =>
        {
            if (page.Advance(timing.TargetTime)) window.RequestFrame();
            run?.OnFrame(window, page);
        };
        if (run is not null) window.ShownChanged += run.OnVisibilityChanged;
        window.Open(this);
        run?.OnStarted(this);
    }
}
