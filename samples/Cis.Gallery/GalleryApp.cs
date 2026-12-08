using Cis.UI;

namespace Cis.Gallery;

/// <summary>The gallery app: one window showing <see cref="GalleryPage"/>, optionally driven by the smoke test.</summary>
public sealed class GalleryApp(SmokeTest? smoke) : Application
{
    public SmokeTest? Smoke => smoke;

    protected override void OnStarted()
    {
        var window = new Window { Title = "Cis Gallery", InitialSize = new Size(1000, 680) };
        var page = new GalleryPage(window);
        window.Content = page.Root;
        window.Rendering += timing =>
        {
            if (page.Advance(timing.TargetTime)) window.RequestFrame();
            smoke?.OnFrame(window, page);
        };
        if (smoke is not null) window.ShownChanged += smoke.OnVisibilityChanged;
        window.Open(this);
    }
}
