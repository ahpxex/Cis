namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Which apps files and links open with, and the app making itself the default by the user's list: folders of the test's
/// own stand in for the user's, whose real list no test touches.
/// </summary>
public sealed class DefaultAppsTests : IDisposable
{
    private const string Id = "dev.cis.Notes.desktop";
    private readonly TempXdg _xdg = new();
    private readonly UiThread _ui = new();

    public DefaultAppsTests()
    {
        TempXdg.Write(Path.Combine(_xdg.Dirs.DataDirs[0], "mime", "globs2"), "50:text/plain:*.txt\n50:text/markdown:*.md\n");
        TempXdg.App(_xdg.SystemApplications, "editor.desktop", "editor %U", "text/plain", "text/markdown", "inode/directory");
        TempXdg.App(_xdg.SystemApplications, "browser.desktop", "browser %u", "x-scheme-handler/https");
        TempXdg.App(_xdg.UserApplications, Id, "/opt/notes/notes --cis-open %U", "text/markdown", "x-scheme-handler/notes");
    }

    public void Dispose()
    {
        _ui.Dispose();
        _xdg.Dispose();
    }

    private string List => Path.Combine(_xdg.Dirs.ConfigHome, "mimeapps.list");

    private LinuxDefaultApps Apps(bool runsAsItself = true, bool isSandboxed = false) => new(_ui.Dispatcher, _xdg.Dirs, Id, runsAsItself, isSandboxed, _ => null,
        new LinuxFileImages(_ui.Dispatcher, _xdg.Dirs, new LinuxIconTheme(_xdg.Dirs, _xdg.Root), () => null, _ => null));

    private async Task<T> Ask<T>(Func<Task<T>> ask) => await _ui.Run(ask);

    [Fact]
    public async Task The_app_of_a_scheme_an_extension_a_file_and_a_folder_is_found_by_its_entry()
    {
        var apps = Apps();
        Assert.True(apps.CanFind);
        Assert.Equal(new InstalledApp("browser.desktop", Path.Combine(_xdg.SystemApplications, "browser.desktop"), "browser.desktop", false), await Ask(() => apps.FindAsync(DefaultAppTarget.Scheme("https"))));
        Assert.Equal("editor.desktop", (await Ask(() => apps.FindAsync(DefaultAppTarget.Extension(".TXT"))))!.Id);
        Assert.Null(await Ask(() => apps.FindAsync(DefaultAppTarget.Extension("zzz"))));
        Assert.Null(await Ask(() => apps.FindAsync(DefaultAppTarget.Scheme("tel"))));
        Assert.Equal((Id, true), await Ask(async () => await apps.FindAsync(DefaultAppTarget.Scheme("notes")) is { } own ? (own.Id, own.IsThisApp) : default));

        var file = TempXdg.Write(Path.Combine(_xdg.Root, "a.txt"), "text");
        Assert.Equal("editor.desktop", (await Ask(() => apps.FindForFileAsync(file)))!.Id);
        Assert.Equal("editor.desktop", (await Ask(() => apps.FindForFileAsync(_xdg.Root)))!.Id);
        Assert.Null(await Ask(() => apps.FindForFileAsync("/no/such/file.txt")));
    }

    [Fact]
    public async Task Made_the_default_the_users_list_puts_the_app_first_and_keeps_every_other_line()
    {
        TempXdg.Write(List, "# mine\n[Added Associations]\ntext/markdown=editor.desktop;\n\n[Default Applications]\ntext/plain=editor.desktop\ntext/markdown=editor.desktop\n\n[Removed Associations]\ntext/markdown=dev.cis.Notes.desktop;\n");
        var apps = Apps();
        var markdown = DefaultAppTarget.Extension("md");
        Assert.False((await Ask(() => apps.FindAsync(markdown)))!.IsThisApp);
        Assert.Equal(DefaultAppChange.Made, await Ask(() => apps.MakeDefaultAsync(markdown)));
        Assert.True((await Ask(() => apps.FindAsync(markdown)))!.IsThisApp);
        Assert.Equal("# mine\n[Added Associations]\ntext/markdown=editor.desktop;\n\n[Default Applications]\ntext/plain=editor.desktop\ntext/markdown=dev.cis.Notes.desktop;editor.desktop;\n\n[Removed Associations]\n", File.ReadAllText(List));

        // Already: the list isn't written again. Its own scheme, which no other app has, was from the start.
        File.SetLastWriteTimeUtc(List, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(DefaultAppChange.Made, await Ask(() => apps.MakeDefaultAsync(markdown)));
        Assert.Equal(DefaultAppChange.Made, await Ask(() => apps.MakeDefaultAsync(DefaultAppTarget.Scheme("notes"))));
        Assert.Equal(2020, File.GetLastWriteTimeUtc(List).Year);
    }

    [Fact]
    public async Task A_list_that_is_a_link_stays_one_and_a_desktops_own_list_still_counts_first()
    {
        var real = TempXdg.Write(Path.Combine(_xdg.Root, "dotfiles", "mimeapps.list"), "[Default Applications]\ntext/markdown=editor.desktop\n");
        Directory.CreateDirectory(_xdg.Dirs.ConfigHome);
        File.CreateSymbolicLink(List, real);
        Assert.Equal(DefaultAppChange.Made, await Ask(() => Apps().MakeDefaultAsync(DefaultAppTarget.Extension("md"))));
        Assert.NotNull(new FileInfo(List).LinkTarget);
        Assert.Contains(Id, File.ReadAllText(real), StringComparison.Ordinal);

        using var gnome = new TempXdg("GNOME");
        TempXdg.Write(Path.Combine(gnome.Dirs.DataDirs[0], "mime", "globs2"), "50:text/markdown:*.md\n");
        TempXdg.App(gnome.SystemApplications, "editor.desktop", "editor %U", "text/markdown");
        TempXdg.App(gnome.UserApplications, Id, "/opt/notes/notes %U", "text/markdown");
        TempXdg.Write(Path.Combine(gnome.Dirs.ConfigHome, "gnome-mimeapps.list"), "[Default Applications]\ntext/markdown=editor.desktop\n");
        var apps = new LinuxDefaultApps(_ui.Dispatcher, gnome.Dirs, Id, true, false, _ => null, null!);
        Assert.Equal(DefaultAppChange.Refused, await Ask(() => apps.MakeDefaultAsync(DefaultAppTarget.Extension("md"))));
    }

    [Fact]
    public async Task What_the_entry_doesnt_list_and_an_app_the_desktop_cant_start_are_refused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(() => Apps().MakeDefaultAsync(DefaultAppTarget.Scheme("https"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(() => Apps(runsAsItself: false).MakeDefaultAsync(DefaultAppTarget.Extension("md"))));
        var sandboxed = Apps(isSandboxed: true);
        Assert.False(sandboxed.CanFind);
        Assert.Null(await Ask(() => sandboxed.FindAsync(DefaultAppTarget.Scheme("https"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(() => sandboxed.MakeDefaultAsync(DefaultAppTarget.Extension("md"))));
        Assert.False(File.Exists(List));
    }

    [Theory]
    [InlineData("de_DE.UTF-8", "Dateien")]
    [InlineData("pt_BR", "Arquivos")]
    [InlineData("pt_PT", "Ficheiros")]
    [InlineData("sr_RS@latin", "Datoteke")]
    [InlineData("C.UTF-8", "Files")]
    public void An_apps_name_is_in_the_users_language(string locale, string expected)
    {
        var entry = LinuxDesktopEntry.Read("[Desktop Entry]\nName=Files\nName[de]=Dateien\nName[pt]=Ficheiros\nName[pt_BR]=Arquivos\nName[sr@latin]=Datoteke\n");
        Assert.Equal(expected, LinuxDesktopEntry.NameOf(entry, name => name == "LANG" ? locale : null));
    }

    [Fact]
    public void A_list_gets_the_group_it_lacks()
    {
        Assert.Equal("[Default Applications]\ntext/plain=a.desktop;\n", LinuxDefaultApps.WithDefault("", "text/plain", "a.desktop"));
        Assert.Equal("[Added Associations]\nx/y=b.desktop\n\n[Default Applications]\ntext/plain=a.desktop;\n", LinuxDefaultApps.WithDefault("[Added Associations]\nx/y=b.desktop\n", "text/plain", "a.desktop"));
    }
}
