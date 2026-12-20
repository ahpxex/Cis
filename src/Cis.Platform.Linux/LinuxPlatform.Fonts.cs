namespace Cis.Platform.Linux;

public sealed partial class LinuxPlatform
{
    /// <summary>
    /// The installed fonts, the same as a running platform's <see cref="IPlatform.Fonts"/>: usable from any thread
    /// without the event loop (a test giving a headless platform the machine's fonts).
    /// </summary>
    public static ISystemFonts InstalledFonts { get; } = new LinuxSystemFonts();
}
