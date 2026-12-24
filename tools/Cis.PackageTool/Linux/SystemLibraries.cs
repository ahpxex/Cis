namespace Cis.PackageTool;

/// <summary>
/// The libraries of the system an app needs that its code doesn't name: the framework loads them as it runs
/// (Cis.Interop.Linux, Cis.Rendering.OpenGL), and so does .NET itself. In two classes: without the first the app
/// doesn't start; without the second a part of it is missing (the GPU, video, spelling, the desktop's dialogs), and
/// the app says so or does without.
/// </summary>
internal static class SystemLibraries
{
    /// <summary>What every window needs, by soname and Debian package.</summary>
    public static readonly (string Library, string Debian)[] Loaded =
    [
        ("libwayland-client.so.0", "libwayland-client0"),
        ("libwayland-cursor.so.0", "libwayland-cursor0"),
        ("libwayland-egl.so.1", "libwayland-egl1"),
        ("libxkbcommon.so.0", "libxkbcommon0"),
        ("libfontconfig.so.1", "libfontconfig1"),
    ];

    /// <summary>
    /// What a desktop has and the app is better with: OpenGL with its drivers (else the CPU draws), the portals
    /// (dialogs, notifications, settings, in a sandbox and out of it), OpenSSL and certificates for downloads.
    /// </summary>
    public static readonly string[] DebianRecommended = ["libegl1", "libgl1-mesa-dri", "xdg-desktop-portal", "libssl3t64 | libssl3", "ca-certificates", "shared-mime-info", "desktop-file-utils"];

    /// <summary>The same for rpm, by capability where one is common to the distributions.</summary>
    public static readonly string[] RpmRecommended = ["libEGL.so.1()(64bit)", "mesa-dri-drivers", "xdg-desktop-portal", "libssl.so.3()(64bit)", "ca-certificates", "shared-mime-info", "desktop-file-utils"];

    /// <summary>Video, sound and cameras; checking the spelling.</summary>
    public static readonly string[] DebianSuggested = ["libgstreamer1.0-0", "libgstreamer-plugins-base1.0-0", "gstreamer1.0-plugins-good", "gstreamer1.0-pipewire", "libpipewire-0.3-0t64 | libpipewire-0.3-0", "libenchant-2-2"];

    public static readonly string[] RpmSuggested = ["libgstreamer-1.0.so.0()(64bit)", "libgstapp-1.0.so.0()(64bit)", "gstreamer1-plugins-good", "libpipewire-0.3.so.0()(64bit)", "libenchant-2.so.2()(64bit)"];

    /// <summary>
    /// ICU, which .NET finds by whatever version is there. Debian and openSUSE name its package by the version, so each
    /// that a release still supported or yet to come has is an alternative; Fedora's is always libicu.
    /// </summary>
    public static readonly string DebianIcu = string.Join(" | ", IcuVersions().Select(v => $"libicu{v}"));

    public static readonly string RpmIcu = $"(libicu or {string.Join(" or ", IcuVersions().Select(v => $"libicu{v}"))} or libicu73_2)";

    private static IEnumerable<int> IcuVersions() => Enumerable.Range(70, 13).Reverse();

    /// <summary>The Debian packages of the libraries .NET's own code and NativeAOT's executables are linked to.</summary>
    private static readonly Dictionary<string, string> s_debian = new(StringComparer.Ordinal)
    {
        ["libc.so.6"] = "libc6",
        ["libm.so.6"] = "libc6",
        ["libdl.so.2"] = "libc6",
        ["libpthread.so.0"] = "libc6",
        ["librt.so.1"] = "libc6",
        ["ld-linux-x86-64.so.2"] = "libc6",
        ["ld-linux-aarch64.so.1"] = "libc6",
        ["libgcc_s.so.1"] = "libgcc-s1",
        ["libstdc++.so.6"] = "libstdc++6",
        ["libz.so.1"] = "zlib1g",
        ["libssl.so.3"] = "libssl3t64 | libssl3",
        ["libcrypto.so.3"] = "libssl3t64 | libssl3",
        ["libsqlite3.so.0"] = "libsqlite3-0",
    };

    public static string? Debian(string library) => s_debian.TryGetValue(library, out var package) ? package : Loaded.FirstOrDefault(l => l.Library == library).Debian;
}
