namespace Cis.PackageTool;

/// <summary>
/// The archive an app's updates download (IPlatform.Updates), which <c>cis-update release</c> takes: the bundle zipped by
/// ditto on macOS, the app's folder zipped for Windows, and in a gzip-compressed tar for Linux.
/// </summary>
internal static class UpdateArchive
{
    /// <summary>The Linux folder as it was published, <c>share</c> and all, with the modes a program needs.</summary>
    public static string WriteLinux(AppDescription app, string folder, DateTimeOffset time)
    {
        var architecture = PackageTree.Architecture(app, ("x64", "arm64"));
        var path = Path.Combine(folder, $"{app.FileName}-{app.Version}-linux-{architecture}.tar.gz");
        using var output = File.Create(path);
        TarGz.Write(output, time, PackageTree.Published(app));
        return path;
    }
}
