using System.Runtime.InteropServices;

namespace Cis.Updates;

/// <summary>
/// The names of the platforms an archive is for (<see cref="UpdateAsset.Platform"/>): the operating system
/// (<c>macos</c>, <c>windows</c>, <c>linux</c>, <c>ios</c>, <c>android</c>), then <c>-</c> and the processor
/// (<c>arm64</c>, <c>x64</c>); the operating system alone for an archive that runs on any processor (a universal macOS
/// app).
/// </summary>
public static class UpdatePlatform
{
    /// <summary>
    /// The platforms an update for this machine may be built for, the best first: its own processor's, then one for any
    /// processor. The processor is the machine's, not the process's, so an Intel build running translated on Apple
    /// silicon updates to the Apple silicon build.
    /// </summary>
    public static IReadOnlyList<string> Current { get; } = Names();

    private static string[] Names()
    {
        var os = OperatingSystem.IsMacOS() ? "macos"
            : OperatingSystem.IsIOS() ? "ios"
            : OperatingSystem.IsAndroid() ? "android"
            : OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsLinux() ? "linux"
            : "unknown";
        var processor = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant(),
        };
        return [$"{os}-{processor}", os];
    }

    /// <summary>Whether <paramref name="name"/> is written as a platform's name is: lowercase letters and digits, words joined by <c>-</c>.</summary>
    public static bool IsValidName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > 64 || name[0] == '-' || name[^1] == '-' || name.Contains("--", StringComparison.Ordinal)) return false;
        foreach (var c in name)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-') return false;
        }
        return true;
    }
}
