namespace Cis.PackageTool;

/// <summary>
/// A disk image (.dmg) with the app and a link to Applications to drag it onto, made by the system's hdiutil: read-only
/// and compressed (LZFSE, which every macOS the app runs on reads). It has no picture behind the icons: arranging a
/// disk's window is the Finder's to write, by driving it.
/// </summary>
internal static class DiskImage
{
    public static string Write(AppDescription app, string folder, ICommandRunner runner)
    {
        var path = Path.Combine(folder, $"{app.FileName}-{app.Version}-{MacSigning.Architecture(app)}.dmg");
        var staging = Directory.CreateTempSubdirectory("cis-dmg-").FullName;
        try
        {
            // The disk's own folder has the mode of this one, which a temporary folder keeps to its maker.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            // ditto, as copying a bundle otherwise loses the signatures kept in extended attributes.
            _ = runner.Require("Copying the app", "/usr/bin/ditto", app.App, Path.Combine(staging, Path.GetFileName(app.App)));
            _ = File.CreateSymbolicLink(Path.Combine(staging, "Applications"), "/Applications");
            _ = runner.Require("Making the disk image", "/usr/bin/hdiutil", "create", "-ov", "-volname", app.Name, "-srcfolder", staging, "-fs", "HFS+", "-format", "ULFO", path);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
        return path;
    }
}
