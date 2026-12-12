using Cis.Graphics;
using Cis.UI;

namespace Cis.Counter;

/// <summary>The counter: the smallest whole app, one window whose state is a pair of signals.</summary>
public sealed class CounterApp() : Application(_ => CounterWindow.Create())
{
    protected override void OnStarted()
    {
        Icon = LoadIcon();
        base.OnStarted();
    }

    /// <summary>
    /// The app's icon as it shows while it runs: <c>Assets/AppIcon.png</c>, built into the app. <c>Cis.Generators
    /// app-icons</c> draws it, and the <c>.icns</c> beside it that a bundle carries.
    /// </summary>
    private static Bitmap LoadIcon()
    {
        using var stream = typeof(CounterApp).Assembly.GetManifestResourceStream("AppIcon.png")
            ?? throw new InvalidOperationException("The app's icon isn't built into it (Assets/AppIcon.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return PngDecoder.Decode(png);
    }
}
