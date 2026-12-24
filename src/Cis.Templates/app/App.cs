using Cis.Graphics;
using Cis.UI;

namespace CisApp._1;

/// <summary>The app: its icon and its first window.</summary>
public sealed class App() : Application(_ => GreetingWindow.Create())
{
    protected override void OnStarted()
    {
        // The icon the app shows while it runs outside its bundle (dotnet run).
        using var icon = typeof(App).Assembly.GetManifestResourceStream("AppIcon.png")!;
        var png = new byte[icon.Length];
        icon.ReadExactly(png);
        Icon = PngDecoder.Decode(png);
        base.OnStarted();
    }
}
