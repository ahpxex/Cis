using Cis.Graphics;

namespace Cis.Gallery;

/// <summary>
/// The app's icon as the app shows it while it runs (<see cref="Cis.UI.Application.Icon"/>): <c>Assets/AppIcon.png</c>,
/// built into the app. <c>Cis.Generators app-icons</c> draws it, and the <c>.icns</c> beside it that a bundle carries.
/// </summary>
internal static class AppIcon
{
    public static Bitmap Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("AppIcon.png")
            ?? throw new InvalidOperationException("The app's icon isn't built into it (Assets/AppIcon.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return PngDecoder.Decode(png);
    }
}
