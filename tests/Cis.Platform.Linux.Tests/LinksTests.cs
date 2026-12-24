namespace Cis.Platform.Linux.Tests;

/// <summary>A folder of the test's own, standing in for the user's and the system's XDG folders; removed after.</summary>
internal sealed class TempXdg : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("cis-xdg-test-");
    private readonly Dictionary<string, string?> _variables = new(StringComparer.Ordinal);

    public TempXdg(string? desktop = null)
    {
        _variables["XDG_DATA_HOME"] = Path.Combine(Root, "home", "data");
        _variables["XDG_CONFIG_HOME"] = Path.Combine(Root, "home", "config");
        _variables["XDG_DATA_DIRS"] = Path.Combine(Root, "usr", "share");
        _variables["XDG_CONFIG_DIRS"] = Path.Combine(Root, "etc", "xdg");
        _variables["XDG_CURRENT_DESKTOP"] = desktop;
        Dirs = new XdgDirectories(name => _variables.GetValueOrDefault(name), Path.Combine(Root, "home"));
    }

    public string Root => _root.FullName;

    public XdgDirectories Dirs { get; }

    public string UserApplications => Path.Combine(Dirs.DataHome, "applications");

    public string SystemApplications => Path.Combine(Dirs.DataDirs[0], "applications");

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/>, making its folder.</summary>
    public static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>An executable program at <paramref name="path"/>, making its folder.</summary>
    public static string Program(string path)
    {
        Write(path, "#!/bin/sh\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>An installed app's entry, <paramref name="id"/>, opening <paramref name="mimeTypes"/>.</summary>
    public static string App(string folder, string id, string exec, params string[] mimeTypes) =>
        Write(Path.Combine(folder, id), $"[Desktop Entry]\nType=Application\nName={id}\nExec={exec}\nMimeType={string.Join(';', mimeTypes)};\n");

    public void Dispose() => _root.Delete(recursive: true);
}

/// <summary>
/// The links and documents the desktop opens with the app: the declared types read from the runtime options as
/// <c>Cis.targets</c> writes them, the desktop entry and MIME package the app writes for itself, the schemes it serves,
/// and what a run the desktop started opens.
/// </summary>
public sealed class LinksTests
{
    // As Cis.targets writes them for an app declaring an imported type of its own (with a description needing every
    // escape), a type the system declares, a type of role None, and a scheme.
    private static readonly Dictionary<string, string> s_options = new()
    {
        ["Cis.DocumentTypes"] = "org.example.note,public.plain-text|txt||Owner|Note;org.example.hidden||None||Hidden;org.idpf.epub-container||Viewer|Alternate|EPUB Book",
        ["Cis.DocumentMimeTypes"] = "Note|text/plain",
        ["Cis.ImportedTypes"] = "org.example.note|note,notes;org.example.hidden|hid;org.idpf.epub-container|epub",
        ["Cis.ImportedMimeTypes"] = "org.example.note||Tom's <Note> & 50%25%3B x%7Cy;org.example.hidden|application/x-hidden|Hidden;org.idpf.epub-container|application/epub+zip|EPUB Book",
        ["Cis.UrlSchemes"] = "notes;File;Notes;2bad",
    };

    private static object? Option(string name) => s_options.GetValueOrDefault(name);

    [Fact]
    public void Declared_types_are_known_by_their_MIME_types_and_an_imported_type_of_the_apps_own_gets_one()
    {
        var types = LinuxDocumentTypes.Declared(Option);
        Assert.Equal(["text/plain", "application/x-org.example.note", "application/epub+zip"], types.MimeTypes);
        Assert.Collection(types.Definitions,
            own =>
            {
                Assert.Equal("application/x-org.example.note", own.MimeType);
                Assert.Equal("Tom's <Note> & 50%; x|y", own.Comment);
                Assert.Equal(["note", "notes"], own.Extensions);
            },
            known =>
            {
                Assert.Equal("application/epub+zip", known.MimeType);
                Assert.Null(known.Comment);
                Assert.Equal(["epub"], known.Extensions);
            });
        Assert.Equal("application/x-org.example.note", types.MimeTypeOf("Shopping.NOTES"));
        Assert.Equal("application/epub+zip", types.MimeTypeOf("book.epub"));
        Assert.Null(types.MimeTypeOf("epub"));
        Assert.Null(types.MimeTypeOf("readme.txt"));

        Assert.Same(LinuxDocumentTypes.None, LinuxDocumentTypes.Declared(_ => null));
        Assert.Empty(LinuxDocumentTypes.Declared(name => name == "Cis.DocumentTypes" ? "a|b|Viewer" : null).MimeTypes);
        Assert.False(LinuxDocumentTypes.IsMimeType("text"));
        Assert.False(LinuxDocumentTypes.IsMimeType("text/plain/x"));
        Assert.False(LinuxDocumentTypes.IsMimeType("text/pl ain"));
        Assert.True(LinuxDocumentTypes.IsMimeType("application/vnd.oasis.opendocument.text"));
    }

    [Fact]
    public void Declared_schemes_are_lower_case_once_and_never_file()
    {
        Assert.Equal(["notes"], LinuxSystemRun.DeclaredSchemes(Option));
        Assert.Empty(LinuxSystemRun.DeclaredSchemes(_ => null));
    }

    [Fact]
    public void The_desktop_entry_lists_the_name_command_and_MIME_types()
    {
        var entry = LinuxDesktopEntry.Of("Tom's Notes", "org.example.notes", "/opt/Tom's Notes/Notes 100%", ["text/plain", "x-scheme-handler/notes"],
            "/opt/Tom's Notes/share/pixmaps/org.example.notes.png", "Tom's Notes");
        Assert.Equal("""
            [Desktop Entry]
            Type=Application
            Version=1.5
            Name=Tom's Notes
            Icon=/opt/Tom's Notes/share/pixmaps/org.example.notes.png
            TryExec=/opt/Tom's Notes/Notes 100%
            Exec="/opt/Tom's Notes/Notes 100%%" --cis-open %U
            Terminal=false
            StartupNotify=true
            StartupWMClass=org.example.notes
            MimeType=text/plain;x-scheme-handler/notes;
            X-Cis-App=Tom's Notes

            """.Replace("\r", "", StringComparison.Ordinal), entry);

        var read = LinuxDesktopEntry.Read(entry);
        Assert.Equal("/opt/Tom's Notes/Notes 100%", LinuxDesktopEntry.ProgramOf(read["Exec"]));
        Assert.Equal("Tom's Notes", read[LinuxDesktopEntry.OwnerKey]);
        Assert.Null(LinuxDesktopEntry.Of("A", "org.example.a", "/a", [], null, null).Split('\n').FirstOrDefault(line => line.StartsWith("MimeType", StringComparison.Ordinal)));
        Assert.Throws<ArgumentException>(() => LinuxDesktopEntry.Of("A", "org.example.a", "/a\nb", [], null, null));
    }

    [Theory]
    [InlineData("/usr/bin/notes", "/usr/bin/notes")]
    [InlineData("/opt/my notes/notes", "\"/opt/my notes/notes\"")]
    [InlineData("/opt/a\"b`c$d\\e/notes", "\"/opt/a\\\"b\\`c\\$d\\\\e/notes\"")]
    [InlineData("/opt/50%/notes", "/opt/50%%/notes")]
    [InlineData("/opt/a=b/notes", "/opt/a=b/notes")]
    [InlineData("/opt/(x)/notes;", "\"/opt/(x)/notes;\"")]
    [InlineData("", "\"\"")]
    public void A_commands_program_is_quoted_where_the_specification_asks_and_read_back(string program, string quoted)
    {
        Assert.Equal(quoted, LinuxDesktopEntry.QuoteArgument(program));
        // Written as a string value (backslashes doubled), read back as one, and its quoting undone.
        var exec = LinuxDesktopEntry.Exec(program);
        Assert.Equal(program, LinuxDesktopEntry.ProgramOf(LinuxDesktopEntry.UnescapeString(exec)));
        Assert.Equal(program, LinuxDesktopEntry.ProgramOf(LinuxDesktopEntry.Read("[Desktop Entry]\nExec=" + exec + "\n")["Exec"]));
    }

    [Fact]
    public void String_values_escape_what_the_specification_says()
    {
        Assert.Equal(@"\sa\\b\nc\td\re ", LinuxDesktopEntry.EscapeString(" a\\b\nc\td\re "));
        Assert.Equal(" a\\b\nc\td\re ", LinuxDesktopEntry.UnescapeString(@"\sa\\b\nc\td\re "));
        var read = LinuxDesktopEntry.Read("# comment\n[Other]\nName=Other\n[Desktop Entry]\nName = Notes\nName[de]=Notizen\nName=Second\n[Desktop Action New]\nExec=x\n");
        Assert.Equal("Notes", read["Name"]);
        Assert.Equal("Notizen", read["Name[de]"]);
        Assert.False(read.ContainsKey("Exec"));
    }

    [Fact]
    public void The_MIME_package_defines_the_types_with_their_patterns()
    {
        var package = LinuxMimePackage.Of(LinuxDocumentTypes.Declared(Option).Definitions, LinuxLinks.PackageMarker);
        Assert.Equal("""
            <?xml version="1.0" encoding="utf-8"?>
            <!-- Written by a Cis app as it runs (X-Cis-App): it rewrites this file. -->
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="application/x-org.example.note">
                <comment>Tom's &lt;Note&gt; &amp; 50%; x|y</comment>
                <glob pattern="*.note" />
                <glob pattern="*.notes" />
              </mime-type>
              <mime-type type="application/epub+zip">
                <glob pattern="*.epub" />
              </mime-type>
            </mime-info>

            """.Replace("\r", "", StringComparison.Ordinal), package);
    }

    [Fact]
    public void A_run_writes_its_entry_and_package_for_the_user_and_rewrites_only_its_own()
    {
        using var xdg = new TempXdg();
        var types = LinuxDocumentTypes.Declared(Option);
        var entryPath = Path.Combine(xdg.UserApplications, "org.example.notes.desktop");
        var packagePath = Path.Combine(xdg.Dirs.DataHome, "mime", "packages", "org.example.notes.xml");

        Assert.True(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));
        var entry = LinuxDesktopEntry.Read(File.ReadAllText(entryPath));
        Assert.Equal("/opt/notes/notes --cis-open %U", entry["Exec"]);
        Assert.Equal("text/plain;application/x-org.example.note;application/epub+zip;x-scheme-handler/notes;", entry["MimeType"]);
        Assert.Contains("application/x-org.example.note", File.ReadAllText(packagePath), StringComparison.Ordinal);
        // Nothing left behind but the two files.
        Assert.Equal([entryPath], Directory.GetFiles(xdg.UserApplications).Where(file => file.EndsWith(".desktop", StringComparison.Ordinal)));

        // As it should be: nothing changes. Moved: its own entry follows.
        Assert.False(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));
        var written = 0;
        Assert.True(LinuxLinks.Register("Notes", "org.example.notes", "/home/me/notes/notes", types, ["notes"], xdg.Dirs, () =>
        {
            written++;
            Assert.Contains("/home/me/notes/notes", File.ReadAllText(entryPath), StringComparison.Ordinal);
        }));
        Assert.Equal(1, written);
        Assert.Equal("/home/me/notes/notes", LinuxDesktopEntry.ProgramOf(LinuxDesktopEntry.Read(File.ReadAllText(entryPath))["Exec"]));

        // No types of its own any more: its package goes.
        Assert.True(LinuxLinks.Register("Notes", "org.example.notes", "/home/me/notes/notes", LinuxDocumentTypes.None, [], xdg.Dirs));
        Assert.False(File.Exists(packagePath));
        Assert.False(LinuxDesktopEntry.Read(File.ReadAllText(entryPath)).ContainsKey("MimeType"));

        // The user's own entry and package for the id are the user's.
        var users = TempXdg.Write(entryPath, "[Desktop Entry]\nType=Application\nName=Mine\nExec=mine\n");
        TempXdg.Write(packagePath, "<mime-info/>");
        Assert.False(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));
        Assert.Equal("[Desktop Entry]\nType=Application\nName=Mine\nExec=mine\n", File.ReadAllText(users));
        Assert.Equal("<mime-info/>", File.ReadAllText(packagePath));
    }

    [Fact]
    public void An_installed_app_writes_nothing_and_takes_its_own_entry_away()
    {
        using var xdg = new TempXdg();
        var types = LinuxDocumentTypes.Declared(Option);
        var entryPath = Path.Combine(xdg.UserApplications, "org.example.notes.desktop");
        Assert.True(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));

        TempXdg.App(xdg.SystemApplications, "org.example.notes.desktop", "notes --cis-open %U", "x-scheme-handler/notes");
        Assert.True(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));
        Assert.False(File.Exists(entryPath));
        Assert.False(File.Exists(Path.Combine(xdg.Dirs.DataHome, "mime", "packages", "org.example.notes.xml")));
        Assert.False(LinuxLinks.Register("Notes", "org.example.notes", "/opt/notes/notes", types, ["notes"], xdg.Dirs));
    }

    [Fact]
    public void The_icon_published_beside_the_executable_is_the_entrys()
    {
        using var xdg = new TempXdg();
        var executable = Path.Combine(xdg.Root, "Notes", "notes");
        Assert.Null(LinuxLinks.IconOf(executable, "org.example.notes"));
        var png = TempXdg.Write(Path.Combine(xdg.Root, "Notes", "share", "pixmaps", "org.example.notes.png"), "png");
        Assert.Equal(png, LinuxLinks.IconOf(executable, "org.example.notes"));
        var svg = TempXdg.Write(Path.Combine(xdg.Root, "Notes", "share", "icons", "hicolor", "scalable", "apps", "org.example.notes.svg"), "svg");
        Assert.Equal(svg, LinuxLinks.IconOf(executable, "org.example.notes"));

        LinuxLinks.Register("Notes", "org.example.notes", executable, LinuxDocumentTypes.None, [], xdg.Dirs);
        Assert.Equal(svg, LinuxDesktopEntry.Read(File.ReadAllText(Path.Combine(xdg.UserApplications, "org.example.notes.desktop")))["Icon"]);
    }

    [Fact]
    public void An_app_run_from_an_AppImage_registers_the_AppImage_and_keeps_its_icon()
    {
        using var xdg = new TempXdg();
        var mount = Path.Combine(xdg.Root, ".mount_NotesAbc");
        var executable = Path.Combine(mount, "usr", "lib", "notes", "notes");
        var environment = new Dictionary<string, string?> { ["APPIMAGE"] = "/home/me/Notes.AppImage", ["APPDIR"] = mount };
        Assert.Equal("/home/me/Notes.AppImage", LinuxSystemRun.AppImageOf(executable, environment.GetValueOrDefault));
        // Started by an app in an AppImage, which hands its variables on; and one that isn't in any.
        Assert.Null(LinuxSystemRun.AppImageOf("/usr/bin/notes", environment.GetValueOrDefault));
        Assert.Null(LinuxSystemRun.AppImageOf(mount + "2/notes", environment.GetValueOrDefault));
        Assert.Null(LinuxSystemRun.AppImageOf(executable, _ => null));

        var icon = TempXdg.Write(Path.Combine(mount, "usr", "lib", "notes", "share", "pixmaps", "org.example.notes.png"), "one");
        bool Register() => LinuxLinks.Register("Notes", "org.example.notes", "/home/me/Notes.AppImage", LinuxDocumentTypes.None, [], xdg.Dirs, executable: executable);
        Assert.True(Register());
        var entry = LinuxDesktopEntry.Read(File.ReadAllText(Path.Combine(xdg.UserApplications, "org.example.notes.desktop")));
        Assert.Equal("/home/me/Notes.AppImage", LinuxDesktopEntry.ProgramOf(entry["Exec"]));
        Assert.Equal(Path.Combine(xdg.Dirs.DataHome, "cis", "icons", "org.example.notes.png"), entry["Icon"]);
        Assert.Equal("one", File.ReadAllText(entry["Icon"]));

        // A newer AppImage at the same place with another icon.
        File.WriteAllText(icon, "two");
        Assert.False(Register());
        Assert.Equal("two", File.ReadAllText(entry["Icon"]));
    }

    [Fact]
    public void A_scheme_is_served_when_the_desktop_opens_it_with_the_apps_entry_running_this_executable()
    {
        using var xdg = new TempXdg("ubuntu:GNOME");
        // The entry's TryExec: the desktop opens nothing with it unless the program is there.
        var executable = TempXdg.Program(Path.Combine(xdg.Root, "opt", "notes", "notes"));
        string[] schemes = ["notes", "todo"];
        Assert.Empty(LinuxLinks.Served(schemes, executable, "org.example.notes", xdg.Dirs));

        LinuxLinks.Register("Notes", "org.example.notes", executable, LinuxDocumentTypes.None, ["notes"], xdg.Dirs);
        Assert.Equal(["notes"], LinuxLinks.Served(schemes, executable, "org.example.notes", xdg.Dirs));
        // The dotnet host, or another copy of the app, serves none.
        Assert.Empty(LinuxLinks.Served(schemes, null, "org.example.notes", xdg.Dirs));
        Assert.Empty(LinuxLinks.Served(schemes, "/elsewhere/notes", "org.example.notes", xdg.Dirs));

        // Another app the user chose is the default; then the app again, in GNOME's own list, which comes first.
        TempXdg.App(xdg.SystemApplications, "other.desktop", "other %u", "x-scheme-handler/notes");
        var list = TempXdg.Write(Path.Combine(xdg.Dirs.ConfigHome, "mimeapps.list"), "[Default Applications]\nx-scheme-handler/notes=other.desktop;\n");
        Assert.Empty(LinuxLinks.Served(schemes, executable, "org.example.notes", xdg.Dirs));
        TempXdg.Write(Path.Combine(xdg.Dirs.ConfigHome, "gnome-mimeapps.list"), "[Default Applications]\nx-scheme-handler/notes=org.example.notes.desktop\n");
        Assert.Equal(["notes"], LinuxLinks.Served(schemes, executable, "org.example.notes", xdg.Dirs));
        File.Delete(list);
        // The executable gone (the app's folder moved or deleted), its entry isn't the default any more.
        File.Delete(executable);
        Assert.Empty(LinuxLinks.Served(schemes, executable, "org.example.notes", xdg.Dirs));
    }

    [Fact]
    public void The_default_app_follows_the_specifications_order()
    {
        using var xdg = new TempXdg("KDE");
        const string Type = "text/plain";
        Assert.Null(LinuxMimeApps.DefaultFor(Type, xdg.Dirs));

        // Entries that list it: the user's before the system's, then by id.
        TempXdg.App(xdg.SystemApplications, "b.desktop", "b", Type);
        TempXdg.App(xdg.SystemApplications, "a.desktop", "a", Type);
        Assert.Equal("a.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
        TempXdg.App(xdg.UserApplications, "z.desktop", "z", Type);
        Assert.Equal("z.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
        // An entry in a subfolder has its folder in its id.
        TempXdg.App(Path.Combine(xdg.SystemApplications, "kde"), "k.desktop", "k", "text/x-kde");
        Assert.Equal("kde-k.desktop", LinuxMimeApps.DefaultFor("text/x-kde", xdg.Dirs));
        Assert.NotNull(LinuxDesktopEntry.Find("kde-k.desktop", xdg.Dirs.DataSearchPath));
        // A folder's mimeinfo.cache takes the place of its entries.
        TempXdg.Write(Path.Combine(xdg.SystemApplications, "mimeinfo.cache"), "[MIME Cache]\ntext/plain=b.desktop;a.desktop;\n");
        File.Delete(Path.Combine(xdg.UserApplications, "z.desktop"));
        Assert.Equal("b.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));

        // Added associations come before the entries'; removed ones never count, from their list on.
        TempXdg.Write(Path.Combine(xdg.SystemApplications, "mimeapps.list"), "[Added Associations]\ntext/plain=a.desktop;\n");
        Assert.Equal("a.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
        TempXdg.Write(Path.Combine(xdg.Dirs.ConfigHome, "mimeapps.list"), "[Removed Associations]\ntext/plain=a.desktop;b.desktop;\n");
        Assert.Null(LinuxMimeApps.DefaultFor(Type, xdg.Dirs));

        // Defaults: the first installed one of the first list naming one; the desktop's own list first.
        TempXdg.Write(Path.Combine(xdg.SystemApplications, "defaults.list"), "[Default Applications]\ntext/plain=gone.desktop;a.desktop\n");
        Assert.Null(LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
        TempXdg.Write(Path.Combine(xdg.Dirs.ConfigHome, "mimeapps.list"), "[Default Applications]\ntext/plain=gone.desktop\n");
        Assert.Equal("a.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
        TempXdg.Write(Path.Combine(xdg.Dirs.ConfigHome, "kde-mimeapps.list"), "[Default Applications]\ntext/plain=b.desktop\n");
        Assert.Equal("b.desktop", LinuxMimeApps.DefaultFor(Type, xdg.Dirs));
    }

    [Fact]
    public void A_files_MIME_type_comes_from_the_databases_patterns()
    {
        using var xdg = new TempXdg();
        Assert.Null(LinuxMimeApps.MimeTypeOf("a.txt", xdg.Dirs));
        TempXdg.Write(Path.Combine(xdg.Dirs.DataDirs[0], "mime", "globs2"),
            "# comment\n50:text/plain:*.txt\n50:text/x-readme:README\n50:application/x-compressed-tar:*.tar.gz\n50:application/gzip:*.gz\n10:text/x-c:*.C:cs\n50:image/x-pattern:*.[ab]x\n");
        Assert.Equal("text/plain", LinuxMimeApps.MimeTypeOf("Notes.TXT", xdg.Dirs));
        Assert.Equal("text/x-readme", LinuxMimeApps.MimeTypeOf("README", xdg.Dirs));
        Assert.Equal("application/x-compressed-tar", LinuxMimeApps.MimeTypeOf("a.tar.gz", xdg.Dirs));
        Assert.Equal("application/gzip", LinuxMimeApps.MimeTypeOf("a.gz", xdg.Dirs));
        Assert.Equal("text/x-c", LinuxMimeApps.MimeTypeOf("a.C", xdg.Dirs));
        Assert.Null(LinuxMimeApps.MimeTypeOf("a.c", xdg.Dirs));
        Assert.Null(LinuxMimeApps.MimeTypeOf("a.ax", xdg.Dirs));
        // The user's database counts too, a heavier pattern winning.
        TempXdg.Write(Path.Combine(xdg.Dirs.DataHome, "mime", "globs2"), "80:text/x-notes:*.txt\n");
        Assert.Equal("text/x-notes", LinuxMimeApps.MimeTypeOf("a.txt", xdg.Dirs));
    }

    [Fact]
    public void A_run_the_desktop_started_opens_its_files_and_the_links_of_declared_schemes()
    {
        using var xdg = new TempXdg();
        var file = TempXdg.Write(Path.Combine(xdg.Root, "my notes #1.note"), "");
        var other = TempXdg.Write(Path.Combine(xdg.Root, "b.note"), "");
        Assert.Null(LinuxSystemRun.Read(["--other"]));
        Assert.Null(LinuxSystemRun.Read([]));
        Assert.NotNull(LinuxSystemRun.Read([LinuxSystemRun.OpenSwitch]));

        string[] opened =
        [
            new Uri(file).AbsoluteUri, other, "file://otherhost/b.note", new Uri(Path.Combine(xdg.Root, "gone.note")).AbsoluteUri,
            "notes://show/today?x=\"a b\"", "NOTES://second", "todo://not-declared", "relative.note", "",
        ];
        LinuxSystemRun.Split(opened, ["notes"], out var files, out var links);
        Assert.Equal([file, other], files.Select(picked => picked.Path));
        Assert.Equal(2, links.Count);
        Assert.Equal("notes://show/today?x=%22a%20b%22", links[0].AbsoluteUri);
        Assert.Equal(("notes", "second"), (links[1].Scheme, links[1].Host));

        Assert.True(LinuxPlatform.OpenedBySystem([LinuxSystemRun.OpenSwitch], out files, out links));
        Assert.Empty(files);
        Assert.Empty(links);
        Assert.False(LinuxPlatform.OpenedBySystem(["a.note"], out _, out _));
    }

    [Fact]
    public void The_XDG_folders_fall_back_to_the_specifications_defaults()
    {
        var dirs = new XdgDirectories(name => name switch
        {
            "XDG_DATA_HOME" => "relative/data",
            "XDG_DATA_DIRS" => "relative:/a::/b:/a",
            "XDG_CONFIG_DIRS" => "",
            "XDG_STATE_HOME" => "~/state",
            "XDG_CURRENT_DESKTOP" => "ubuntu: :GNOME",
            _ => null,
        }, "/home/me");
        Assert.Equal("/home/me/.local/share", dirs.DataHome);
        Assert.Equal(["/a", "/b"], dirs.DataDirs);
        Assert.Equal("/home/me/.config", dirs.ConfigHome);
        Assert.Equal(["/etc/xdg"], dirs.ConfigDirs);
        Assert.Equal("/home/me/.local/state", dirs.StateHome);
        Assert.Equal(["ubuntu", "GNOME"], dirs.CurrentDesktops);
        Assert.Equal(["/home/me/.local/share", "/a", "/b"], dirs.DataSearchPath);
        var defaults = new XdgDirectories(_ => null, "/home/me");
        Assert.Equal(["/usr/local/share", "/usr/share"], defaults.DataDirs);
        Assert.Empty(defaults.CurrentDesktops);
        Assert.Equal("/var/state", new XdgDirectories(name => name == "XDG_STATE_HOME" ? "/var/state" : null, "/home/me").StateHome);
    }
}
