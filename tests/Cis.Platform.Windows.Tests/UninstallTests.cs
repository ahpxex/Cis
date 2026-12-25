using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's entry among the installed apps and its uninstall, against the registry itself but in a key of the tests'
/// own under the user's (deleted after) standing for the user's classes, programs opened at login and installed apps,
/// never those, and an app folder in a temporary folder: nothing is really registered, asked or removed after exit.
/// </summary>
public sealed class UninstallTests : IDisposable
{
    private const string App = "Cis Notes";
    private const string AppId = "dev.cis.notes";
    private const string Other = "Other Notes";
    private readonly string _root = $@"Software\Cis tests {Guid.NewGuid():N}";
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-uninstall-").FullName;
    private readonly WinRegistrationKeys _keys;
    private readonly WinAppFolder _app;

    public UninstallTests()
    {
        _keys = new WinRegistrationKeys($@"{_root}\Classes", $@"{_root}\Run", $@"{_root}\StartupApproved", $@"{_root}\Uninstall", $@"{_root}\Software");
        var path = Directory.CreateDirectory(System.IO.Path.Combine(_folder, App)).FullName;
        File.WriteAllBytes(System.IO.Path.Combine(path, "Notes.exe"), new byte[3000]);
        File.WriteAllBytes(System.IO.Path.Combine(path, "notes.dll"), new byte[2000]);
        _app = new WinAppFolder(path, AppId, App, "1.4.0", "Notes.exe");
    }

    private string Executable => _app.ExecutablePath;

    private string Icons => System.IO.Path.Combine(_folder, "Icons");

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        Directory.Delete(_folder, recursive: true);
    }

    private string ShortcutFolder => System.IO.Path.Combine(_folder, "Start menu");

    private static string? Read(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name)?.ToString();
    }

    private static bool Exists(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key is not null;
    }

    private string Entry => $@"{_keys.Uninstall}\{AppId}";

    [Fact]
    public void The_entry_names_the_app_its_version_folder_icon_size_and_the_command_that_uninstalls_it()
    {
        Assert.True(WinUninstall.Register(_app, AppId, App, "Notes Inc.", 5000, _keys.Uninstall));

        Assert.Equal(App, Read(Entry, "DisplayName"));
        Assert.Equal("1.4.0", Read(Entry, "DisplayVersion"));
        Assert.Equal("Notes Inc.", Read(Entry, "Publisher"));
        Assert.Equal($"\"{Executable}\",0", Read(Entry, "DisplayIcon"));
        Assert.Equal(_app.Path, Read(Entry, "InstallLocation"));
        Assert.Equal($"\"{Executable}\" --cis-uninstall", Read(Entry, "UninstallString"));
        Assert.Equal($"\"{Executable}\" --cis-uninstall-quiet", Read(Entry, "QuietUninstallString"));
        // Kilobytes, rounded up; and DWORDs, as Settings reads them.
        Assert.Equal("5", Read(Entry, "EstimatedSize"));
        using (var key = Registry.CurrentUser.OpenSubKey(Entry)!)
        {
            Assert.Equal(RegistryValueKind.DWord, key.GetValueKind("EstimatedSize"));
            Assert.Equal(1, key.GetValue("NoModify"));
            Assert.Equal(1, key.GetValue("NoRepair"));
            Assert.Matches("^20[0-9]{6}$", (string)key.GetValue("InstallDate")!);
        }
        Assert.Equal(App, Read(Entry, "CisApp"));

        Assert.False(WinUninstall.Register(_app, AppId, App, "Notes Inc.", 5000, _keys.Uninstall));
    }

    [Fact]
    public void The_entry_follows_the_app_as_it_is_now_keeps_the_day_it_was_installed_and_one_another_program_holds_is_left_alone()
    {
        Assert.True(WinUninstall.Register(_app, AppId, App, "Notes Inc.", 5000, _keys.Uninstall));
        using (var key = Registry.CurrentUser.OpenSubKey(Entry, writable: true)!)
            key.SetValue("InstallDate", "20250101");
        var moved = _app with { Path = System.IO.Path.Combine(_folder, "Elsewhere", App), Version = "1.5.0" };
        Assert.True(WinUninstall.Register(moved, AppId, App, null, 9000, _keys.Uninstall));
        Assert.Equal("1.5.0", Read(Entry, "DisplayVersion"));
        Assert.Equal(moved.Path, Read(Entry, "InstallLocation"));
        Assert.Equal($"\"{moved.ExecutablePath}\" --cis-uninstall", Read(Entry, "UninstallString"));
        Assert.Null(Read(Entry, "Publisher"));
        Assert.Equal("9", Read(Entry, "EstimatedSize"));
        Assert.Equal("20250101", Read(Entry, "InstallDate"));

        // An installer's entry of the same id isn't the app's to change.
        var installed = $@"{_keys.Uninstall}\dev.cis.other";
        using (var key = Registry.CurrentUser.CreateSubKey(installed))
            key.SetValue("DisplayName", "Installed by MSI");
        Assert.False(WinUninstall.Register(_app, "dev.cis.other", App, null, 1, _keys.Uninstall));
        Assert.Equal("Installed by MSI", Read(installed, "DisplayName"));
        Assert.Null(Read(installed, "UninstallString"));
    }

    [Fact]
    public void The_size_is_the_bytes_of_the_apps_files_not_through_links_and_the_publisher_the_company_its_program_names()
    {
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(_folder, "outside")).FullName;
        File.WriteAllBytes(System.IO.Path.Combine(outside, "big.bin"), new byte[100_000]);
        Directory.CreateDirectory(System.IO.Path.Combine(_app.Path, "lib"));
        File.WriteAllBytes(System.IO.Path.Combine(_app.Path, "lib", "more.dll"), new byte[500]);
        UpdateInstallerTests.Junction(System.IO.Path.Combine(_app.Path, "link"), outside);
        try
        {
            Assert.Equal(5500, WinUninstall.SizeOf(_app.Path));
        }
        finally
        {
            Directory.Delete(System.IO.Path.Combine(_app.Path, "link"));
        }

        Assert.Equal("Microsoft Corporation", WinUninstall.PublisherOf(UpdateInstallerTests.SignedProgram));
        // A program whose version information names no company, or only itself, names nobody.
        Assert.Null(WinUninstall.PublisherOf(Executable));
    }

    /// <summary>
    /// Writes what the app, and another app beside it, register: schemes, document types (one an earlier version wrote),
    /// the toasts' keys and icon, the value opened at login, and the entry.
    /// </summary>
    private void RegisterBoth()
    {
        Assert.True(WinUrlSchemes.Register(["cis-notes"], App, Executable, _keys.Classes));
        Assert.True(WinUrlSchemes.Register(["other-notes"], Other, @"C:\Other\Other.exe", _keys.Classes));
        // .text has an app of its own, which stays its.
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_keys.Classes}\.text"))
            key.SetValue("", "txtfile");
        Assert.True(WinDocumentTypes.Register([new("CisNotes.Note", "Note", ["note"], true), new("CisNotes.Text", "Text", ["txt", "text"], true)],
            App, Executable, AppId, _keys.Classes));
        Assert.True(WinDocumentTypes.Register([new("OtherNotes.Text", "Text", ["txt"], false)], Other, @"C:\Other\Other.exe", null, _keys.Classes));
        // A type an earlier version declared.
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_keys.Classes}\CisNotes.Old"))
            key.SetValue("CisApp", App);
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_keys.Classes}\.old"))
            key.SetValue("", "CisNotes.Old");
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_keys.Classes}\.old\OpenWithProgids"))
            key.SetValue("CisNotes.Old", Array.Empty<byte>(), RegistryValueKind.None);

        // The program has no icon: the file is written as the app would have.
        Assert.True(WinNotificationRegistration.Register(AppId, App, Executable, Icons, _keys.Classes));
        Directory.CreateDirectory(Icons);
        File.WriteAllBytes(System.IO.Path.Combine(Icons, ClassId + ".ico"), [0, 0, 1, 0]);

        using (var run = Registry.CurrentUser.CreateSubKey(_keys.Run))
        {
            run.SetValue(App, WinLaunchAtLogin.Command(Executable));
            run.SetValue(Other, WinLaunchAtLogin.Command(@"C:\Other\Other.exe"));
        }
        using (var approved = Registry.CurrentUser.CreateSubKey(_keys.StartupApproved))
            approved.SetValue(App, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.True(WinUninstall.Register(_app, AppId, App, null, 5000, _keys.Uninstall));
    }

    private static string ClassId => WinNotificationActivator.ClassIdOf(AppId).ToString("B").ToUpperInvariant();

    [Fact]
    public void Removing_takes_away_every_key_the_app_wrote_and_its_names_in_the_extensions_and_leaves_another_apps()
    {
        RegisterBoth();
        Assert.True(WinUninstall.RemoveRegistrations(App, AppId, Executable, _keys, Icons));

        var classes = _keys.Classes;
        Assert.False(Exists($@"{classes}\cis-notes"));
        Assert.False(Exists($@"{classes}\CisNotes.Note"));
        Assert.False(Exists($@"{classes}\CisNotes.Text"));
        Assert.False(Exists($@"{classes}\CisNotes.Old"));
        Assert.False(Exists($@"{classes}\AppUserModelId\{AppId}"));
        Assert.False(Exists($@"{classes}\CLSID\{ClassId}"));
        Assert.False(File.Exists(System.IO.Path.Combine(Icons, ClassId + ".ico")));
        // Extensions only the app's keys were in go; one with another app's keeps that.
        Assert.False(Exists($@"{classes}\.note"));
        Assert.False(Exists($@"{classes}\.old"));
        Assert.Null(Read($@"{classes}\.txt", ""));
        using (var list = Registry.CurrentUser.OpenSubKey($@"{classes}\.txt\OpenWithProgids")!)
            Assert.Equal(["OtherNotes.Text"], list.GetValueNames());
        Assert.Equal("txtfile", Read($@"{classes}\.text", ""));
        Assert.False(Exists($@"{classes}\.text\OpenWithProgids"));
        Assert.Null(Read(_keys.Run, App));
        Assert.Null(Read(_keys.StartupApproved, App));
        Assert.False(Exists(Entry));

        // The other app's are as they were.
        Assert.Equal(Other, Read($@"{classes}\other-notes", "CisApp"));
        Assert.Equal(Other, Read($@"{classes}\OtherNotes.Text", "CisApp"));
        Assert.Equal(WinLaunchAtLogin.Command(@"C:\Other\Other.exe"), Read(_keys.Run, Other));

        Assert.False(WinUninstall.RemoveRegistrations(App, AppId, Executable, _keys, Icons));
    }

    [Fact]
    public void The_value_opened_at_login_goes_only_where_it_runs_this_copy_of_the_app()
    {
        using (var run = Registry.CurrentUser.CreateSubKey(_keys.Run))
            run.SetValue(App, WinLaunchAtLogin.Command(@"D:\Apps\Cis Notes\Notes.exe"));
        Assert.False(WinUninstall.RemoveRegistrations(App, AppId, Executable, _keys, Icons));
        Assert.Equal(WinLaunchAtLogin.Command(@"D:\Apps\Cis Notes\Notes.exe"), Read(_keys.Run, App));
    }

    private sealed class Recorded
    {
        public List<AlertOptions> Asked { get; } = [];
        public List<string> Cleared { get; } = [];
        public List<string> Removed { get; } = [];
        public int Changed { get; set; }
    }

    private WinUninstall Uninstall(Recorded recorded, Func<int, IReadOnlyList<nint>> otherRuns, Func<int, int> answer)
    {
        var looks = 0;
        return new WinUninstall(App, AppId, Executable, _app, _keys, Icons,
            () => otherRuns(looks++),
            options =>
            {
                recorded.Asked.Add(options);
                return answer(recorded.Asked.Count);
            },
            recorded.Cleared.Add, () => recorded.Changed++, recorded.Removed.Add, [ShortcutFolder]);
    }

    [Fact]
    public void While_the_app_runs_it_asks_to_quit_it_and_cancelling_leaves_everything_as_it_was()
    {
        RegisterBoth();
        var recorded = new Recorded();
        Assert.False(Uninstall(recorded, _ => [1], _ => 1).Run());

        var asked = Assert.Single(recorded.Asked);
        Assert.Equal("Quit Cis Notes to uninstall it", asked.Title);
        Assert.Equal(["Try Again", "Cancel"], asked.Buttons.Select(button => button.Text));
        Assert.True(asked.Buttons[1].IsCancel);
        Assert.Empty(recorded.Cleared);
        Assert.Empty(recorded.Removed);
        Assert.Equal(0, recorded.Changed);
        Assert.True(Exists(Entry));
        Assert.True(Exists($@"{_keys.Classes}\cis-notes"));
    }

    [Fact]
    public void Once_the_app_is_quit_it_takes_the_shells_things_then_the_keys_then_the_folder_after_exit_with_what_an_update_left()
    {
        RegisterBoth();
        var leftover = Directory.CreateDirectory(System.IO.Path.Combine(_folder, $".{App}.cis-update-0123456789ab")).FullName;
        var recorded = new Recorded();
        // Open when asked first; quit before the user tries again.
        Assert.True(Uninstall(recorded, look => look == 0 ? [1] : [], _ => 0).Run());

        Assert.Single(recorded.Asked);
        Assert.Equal([AppId], recorded.Cleared);
        Assert.Equal(1, recorded.Changed);
        Assert.False(Exists(Entry));
        Assert.False(Exists($@"{_keys.Classes}\cis-notes"));
        Assert.Equal([_app.Path], recorded.Removed);
        // The folder itself goes after exit, not now: its program is what runs.
        Assert.True(Directory.Exists(_app.Path));
        Assert.False(Directory.Exists(leftover));
    }

    [Fact]
    public void The_uninstall_is_a_system_run_opening_nothing()
    {
        Assert.Equal((WinSystemRun.UninstallSwitch, (string?)null), WinSystemRun.Read(@"""C:\Apps\Cis Notes\Notes.exe"" --cis-uninstall"));
        Assert.True(WinPlatform.OpenedBySystem(["--cis-uninstall"], out var files, out var links));
        Assert.Empty(files);
        Assert.Empty(links);
    }

    [Fact]
    public void Its_capabilities_name_what_it_can_be_the_default_for_and_go_with_it()
    {
        WinDocumentTypes.DocumentType[] types = [new("CisNotes.Note", "Note", ["note", "nte"], true)];
        string[] schemes = ["notes", "https"];
        var capabilities = $@"{_keys.Software}\Cis Apps\{App}\Capabilities";
        Assert.True(WinDocumentTypes.Register(types, App, Executable, AppId, _keys.Classes));
        Assert.True(WinDefaultPrograms.Register(schemes, types, App, Executable, _keys));

        Assert.Equal(capabilities, Read($@"{_keys.Software}\RegisteredApplications", App));
        Assert.Equal(App, Read(capabilities, "ApplicationName"));
        Assert.NotEmpty(Read(capabilities, "ApplicationDescription")!);
        Assert.Equal("CisNotes.Note", Read($@"{capabilities}\FileAssociations", ".note"));
        Assert.Equal("CisNotes.Note", Read($@"{capabilities}\FileAssociations", ".nte"));
        Assert.Equal("CisNotes.Link", Read($@"{capabilities}\URLAssociations", "https"));
        Assert.Equal("", Read($@"{_keys.Classes}\CisNotes.Link", "URL Protocol"));
        Assert.Equal($"\"{Executable}\" --cis-open-url \"%1\"", Read($@"{_keys.Classes}\CisNotes.Link\shell\open\command", ""));
        Assert.False(WinDefaultPrograms.Register(schemes, types, App, Executable, _keys));

        // A version that opens less says so.
        Assert.True(WinDefaultPrograms.Register(["notes"], types, App, Executable, _keys));
        Assert.Null(Read($@"{capabilities}\URLAssociations", "https"));
        Assert.Equal("CisNotes.Link", Read($@"{capabilities}\URLAssociations", "notes"));

        Assert.True(WinUninstall.RemoveRegistrations(App, AppId, Executable, _keys, Icons));
        Assert.Null(Read($@"{_keys.Software}\RegisteredApplications", App));
        Assert.False(Exists($@"{_keys.Software}\Cis Apps"));
        Assert.False(Exists($@"{_keys.Classes}\CisNotes.Link"));
    }

    [Fact]
    public void Another_programs_capabilities_of_the_same_name_stay()
    {
        var registered = $@"{_keys.Software}\RegisteredApplications";
        using (var key = Registry.CurrentUser.CreateSubKey(registered)) key.SetValue(App, @"Software\Other\Capabilities");
        Assert.False(WinDefaultPrograms.Register(["notes"], [], App, Executable, _keys));
        Assert.False(WinDefaultPrograms.Remove(App, _keys));
        Assert.Equal(@"Software\Other\Capabilities", Read(registered, App));
    }
}
