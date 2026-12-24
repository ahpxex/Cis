using System.Text;
using System.Xml;
using Cis.Storage;

namespace Cis.Platform.Linux;

/// <summary>
/// What tells the desktop which links and documents the app opens: its desktop entry (<see cref="LinuxDesktopEntry"/>)
/// listing the MIME types of its documents (<see cref="LinuxDocumentTypes"/>) and its URL schemes, and the MIME package
/// that defines the types of the app's own; and which of its schemes the desktop sends it.
/// </summary>
/// <remarks>
/// <para>
/// An app installed by a package has its entry among the system's data folders (<c>/usr/share/applications</c>), put
/// there with its MIME package (<c>Cis.targets</c> writes both into the published app's <c>share</c> folder). An app
/// copied onto the machine and run writes them for the user as it starts (<see cref="Register"/>), into
/// <c>$XDG_DATA_HOME/applications</c> and <c>$XDG_DATA_HOME/mime/packages</c>, with the full path of its executable in
/// the command, as Windows' runs write their keys: files it wrote before (<see cref="LinuxDesktopEntry.OwnerKey"/>,
/// <see cref="PackageMarker"/>) it rewrites as they should be now, ones it didn't it leaves alone, and once the app is
/// installed it takes its own away, so they don't hide the installed ones. Then it brings the desktop's caches up to
/// date (<c>update-desktop-database</c>, <c>update-mime-database</c>, where installed).
/// </para>
/// <para>
/// The app doesn't make itself the default app of a type or scheme as it starts, which is the user's to choose: with no
/// other app for one it is the one the desktop opens it with, else it is among those Open With offers, until the user
/// asks it to be the one (<see cref="LinuxDefaultApps"/>).
/// </para>
/// </remarks>
internal static class LinuxLinks
{
    /// <summary>The comment that marks a MIME package the app wrote.</summary>
    internal const string PackageMarker = " Written by a Cis app as it runs (X-Cis-App): it rewrites this file. ";

    /// <summary>
    /// The MIME types the app's entry lists: its documents' and <c>x-scheme-handler/</c> for each of its schemes.
    /// </summary>
    public static IReadOnlyList<string> MimeTypesOf(LinuxDocumentTypes types, IReadOnlyList<string> schemes) =>
        [.. types.MimeTypes, .. schemes.Select(LinuxMimeApps.SchemeType)];

    /// <summary>
    /// Writes (or takes away) the app's entry and MIME package for the user (see the remarks): the app named
    /// <paramref name="name"/> with id <paramref name="appId"/> run as <paramref name="program"/>, opening
    /// <paramref name="types"/> and <paramref name="schemes"/>, in <paramref name="dirs"/>. True if a file changed, after
    /// which the caches were brought up to date.
    /// </summary>
    /// <param name="executable">
    /// The app's executable where <paramref name="program"/> is the AppImage it runs from, whose icon is copied to where
    /// it stays when the run ends (<see cref="KeptIcon"/>); null, or the same as <paramref name="program"/>, for an app
    /// run from its own folder, whose icon is used where it is.
    /// </param>
    /// <param name="written">Called once the files are as they should be, before the caches are brought up to date, which may take a while.</param>
    /// <exception cref="IOException">A file couldn't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file couldn't be written.</exception>
    public static bool Register(string name, string appId, string program, LinuxDocumentTypes types, IReadOnlyList<string> schemes, XdgDirectories dirs, Action? written = null, string? executable = null)
    {
        var desktopFileId = appId + ".desktop";
        var applications = Path.Combine(dirs.DataHome, "applications");
        var entryPath = Path.Combine(applications, desktopFileId);
        var mime = Path.Combine(dirs.DataHome, "mime");
        var packagePath = Path.Combine(mime, "packages", appId + ".xml");

        var installed = LinuxDesktopEntry.Find(desktopFileId, dirs.DataDirs) is not null;
        string? entry = null;
        string? package = null;
        if (!installed)
        {
            var icon = IconOf(executable ?? program, appId);
            if (icon is not null && executable is not null && executable != program) icon = KeptIcon(icon, appId, dirs);
            entry = LinuxDesktopEntry.Of(name, appId, program, MimeTypesOf(types, schemes), icon, name);
            package = types.Definitions.Count > 0 ? LinuxMimePackage.Of(types.Definitions, PackageMarker) : null;
        }

        var entryChanged = Update(entryPath, entry, IsEntryOwned);
        var packageChanged = Update(packagePath, package, IsPackageOwned);
        written?.Invoke();
        if (packageChanged) LinuxSystemRun.RunTool("update-mime-database", mime);
        if (entryChanged) LinuxSystemRun.RunTool("update-desktop-database", "-q", applications);
        return entryChanged || packageChanged;
    }

    /// <summary>
    /// Of <paramref name="declared"/>, the schemes whose links the desktop sends <paramref name="executable"/> (null:
    /// the <c>dotnet</c> host, none): the app the desktop opens the scheme with (<see cref="LinuxMimeApps.DefaultFor"/>)
    /// is the app's entry, and its command runs this executable.
    /// </summary>
    public static IReadOnlyList<string> Served(IReadOnlyList<string> declared, string? executable, string appId, XdgDirectories dirs)
    {
        if (executable is null || declared.Count == 0) return [];
        var desktopFileId = appId + ".desktop";
        if (LinuxDesktopEntry.Find(desktopFileId, dirs.DataSearchPath) is not { } path) return [];
        var entry = LinuxDesktopEntry.ReadFile(path);
        if (!entry.TryGetValue("Exec", out var exec) || !RunsExecutable(LinuxDesktopEntry.ProgramOf(exec), executable)) return [];
        var listed = entry.GetValueOrDefault("MimeType", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        return [.. declared.Where(scheme => listed.Contains(LinuxMimeApps.SchemeType(scheme), StringComparer.OrdinalIgnoreCase)
            && LinuxMimeApps.DefaultFor(LinuxMimeApps.SchemeType(scheme), dirs) == desktopFileId)];
    }

    /// <summary>Whether a command's program runs <paramref name="executable"/>: its full path, or its name found on the <c>PATH</c> (a package's entry).</summary>
    private static bool RunsExecutable(string? program, string executable)
    {
        if (program is null) return false;
        if (Path.IsPathFullyQualified(program)) return program == executable;
        return LinuxPrograms.Find(program) is { } path && (Path.GetFullPath(path) == executable || ResolvesTo(path, executable));
    }

    private static bool ResolvesTo(string path, string executable)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName == executable;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The icon published beside the executable (<c>Cis.targets</c>' <c>CisLinuxIcon</c>), by its full path; null for none.</summary>
    internal static string? IconOf(string executable, string appId)
    {
        if (Path.GetDirectoryName(executable) is not { } folder) return null;
        foreach (var icon in (ReadOnlySpan<string>)[Path.Combine(folder, "share", "icons", "hicolor", "scalable", "apps", appId + ".svg"), Path.Combine(folder, "share", "pixmaps", appId + ".png")])
        {
            if (File.Exists(icon)) return icon;
        }
        return null;
    }

    /// <summary>
    /// The copy of <paramref name="icon"/> kept for the user under <c>$XDG_DATA_HOME/cis/icons</c>, as the icon in an
    /// AppImage's mount goes with the run; written again when it changed.
    /// </summary>
    private static string KeptIcon(string icon, string appId, XdgDirectories dirs)
    {
        var kept = Path.Combine(dirs.DataHome, "cis", "icons", appId + Path.GetExtension(icon));
        var bytes = File.ReadAllBytes(icon);
        if (!File.Exists(kept) || !File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes)) AtomicFile.Write(kept, bytes);
        return kept;
    }

    private static bool IsEntryOwned(string text) => LinuxDesktopEntry.Read(text).ContainsKey(LinuxDesktopEntry.OwnerKey);

    private static bool IsPackageOwned(string text) => text.Contains("<!--" + PackageMarker + "-->", StringComparison.Ordinal);

    /// <summary>
    /// Makes the file at <paramref name="path"/> hold <paramref name="content"/> (null: no file) if it is the app's
    /// (missing, or <paramref name="isOwned"/> by its content): replaced whole, never half written. True if it changed.
    /// </summary>
    internal static bool Update(string path, string? content, Func<string, bool> isOwned)
    {
        string? existing = null;
        if (File.Exists(path))
        {
            existing = File.ReadAllText(path);
            if (!isOwned(existing)) return false;
        }
        if (existing == content) return false;
        if (content is null)
        {
            File.Delete(path);
            return true;
        }
        AtomicFile.Write(path, Encoding.UTF8.GetBytes(content));
        return true;
    }
}

/// <summary>A shared MIME-info package (<c>packages/*.xml</c>) defining MIME types: their descriptions and file name patterns.</summary>
internal static class LinuxMimePackage
{
    internal const string Namespace = "http://www.freedesktop.org/standards/shared-mime-info";

    /// <summary>The package defining <paramref name="definitions"/>, starting with the comment <paramref name="marker"/>.</summary>
    public static string Of(IReadOnlyList<MimeDefinition> definitions, string marker)
    {
        var text = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n", Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false };
        using (var writer = XmlWriter.Create(new StringWriterUtf8(text), settings))
        {
            writer.WriteStartDocument();
            writer.WriteComment(marker);
            writer.WriteStartElement("mime-info", Namespace);
            foreach (var definition in definitions)
            {
                writer.WriteStartElement("mime-type", Namespace);
                writer.WriteAttributeString("type", definition.MimeType);
                if (definition.Comment is { } comment) writer.WriteElementString("comment", Namespace, comment);
                foreach (var extension in definition.Extensions)
                {
                    writer.WriteStartElement("glob", Namespace);
                    writer.WriteAttributeString("pattern", "*." + extension);
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        return text.Append('\n').ToString();
    }

    private sealed class StringWriterUtf8(StringBuilder builder) : StringWriter(builder, System.Globalization.CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
