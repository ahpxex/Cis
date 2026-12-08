using Cis.Platform;
using Cis.Platform.MacOS;

namespace Cis.Desktop;

/// <summary>The entry point of a desktop app: runs it on the backend of the operating system it starts on.</summary>
public static class DesktopApp
{
    /// <summary>
    /// Runs <paramref name="application"/> on the calling thread, which must be the process's main thread, until its
    /// last view closes.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No backend exists yet for this operating system.</exception>
    /// <exception cref="Exception">
    /// The first exception the application threw into the platform, after the views closed (see
    /// <see cref="IApplication.OnUnhandledException"/>).
    /// </exception>
    public static void Run(IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (OperatingSystem.IsMacOS())
        {
            MacPlatform.Run(application);
            return;
        }
        throw new PlatformNotSupportedException($"Cis has no backend for {Environment.OSVersion} yet.");
    }
}
