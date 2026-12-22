using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

// Accessibility: the views' trees served over AT-SPI2 on the accessibility bus (AtspiBridge), from when the session
// bus is connected until it closes.
public sealed partial class LinuxPlatform
{
    private AtspiBridge? _accessibility;

    /// <summary>The bridge serving the views to assistive technology; null without a session bus.</summary>
    internal AtspiBridge? Accessibility => _accessibility;

    /// <summary>Starts following whether assistive technology wants the application, on the session bus just connected.</summary>
    private void StartAccessibility(DBusConnection sessionBus)
    {
        _accessibility = new AtspiBridge(sessionBus, new Host(this), _dispatcher!, Log, AtspiBridge.ModeFromEnvironment());
        _accessibility.Start();
    }

    private void StopAccessibility()
    {
        _accessibility?.Stop();
        _accessibility = null;
    }

    /// <summary>The application as the bridge reads it.</summary>
    private sealed class Host(LinuxPlatform platform) : IAtspiApplication
    {
        public string Name { get; } = LinuxApp.Name;

        public IReadOnlyList<IAtspiWindow> Windows => platform._windows;

        public IClipboard? Clipboard => platform._wayland?.Clipboard;

        public bool IsRunning => !platform.Failed;
    }
}
