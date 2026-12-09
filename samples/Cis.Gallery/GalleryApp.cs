using Cis.Reactive;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>The gallery app: one gallery window, optionally driven by a scripted run.</summary>
public sealed class GalleryApp(GalleryRun? run) : Application
{
    public GalleryRun? Run => run;

    /// <summary>Whether the gallery is in the dark theme; its header's button switches it, and so does a soak run.</summary>
    public Signal<bool> Dark { get; } = new(false);

    /// <summary>The name typed in the gallery's text input section, which a soak run also sets.</summary>
    public Signal<string> Name { get; } = new("");

    protected override void OnStarted()
    {
        // A scripted run needs its window seen to get frames: above other apps' windows, it keeps going while the
        // machine is in use.
        var window = Pages.GalleryWindow(Dark, Name, topmost: run is not null);
        if (run is not null)
        {
            window.Rendering += _ => run.OnFrame(window);
            window.ShownChanged += run.OnVisibilityChanged;
        }
        window.Open(this);
        run?.OnStarted(this, window);
    }
}
