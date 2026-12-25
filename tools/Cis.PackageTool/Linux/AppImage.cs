using System.Security.Cryptography;

namespace Cis.PackageTool;

/// <summary>
/// An AppImage: one executable file that is the AppImage project's runtime with a squashfs of the app behind it. Run,
/// the runtime mounts the file system (or unpacks it, where FUSE is missing and APPIMAGE_EXTRACT_AND_RUN is set) and
/// starts its AppRun. It carries the app alone: the system's own libraries (Wayland, OpenGL, fontconfig, ICU) are the
/// ones a package would depend on, and must be there.
/// </summary>
internal static class AppImage
{
    public static string Write(AppDescription app, PackageTree tree, string folder, DateTimeOffset time, Func<string, byte[]> runtime)
    {
        var architecture = PackageTree.Architecture(app, ("x86_64", "aarch64"));
        // What the AppImage specification has at the top: the program to start, the desktop entry and its icon.
        tree.AddLink("AppRun", $"{tree.AppFolder}/{app.Executable}");
        var entry = $"usr/share/applications/{app.Identifier}.desktop";
        if (tree.Find(entry) is null) throw new PackageException($"The app's folder has no share/applications/{app.Identifier}.desktop: Cis.targets writes it as the app is published.");
        tree.AddLink($"{app.Identifier}.desktop", entry);
        var icon = tree.Entries.Where(e => e.IsFile && e.Path.Contains("/icons/", StringComparison.Ordinal) && Path.GetFileNameWithoutExtension(e.Path) == app.Identifier)
            .OrderByDescending(e => e.Path.EndsWith("/256x256/apps/" + app.Identifier + ".png", StringComparison.Ordinal)).FirstOrDefault()
            ?? throw new PackageException("An AppImage needs the app's icon: set CisIcon or CisLinuxIcon.");
        tree.AddLink($"{app.Identifier}{Path.GetExtension(icon.Path)}", icon.Path);
        tree.AddLink(".DirIcon", icon.Path);

        var path = Path.Combine(folder, $"{app.FileName}-{app.Version}-{architecture}.AppImage");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PackageEntry.ProgramMode;
        using (var output = new FileStream(path, options))
        {
            output.Write(runtime(architecture));
            _ = SquashFs.Write(output, tree.Entries, time);
        }
        return path;
    }
}

/// <summary>
/// The program at the start of an AppImage: the AppImage project's own runtime (github.com/AppImage/type2-runtime,
/// MIT), a static executable of a dated release. It isn't carried by the Cis package; it is downloaded the first time
/// an AppImage is made, taken only when its SHA-256 is the one pinned here, and kept. The project signs its releases
/// (key 570C 77AC EA40 C0F1 B758 902C BF96 CCA5 6490 F695); the signatures of these two files were checked when they
/// were pinned.
/// </summary>
internal static class AppImageRuntime
{
    public const string Release = "20251108";

    private static readonly Dictionary<string, string> s_hashes = new()
    {
        ["x86_64"] = "2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d",
        ["aarch64"] = "00cbdfcf917cc6c0ff6d3347d59e0ca1f7f45a6df1a428a0d6d8a78664d87444",
    };

    /// <summary>The runtime of an architecture: the file the app's project names, the one kept, or a download.</summary>
    public static byte[] Get(string architecture, string? given, string cache, Func<Uri, byte[]> download)
    {
        if (given is not null)
        {
            // The project's own choice, taken as it is.
            var own = File.ReadAllBytes(given);
            return Elf.IsElf(own) ? own : throw new PackageException($"{given} (CisAppImageRuntime) isn't a Linux program.");
        }
        var kept = Path.Combine(cache, $"appimage-runtime-{Release}-{architecture}");
        if (File.Exists(kept) && File.ReadAllBytes(kept) is var bytes && IsPinned(bytes, architecture)) return bytes;
        var address = new Uri($"https://github.com/AppImage/type2-runtime/releases/download/{Release}/runtime-{architecture}");
        try
        {
            bytes = download(address);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new PackageException($"The AppImage runtime can't be downloaded from {address} ({ex.Message}). Where there is no network, download it beforehand and name the file: CisAppImageRuntime.", ex);
        }
        if (!IsPinned(bytes, architecture)) throw new PackageException($"What {address} sent isn't the runtime cis-package knows: its SHA-256 is {Convert.ToHexStringLower(SHA256.HashData(bytes))}.");
        _ = Directory.CreateDirectory(cache);
        // Whole or not at all: two builds may keep it at once.
        var temporary = $"{kept}.{Guid.NewGuid():N}";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, kept, overwrite: true);
        return bytes;
    }

    public static byte[] Download(Uri address)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 16 << 20 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("cis-package");
        return client.GetByteArrayAsync(address).GetAwaiter().GetResult();
    }

    private static bool IsPinned(byte[] bytes, string architecture) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes)) == s_hashes[architecture];
}
