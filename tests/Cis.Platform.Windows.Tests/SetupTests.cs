using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The app's installer, installing an app of the tests' own into a temporary folder standing for the user's programs,
/// Start menu and desktop, and a key of the tests' own standing for the user's classes and installed apps (deleted
/// after): nothing of the user's is touched, nobody is asked and nothing is opened.
/// </summary>
[Collection(nameof(CurrentFolder))]
public sealed class SetupTests : IDisposable
{
    private const string AppId = "org.example.notes";

    private readonly string _folder = Directory.CreateTempSubdirectory("cis-setup-").FullName;
    private readonly string _root = $@"Software\Cis tests {Guid.NewGuid():N}";
    private readonly SetupPlaces _places;
    private readonly List<AlertOptions> _asked = [];
    private readonly List<string> _launched = [];
    private int _changed;
    private int _runs;
    private AlertResult _answer = new(0, false);

    public SetupTests() =>
        _places = new SetupPlaces(In("Programs"), In("Start menu"), In("Desktop"),
            new WinRegistrationKeys($@"{_root}\Classes", $@"{_root}\Run", $@"{_root}\StartupApproved", $@"{_root}\Uninstall", $@"{_root}\Software"));

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        WinUpdateInstaller.DeleteQuietly(_folder);
    }

    private string In(params string[] parts) => System.IO.Path.Combine([_folder, .. parts]);

    private string AppFolder => In("Programs", "Notes");

    private string Executable => System.IO.Path.Combine(AppFolder, "Notes.exe");

    private string StartMenu => In("Start menu", "Notes.lnk");

    private string Desktop => In("Desktop", "Notes.lnk");

    private string? Entry(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_places.Keys.Uninstall}\{AppId}");
        return key?.GetValue(name) as string;
    }

    private static MemoryStream Archive(string version, string identifier = AppId)
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] content)
            {
                using var stream = zip.CreateEntry("Notes/" + name).Open();
                stream.Write(content);
            }
            Add("Notes.exe", File.ReadAllBytes(UpdateInstallerTests.UnsignedProgram));
            Add("cis-app.json", Encoding.UTF8.GetBytes($$"""{"identifier":"{{identifier}}","name":"Notes","version":"{{version}}","executable":"Notes.exe"}"""));
            Add($"data/{version}.txt", Encoding.UTF8.GetBytes(version));
        }
        bytes.Position = 0;
        return bytes;
    }

    private SetupResult Install(string version, params string[] arguments) => Install(Archive(version), true, arguments);

    private SetupResult Install(MemoryStream archive, bool registers, params string[] arguments)
    {
        var options = SetupOptions.Read(arguments, out var problem);
        Assert.Null(problem);
        var app = new SetupApp("Notes", AppId, ["cis-notes"], [new("Notes.Note", "Note", ["note"], true)]);
        var setup = new WinSetup(app, options!, _places, registers, _ => _runs-- > 0 ? [1] : [],
            question =>
            {
                question.Validate();
                _asked.Add(question);
                return _answer;
            },
            () => _changed++, (program, _) => _launched.Add(program));
        var hash = SHA256.HashData(archive.GetBuffer().AsSpan(0, (int)archive.Length));
        return Apartment(() => setup.Run(archive, hash));
    }

    /// <summary>Runs <paramref name="work"/> as the installer does: in a single-threaded apartment.</summary>
    private static T Apartment<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    private static string? Target(string shortcut) => Apartment(() => WinShell.ShortcutTarget(shortcut));

    [Fact]
    public void It_asks_then_puts_the_app_among_the_users_programs_with_its_shortcuts_entry_and_types_and_opens_it()
    {
        _answer = new AlertResult(0, Suppressed: true);
        Assert.Equal(SetupResult.Installed, Install("1.0"));

        var question = Assert.Single(_asked);
        Assert.Equal("Install Notes 1.0?", question.Title);
        Assert.Contains(AppFolder, question.Message, StringComparison.Ordinal);
        Assert.Equal("Add a shortcut to the desktop", question.SuppressionText);

        Assert.Equal("1.0", WinAppFolder.Read(AppFolder).Version);
        Assert.Equal(["Notes"], Directory.GetFileSystemEntries(In("Programs")).Select(System.IO.Path.GetFileName));
        Assert.Equal(Executable, Target(StartMenu));
        Assert.Equal(Executable, Target(Desktop));
        Assert.Equal("Notes", Entry("DisplayName"));
        Assert.Equal("1.0", Entry("DisplayVersion"));
        Assert.Equal(AppFolder, Entry("CisSetupFolder"));
        using (var command = Registry.CurrentUser.OpenSubKey($@"{_places.Keys.Classes}\cis-notes\shell\open\command"))
            Assert.Equal($"\"{Executable}\" --cis-open-url \"%1\"", command?.GetValue(""));
        using (var note = Registry.CurrentUser.OpenSubKey($@"{_places.Keys.Classes}\Notes.Note"))
            Assert.NotNull(note);
        Assert.Equal(1, _changed);
        Assert.Equal([Executable], _launched);
    }

    [Fact]
    public void Cancelling_changes_nothing()
    {
        _answer = new AlertResult(1, true);
        Assert.Equal(SetupResult.Cancelled, Install("1.0"));
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
        Assert.Null(Entry("DisplayName"));
        Assert.Empty(_launched);
    }

    [Fact]
    public void Silent_it_asks_nothing_and_opens_nothing_and_updates_the_app_whole()
    {
        Assert.Equal(SetupResult.Installed, Install("1.0", "--silent"));
        Assert.False(File.Exists(Desktop));
        Assert.True(File.Exists(StartMenu));
        // The user deleted the Start menu's shortcut and wants one on the desktop: an update keeps both as they are.
        File.Delete(StartMenu);
        Assert.Equal(SetupResult.Installed, Install("1.0", "--silent", "--desktop-shortcut"));
        Assert.True(File.Exists(Desktop));

        Assert.Equal(SetupResult.Installed, Install("1.1", "--silent"));
        Assert.Equal("1.1", WinAppFolder.Read(AppFolder).Version);
        Assert.Equal("1.1", Entry("DisplayVersion"));
        // The old version's files went with it.
        Assert.Equal(["1.1.txt"], Directory.GetFiles(System.IO.Path.Combine(AppFolder, "data")).Select(System.IO.Path.GetFileName));
        Assert.False(File.Exists(StartMenu));
        Assert.Equal(Executable, Target(Desktop));
        Assert.Equal(["Notes"], Directory.GetFileSystemEntries(In("Programs")).Select(System.IO.Path.GetFileName));

        Assert.Empty(_asked);
        Assert.Empty(_launched);
        Assert.Equal(SetupResult.Installed, Install("1.1", "--silent", "--launch"));
        Assert.Equal([Executable], _launched);
    }

    [Fact]
    public void A_newer_version_is_replaced_only_when_the_user_or_the_command_line_says_so()
    {
        Assert.Equal(SetupResult.Installed, Install("2.0", "--silent"));
        Assert.Equal(SetupResult.NewerInstalled, Install("1.9", "--silent"));
        Assert.Equal("2.0", WinAppFolder.Read(AppFolder).Version);

        _answer = new AlertResult(1, false);
        Assert.Equal(SetupResult.Cancelled, Install("1.9"));
        Assert.Equal("Replace Notes 2.0 with the older 1.9?", Assert.Single(_asked).Title);
        Assert.True(_asked[0].Buttons[0].IsDestructive);

        Assert.Equal(SetupResult.Installed, Install("1.9", "--silent", "--downgrade"));
        Assert.Equal("1.9", WinAppFolder.Read(AppFolder).Version);
    }

    [Fact]
    public void While_the_app_is_open_it_asks_to_quit_it_and_silent_it_fails()
    {
        Assert.Equal(SetupResult.Installed, Install("1.0", "--silent"));
        _runs = 1;
        Assert.Equal(SetupResult.Running, Install("1.1", "--silent"));
        Assert.Equal("1.0", WinAppFolder.Read(AppFolder).Version);

        _runs = 1;
        Assert.Equal(SetupResult.Installed, Install("1.1", "--no-launch"));
        Assert.Equal(["Update Notes to 1.1?", "Quit Notes to install this version"], _asked.Select(question => question.Title));
        Assert.Equal("1.1", WinAppFolder.Read(AppFolder).Version);
        Assert.Empty(_launched);
    }

    [Fact]
    public void It_installs_where_it_is_told_and_updates_there_and_replaces_nothing_that_isnt_the_app()
    {
        var elsewhere = In("Tools", "My notes");
        Assert.Equal(SetupResult.Installed, Install("1.0", "--silent", "--folder", elsewhere));
        Assert.Equal(SetupResult.Installed, Install("1.1", "--silent"));
        Assert.Equal("1.1", WinAppFolder.Read(elsewhere).Version);
        Assert.False(Directory.Exists(AppFolder));
        // Gone from there, it is installed among the user's programs again.
        Directory.Delete(elsewhere, recursive: true);
        Directory.CreateDirectory(AppFolder);
        Assert.Equal(SetupResult.Installed, Install("1.1", "--silent"));
        Assert.Equal("1.1", WinAppFolder.Read(AppFolder).Version);

        var documents = Directory.CreateDirectory(In("Documents")).FullName;
        File.WriteAllText(System.IO.Path.Combine(documents, "mine.txt"), "mine");
        var refused = Assert.Throws<UpdateInstallException>(() => Install("1.2", "--silent", "--folder", documents));
        Assert.Contains("isn't Notes", refused.Message, StringComparison.Ordinal);
        Assert.Equal("mine", File.ReadAllText(System.IO.Path.Combine(documents, "mine.txt")));
    }

    [Fact]
    public void A_shortcut_of_the_same_name_that_opens_another_program_stays()
    {
        Directory.CreateDirectory(In("Start menu"));
        var other = Environment.ProcessPath!;
        _ = Apartment(() =>
        {
            WinShell.WriteShortcut(StartMenu, other, _folder, "org.example.other");
            return 0;
        });
        Assert.Equal(SetupResult.Installed, Install("1.0", "--silent"));
        Assert.Equal(other, Target(StartMenu), ignoreCase: true);

        // Uninstalling takes the shortcuts that open the app, whatever they are named, and no others.
        var renamed = In("Start menu", "My notes.lnk");
        _ = Apartment(() =>
        {
            WinShell.WriteShortcut(renamed, Executable, AppFolder, AppId);
            WinShell.RemoveShortcuts(In("Start menu"), Executable);
            WinShell.RemoveShortcuts(In("Nowhere"), Executable);
            return 0;
        });
        Assert.False(File.Exists(renamed));
        Assert.True(File.Exists(StartMenu));
    }

    [Fact]
    public void Without_registrations_only_the_folder_is_written()
    {
        Assert.Equal(SetupResult.Installed, Install(Archive("1.0"), false, "--silent", "--desktop-shortcut"));
        Assert.True(File.Exists(Executable));
        Assert.Null(Entry("DisplayName"));
        Assert.False(Directory.Exists(In("Start menu")));
        Assert.False(Directory.Exists(In("Desktop")));
    }

    [Fact]
    public void A_damaged_installer_and_another_apps_are_refused_before_anything_is_asked()
    {
        var archive = Archive("1.0");
        var setup = new WinSetup(new SetupApp("Notes", AppId, [], []), SetupOptions.Read([], out _)!, _places, true, _ => [], _ => throw new InvalidOperationException(), () => { }, (_, _) => { });
        var damaged = Assert.Throws<UpdateInstallException>(() => setup.Run(archive, new byte[32]));
        Assert.Contains("damaged", damaged.Message, StringComparison.Ordinal);
        var other = Assert.Throws<UpdateInstallException>(() => Install(Archive("1.0", "org.example.other"), true));
        Assert.Contains("another app", other.Message, StringComparison.Ordinal);
        Assert.Empty(_asked);
        Assert.False(Directory.Exists(In("Programs")));
    }

    [Fact]
    public void The_command_line_is_the_installers_own()
    {
        Assert.Equal(new SetupOptions(false, null, false, true, false), SetupOptions.Read([], out _));
        Assert.Equal(new SetupOptions(true, @"C:\Apps\Notes", true, true, true), SetupOptions.Read(["--silent", "--folder", @"C:\Apps\Notes\", "--desktop-shortcut", "--launch", "--downgrade"], out _));
        foreach (var arguments in (string[][])[["/S"], ["--folder"], ["--folder", "Notes"], ["--folder", @"C:\"], ["notes.txt"]])
        {
            Assert.Null(SetupOptions.Read(arguments, out var problem));
            Assert.NotNull(problem);
        }
        // The app never sees them, and opens nothing for the run.
        Assert.True(WinPlatform.OpenedBySystem([WinSetup.RunSwitch], out var files, out var links));
        Assert.Empty(files);
        Assert.Empty(links);
        Assert.False(WinSetup.IsThisRun);
    }

    [Theory]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("2", "1.9.9", 1)]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("1.0.1", "1.0.1.1", -1)]
    public void Versions_compare_by_their_numbers(string version, string other, int expected) =>
        Assert.Equal(expected, Math.Sign(WinSetup.Compare(version, other)));

    [Fact]
    public void A_segment_of_a_file_reads_as_a_stream_of_its_own()
    {
        var path = In("file.bin");
        File.WriteAllBytes(path, [0, 1, 2, 3, 4, 5, 6, 7]);
        using var file = File.OpenRead(path);
        using var segment = new SegmentStream(file, 2, 4);
        var bytes = new byte[8];
        Assert.Equal(4, segment.Read(bytes, 0, 8));
        Assert.Equal([2, 3, 4, 5], bytes[..4]);
        Assert.Equal(0, segment.Read(bytes, 0, 8));
        Assert.Equal(3, segment.Seek(-1, SeekOrigin.End));
        Assert.Equal(5, segment.ReadByte());
    }
}
