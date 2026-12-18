using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The app's icon on its windows: run by the dotnet host, none is installed and the window shows the system's; a picture
/// set while the app runs is on every window, large and small at the sizes its DPI asks for, on one opened after too;
/// set again it replaces them, and none takes them off.
/// </summary>
internal sealed partial class WindowScript
{
    private Task AppIcon()
    {
        Step("app icon");
        var platform = (WinPlatform)_platform!;
        var view = _view!;
        Check(!platform.HasInstalledIcon, "run by the dotnet host, the app has no installed icon: the host's isn't the app's");
        Check(view.Icons == (0, 0), $"so the window has no icon of its own: {view.Icons}");

        var picture = Bitmap.Create(64, 64, 0, static (pixels, _) =>
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 3]) = (255, 255);
        });
        platform.SetApplicationIcon(picture);
        var (big, small) = view.Icons;
        Check(big != 0 && small != 0 && big != small, $"a picture set is the window's large and small icon: {big:X}, {small:X}");
        var dpi = GetDpiForWindow(Hwnd);
        Check(big == platform.AppIcon.IconOf(GetSystemMetricsForDpi(SM_CXICON, dpi))
            && small == platform.AppIcon.IconOf(GetSystemMetricsForDpi(SM_CXSMICON, dpi)),
            $"each at the size the window's DPI ({dpi}) asks for");

        var other = (WinView)platform.CreateView(new ViewOptions { Title = "Cis window tests: icon", Size = new Size(200, 120) }, new SecondWindow());
        try
        {
            Check(other.Icons.Big != 0 && other.Icons.Small != 0, $"a window opened after has it too: {other.Icons}");

            platform.SetApplicationIcon(Bitmap.Create(32, 32, 0, static (pixels, _) =>
            {
                for (var i = 1; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (255, 255);
            }));
            Check(view.Icons.Big != 0 && view.Icons.Big != big && other.Icons.Big == view.Icons.Big,
                $"set again, every window shows the new one: {view.Icons}, {other.Icons}");

            platform.SetApplicationIcon(null);
            Check(view.Icons == (0, 0) && other.Icons == (0, 0), $"none takes it off every window: {view.Icons}, {other.Icons}");
        }
        finally
        {
            other.Dispose();
        }
        return Task.CompletedTask;
    }
}
