using System.Diagnostics;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// Updating an app's folder, on folders of the tests' own in a temporary folder: an app "Notes" whose program is a copy
/// of an unsigned program (this test run's own executable) or of one Microsoft signed (the <c>dotnet</c> host and the
/// runtime's library beside it), updated from archives made here. Nothing of the user's is touched, and nothing is
/// opened: the relaunch runs a script of the test's own.
/// </summary>
[Collection(nameof(CurrentFolder))]
public sealed class UpdateInstallerTests : IDisposable
{
    private const string Identifier = "org.example.notes";

    private readonly string _root = Directory.CreateTempSubdirectory("cis-update-").FullName;
    private readonly string _apps;

    public UpdateInstallerTests()
    {
        _apps = Directory.CreateDirectory(System.IO.Path.Combine(_root, "Apps")).FullName;
    }

    public void Dispose()
    {
        foreach (var folder in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) Directory.Delete(folder);
        }
        WinUpdateInstaller.DeleteQuietly(_root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The <c>dotnet</c> host running the tests: a program Microsoft signed.</summary>
    internal static string SignedProgram =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..", "dotnet.exe"));

    /// <summary>The runtime's library: a library Microsoft signed.</summary>
    internal static string SignedLibrary => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!, "coreclr.dll");

    /// <summary>This test run's own executable (the SDK's app host, not signed).</summary>
    internal static string UnsignedProgram =>
        System.IO.Path.Combine(AppContext.BaseDirectory, System.IO.Path.GetFileNameWithoutExtension(typeof(UpdateInstallerTests).Assembly.Location) + ".exe");

    private static string Description(string version, string identifier = Identifier, string executable = "Notes.exe") =>
        $$"""{"identifier":"{{identifier}}","name":"Notes","version":"{{version}}","executable":"{{executable}}"}""";

    /// <summary>The installed app: its folder with its program (a copy of <paramref name="program"/>), its description and a file.</summary>
    private string Installed(string version = "1.0", string? program = null, string name = "Notes")
    {
        var folder = Directory.CreateDirectory(System.IO.Path.Combine(_apps, name)).FullName;
        File.Copy(program ?? UnsignedProgram, System.IO.Path.Combine(folder, "Notes.exe"));
        File.WriteAllText(System.IO.Path.Combine(folder, WinAppFolder.MarkerName), Description(version));
        File.WriteAllText(System.IO.Path.Combine(folder, "greeting.txt"), $"Hello from {version}");
        return folder;
    }

    private WinUpdateInstaller Install(string version = "1.0", CodeSignature? signature = null, string name = "Notes") =>
        new(WinAppFolder.Read(Installed(version, name: name)), () => signature ?? CodeSignature.Unsigned);

    /// <summary>An archive of the app's folder at <paramref name="version"/>, with these files besides (path in the folder, its bytes).</summary>
    private string Archive(string version, string identifier = Identifier, string program = "", string executable = "Notes.exe",
        IEnumerable<(string Path, byte[] Bytes)>? more = null, string top = "Notes")
    {
        var path = System.IO.Path.Combine(_root, $"Notes-{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Add(zip, $"{top}/{executable}", File.ReadAllBytes(program.Length > 0 ? program : UnsignedProgram));
            Add(zip, $"{top}/{WinAppFolder.MarkerName}", Encoding.UTF8.GetBytes(Description(version, identifier, executable)));
            Add(zip, $"{top}/greeting.txt", Encoding.UTF8.GetBytes($"Hello from {version}"));
            Add(zip, $"{top}/assets/", []);
            Add(zip, $"{top}/assets/note.txt", "a note"u8.ToArray());
            foreach (var (name, bytes) in more ?? []) Add(zip, $"{top}/{name}", bytes);
        }
        return path;
    }

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name);
        if (name.EndsWith('/')) return;
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static byte[] Sha256(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static Task<IStagedUpdate> Stage(WinUpdateInstaller installer, string archive, CancellationToken cancellation, bool allowUnsigned = true) =>
        installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = allowUnsigned, ArchiveSha256 = Sha256(archive) }, cancellation);

    private string[] Leftovers(WinUpdateInstaller installer) =>
        Directory.GetDirectories(_apps, $".{System.IO.Path.GetFileName(installer.AppPath)}.cis-update-*", new EnumerationOptions { AttributesToSkip = 0 });

    private static string VersionOf(string folder) => WinAppFolder.Read(folder).Version;

    private static string Greeting(string folder) => File.ReadAllText(System.IO.Path.Combine(folder, "greeting.txt"));

    [Fact]
    public async Task A_newer_version_is_staged_checked_and_moved_into_the_apps_place()
    {
        var installer = Install();
        Assert.Null(installer.Refusal);

        using (var staged = await Stage(installer, Archive("2.0"), Token))
        {
            Assert.Equal("2.0", staged.Version);
            Assert.False(staged.IsInstalled);
            Assert.Equal("a note", File.ReadAllText(System.IO.Path.Combine(staged.BundlePath, "assets", "note.txt")));
            // The staging folder is hidden, beside the app.
            var staging = Assert.Single(Leftovers(installer));
            Assert.True((File.GetAttributes(staging) & FileAttributes.Hidden) != 0);
            // Nothing of the app changed yet.
            Assert.Equal("1.0", VersionOf(installer.AppPath));

            staged.Install();
            staged.Install();

            Assert.True(staged.IsInstalled);
            Assert.Equal("2.0", VersionOf(installer.AppPath));
            Assert.Equal("Hello from 2.0", Greeting(installer.AppPath));
            Assert.Equal("a note", File.ReadAllText(System.IO.Path.Combine(installer.AppPath, "assets", "note.txt")));
            // The old folder is kept in the staging folder, until the next run cleans up.
            Assert.Equal("1.0", VersionOf(System.IO.Path.Combine(staging, "old")));
            // In use: not cleaned up from under the run.
            installer.CleanUp();
            Assert.Single(Leftovers(installer));
        }
        // The run that staged it ended (its lock let go of): the next one removes the old folder.
        Assert.Single(Leftovers(installer));
        installer.CleanUp();
        Assert.Empty(Leftovers(installer));
        Assert.Equal("2.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task The_archive_staged_is_the_one_the_feed_names_and_nothing_is_unpacked_otherwise()
    {
        var installer = Install();
        var archive = Archive("2.0");
        var other = Archive("3.0");

        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() =>
            installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = Sha256(other) }, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Contains("SHA-256", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Leftovers(installer));

        // A code signature covers no more than the programs: no hash, no update, signed or not.
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true }, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("ArchiveSha256", refusal.Message, StringComparison.Ordinal);
        var signed = Install("1.0", WinCodeSigning.SignatureOf(SignedProgram), "Signed Notes");
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => signed.StageAsync(archive, null, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);

        await Assert.ThrowsAsync<ArgumentException>(() => installer.StageAsync(archive, new UpdateInstallOptions { ArchiveSha256 = new byte[31] }, Token));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_unsigned_app_is_updated_only_if_it_allows_it_and_before_anything_is_unpacked()
    {
        var installer = Install();
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token, allowUnsigned: false));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("AllowAdHocSigned", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Leftovers(installer));
    }

    [Fact]
    public async Task An_update_of_another_app_or_without_the_apps_program_is_refused()
    {
        var installer = Install();

        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", identifier: "org.example.other"), Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("org.example.other", refusal.Message, StringComparison.Ordinal);

        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", executable: "Renamed.exe"), Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Contains("Notes.exe", refusal.Message, StringComparison.Ordinal);

        // A folder that doesn't describe an app.
        var bare = System.IO.Path.Combine(_root, "bare.zip");
        using (var zip = ZipFile.Open(bare, ZipArchiveMode.Create)) Add(zip, "Notes/Notes.exe", File.ReadAllBytes(UnsignedProgram));
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, bare, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Contains(WinAppFolder.MarkerName, refusal.Message, StringComparison.Ordinal);

        // A program that isn't one.
        var text = System.IO.Path.Combine(_root, "notes.txt");
        File.WriteAllText(text, "not a program");
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", program: text), Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);

        Assert.Empty(Leftovers(installer));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task A_signed_app_takes_only_programs_its_publisher_signed()
    {
        var microsoft = WinCodeSigning.SignatureOf(SignedProgram);
        Assert.Equal(SignatureState.Signed, microsoft.State);
        var installer = Install("1.0", microsoft);
        var library = ("runtime/coreclr.dll", File.ReadAllBytes(SignedLibrary));

        using (var staged = await Stage(installer, Archive("2.0", program: SignedProgram, more: [library]), Token, allowUnsigned: false))
        {
            Assert.Equal("2.0", staged.Version);
        }

        // The program not signed.
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", more: [library]), Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("Notes.exe isn't signed", refusal.Message, StringComparison.Ordinal);

        // A library not signed, whatever its name says it is: a program is what starts as one.
        var plugin = ("plugins/helper.bin", File.ReadAllBytes(UnsignedProgram));
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", program: SignedProgram, more: [plugin]), Token));
        Assert.Contains("helper.bin", refusal.Message, StringComparison.Ordinal);

        // A signed program changed after it was signed.
        var tampered = System.IO.Path.Combine(_root, "tampered.exe");
        var bytes = File.ReadAllBytes(SignedProgram);
        bytes[bytes.Length / 3] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0", program: tampered), Token));
        Assert.Contains("doesn't hold", refusal.Message, StringComparison.Ordinal);

        // Another publisher's app: Microsoft's programs aren't its.
        var other = Install("1.0", new CodeSignature(SignatureState.Signed, "CN=Example Publisher, O=Example, C=US"), "Other Notes");
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(other, Archive("2.0", program: SignedProgram), Token));
        Assert.Contains("not by the app's publisher", refusal.Message, StringComparison.Ordinal);

        // An unsigned app may take signed programs, but not one whose signature is broken.
        var unsigned = Install(name: "Unsigned Notes");
        using (var staged = await Stage(unsigned, Archive("2.0", program: SignedProgram), Token)) Assert.Equal("2.0", staged.Version);
        await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(unsigned, Archive("2.0", program: tampered), Token));

        // A running app whose own signature is broken checks nothing against it.
        var broken = Install("1.0", new CodeSignature(SignatureState.Invalid, Problem: "it changed after it was signed"), "Broken Notes");
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(broken, Archive("2.0", program: SignedProgram), Token));
        Assert.Contains("own signature", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_update_not_installed_is_removed_when_let_go_of_and_a_cancelled_one_leaves_nothing()
    {
        var installer = Install();
        var staged = await Stage(installer, Archive("2.0"), Token);
        Assert.Single(Leftovers(installer));
        staged.Dispose();
        Assert.Empty(Leftovers(installer));
        Assert.Throws<ObjectDisposedException>(staged.Install);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Stage(installer, Archive("3.0"), cancelled.Token));
        Assert.Empty(Leftovers(installer));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public void Clean_up_removes_only_its_own_folders_and_never_follows_a_junction()
    {
        var installer = Install();
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(_root, "precious")).FullName;
        File.WriteAllText(System.IO.Path.Combine(outside, "keep.txt"), "keep");
        // A junction named as a staging folder, one with another name, a staging folder with a junction in it.
        Junction(System.IO.Path.Combine(_apps, ".Notes.cis-update-aaaaaaaaaaaa"), outside);
        var lookalike = Directory.CreateDirectory(System.IO.Path.Combine(_apps, ".Notes.cis-update-mine")).FullName;
        var leftover = Directory.CreateDirectory(System.IO.Path.Combine(_apps, ".Notes.cis-update-0123456789ab")).FullName;
        Junction(System.IO.Path.Combine(leftover, "link"), outside);
        var readOnly = System.IO.Path.Combine(leftover, "old.txt");
        File.WriteAllText(readOnly, "old");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);

        installer.CleanUp();

        Assert.False(Directory.Exists(leftover));
        Assert.True(Directory.Exists(lookalike));
        Assert.True(Directory.Exists(System.IO.Path.Combine(_apps, ".Notes.cis-update-aaaaaaaaaaaa")));
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(outside, "keep.txt")));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_app_that_cant_be_changed_where_it_is_is_refused_saying_why()
    {
        var installer = Install();
        // Denied what replacing the folder takes, as a folder in Program Files is (an elevated run is denied an explicit
        // denial too).
        var user = WindowsIdentity.GetCurrent().User!;
        var app = new DirectoryInfo(installer.AppPath);
        var denial = new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny);
        var parentDenial = new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        var security = app.GetAccessControl();
        security.AddAccessRule(denial);
        app.SetAccessControl(security);
        var parent = new DirectoryInfo(_apps);
        var parentSecurity = parent.GetAccessControl();
        parentSecurity.AddAccessRule(parentDenial);
        parent.SetAccessControl(parentSecurity);
        try
        {
            // A run holding the privilege to restore files (enabled, as in an administrator's ssh session) moves the folder
            // whatever its security says, and so may update it: nothing to refuse there.
            if (MovesAnyway(installer.AppPath)) Assert.Skip("This run may move any folder (its privilege to restore files is enabled), so no denial holds it back.");
            Assert.Contains("can't change the app", installer.Refusal, StringComparison.Ordinal);
            var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token));
            Assert.Equal(UpdateInstallProblem.CannotReplace, refusal.Problem);
            Assert.Empty(Leftovers(installer));
        }
        finally
        {
            security.RemoveAccessRule(denial);
            app.SetAccessControl(security);
            parentSecurity.RemoveAccessRule(parentDenial);
            parent.SetAccessControl(parentSecurity);
        }
        Assert.Null(installer.Refusal);

        // Opened through a junction, or moved away.
        var link = System.IO.Path.Combine(_root, "Linked");
        Junction(link, installer.AppPath);
        Assert.Contains("link", WinUpdateInstaller.RefusalFor(link), StringComparison.Ordinal);
        Directory.Move(installer.AppPath, installer.AppPath + " moved");
        Assert.Contains("isn't where it was", installer.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_programs_current_folder_in_the_app_fails_the_install_and_leaves_the_app_as_it_was()
    {
        var installer = Install();
        using var staged = await Stage(installer, Archive("2.0"), Token);
        using (var shell = HoldCurrentFolder(installer.AppPath))
        {
            var refusal = Assert.Throws<UpdateInstallException>(staged.Install);
            Assert.Equal(UpdateInstallProblem.Failed, refusal.Problem);
            Assert.Contains("another program has it open", refusal.Message, StringComparison.Ordinal);
            Assert.False(staged.IsInstalled);
            Assert.Equal("1.0", VersionOf(installer.AppPath));
            Assert.Equal("2.0", VersionOf(staged.BundlePath));
        }
        // Closed, the install goes through.
        staged.Install();
        Assert.Equal("2.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task The_apps_own_current_folder_in_it_is_moved_out_first()
    {
        var installer = Install();
        using var staged = await Stage(installer, Archive("2.0"), Token);
        var before = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = Directory.CreateDirectory(System.IO.Path.Combine(installer.AppPath, "assets")).FullName;
            staged.Install();
            Assert.Equal(_apps, System.IO.Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }
        Assert.Equal("2.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public void The_relaunch_opens_the_installed_program_in_its_folder_after_the_process_ends()
    {
        var folder = Installed();
        var marker = System.IO.Path.Combine(_root, "relaunched.txt");
        var recorder = RelaunchTests.Recorder(folder, marker);
        WinAfterExit? started = null;
        var installer = new WinUpdateInstaller(WinAppFolder.Read(folder), () => CodeSignature.Unsigned, (program, at) =>
        {
            Assert.Equal(System.IO.Path.Combine(folder, "Notes.exe"), program);
            // The program the test can watch, in the folder the app's would run in.
            return started = WinAfterExit.Relaunch(recorder, at);
        });

        _ = installer.RelaunchAfterExit();
        Assert.NotNull(started);
        Thread.Sleep(300);
        Assert.False(File.Exists(marker));
        started.CloseAsIfExited();
        Assert.Equal(0, started.Wait());
        var lines = RelaunchTests.WaitForMarker(marker);
        Assert.Equal(folder, lines[0], StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_archive_must_be_one_app_folder_of_plain_names()
    {
        Assert.Equal("Notes/a.txt", WinAppArchive.Normalize("Notes/a.txt"));
        Assert.Equal("Notes/sub", WinAppArchive.Normalize("Notes/sub/"));
        foreach (var name in (string[])["../x", "Notes/../../x", "/x", "Notes//x", "Notes/./x", "C:/x", "Notes/a:stream", "Notes/CON", "Notes/con.txt",
            "Notes/LPT1.dll", "Notes/COM¹", "Notes/x.", "Notes/x ", "Notes/a\u0001b", "Notes/a?b", "Notes/a*b", "Notes/a|b", "Notes/a<b", "Notes/a\"b", ""])
        {
            var refusal = Assert.Throws<UpdateInstallException>(() => WinAppArchive.Normalize(name));
            Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        }

        Assert.Contains("twice", Unpack(("Notes/A.txt", "a"), ("Notes/a.TXT", "b")), StringComparison.Ordinal);
        Assert.Contains("a file and a folder", Unpack(("Notes/x", "a"), ("Notes/x/y", "b")), StringComparison.Ordinal);
        Assert.Contains("a file and a folder", Unpack(("Notes/x/", ""), ("Notes/x", "b")), StringComparison.Ordinal);
        Assert.Contains("holds 'Notes' and 'Other'", Unpack(("Notes/a", "a"), ("Other/b", "b")), StringComparison.Ordinal);
        Assert.Contains("isn't in an app's folder", Unpack(("loose.txt", "a")), StringComparison.Ordinal);
        Assert.Contains("is empty", Unpack(), StringComparison.Ordinal);
        // A backslash is read as Windows would read it: '..\' is a way out.
        Assert.Contains("outside", Unpack(("Notes\\..\\..\\x", "a")), StringComparison.Ordinal);
        Assert.Contains("twice", Unpack(("Notes/sub/x", "a"), ("Notes\\sub\\x", "b")), StringComparison.Ordinal);
        // A symbolic link, as a Unix tool zips one.
        Assert.Contains("symbolic link", UnpackWithModes(("Notes/link", "target", 0xA1FF)), StringComparison.Ordinal);
        Assert.False(File.Exists(System.IO.Path.Combine(_root, "x")));
    }

    /// <summary>Unpacks an archive of these entries (name, text, Unix mode or 0) into a new folder; the refusal's message.</summary>
    private string UnpackWithModes(params (string Name, string Text, int Mode)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text, mode) in entries)
            {
                var entry = zip.CreateEntry(name);
                if (mode != 0) entry.ExternalAttributes = mode << 16;
                if (name.EndsWith('/')) continue;
                using var output = entry.Open();
                output.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        stream.Position = 0;
        var destination = Directory.CreateDirectory(System.IO.Path.Combine(_root, $"unpack-{Guid.NewGuid():N}")).FullName;
        var refusal = Assert.Throws<UpdateInstallException>(() => WinAppArchive.Extract(stream, destination, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        return refusal.Message;
    }

    private string Unpack(params (string Name, string Text)[] entries) => UnpackWithModes([.. entries.Select(e => (e.Name, e.Text, 0))]);

    [Fact]
    public void A_description_names_the_app_and_a_program_in_its_folder()
    {
        var app = WinAppFolder.Parse(@"C:\Apps\Notes", "\uFEFF{\"identifier\":\"org.example.notes\",\"name\":\"Notes\",\"version\":\"1.2.3\",\"executable\":\"Notes.exe\",\"later\":{\"x\":[1]}}"u8);
        Assert.Equal(("org.example.notes", "Notes", "1.2.3", "Notes.exe"), (app.Identifier, app.Name, app.Version, app.Executable));
        Assert.Equal(@"C:\Apps\Notes\Notes.exe", app.ExecutablePath);
        foreach (var json in (string[])[
            "[]", "{}", "not json",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0"}""",
            """{"identifier":"has space","name":"Notes","version":"1.0","executable":"Notes.exe"}""",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0","executable":"..\\Notes.exe"}""",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0","executable":"Notes.txt"}""",
            """{"identifier":"org.example.notes","name":"","version":"1.0","executable":"Notes.exe"}"""])
        {
            Assert.Throws<InvalidDataException>(() => WinAppFolder.Parse(@"C:\Apps\Notes", Encoding.UTF8.GetBytes(json)));
        }
        // The test run is the dotnet host's, not an app's folder.
        Assert.Null(WinAppFolder.OfRunningApp());
        Assert.Throws<FileNotFoundException>(() => WinAppFolder.Read(_root));
    }

    [Fact]
    public void A_signature_reads_as_signed_by_its_publisher_unsigned_or_broken()
    {
        var signed = WinCodeSigning.SignatureOf(SignedProgram);
        Assert.Equal(SignatureState.Signed, signed.State);
        Assert.Contains("O=Microsoft Corporation", signed.Publisher, StringComparison.Ordinal);
        Assert.Equal(signed.Publisher, WinCodeSigning.SignatureOf(SignedLibrary).Publisher);

        Assert.Equal(SignatureState.Unsigned, WinCodeSigning.SignatureOf(UnsignedProgram).State);
        var text = System.IO.Path.Combine(_root, "text.txt");
        File.WriteAllText(text, "text");
        Assert.Equal(SignatureState.Unsigned, WinCodeSigning.SignatureOf(text).State);

        var tampered = System.IO.Path.Combine(_root, "tampered.exe");
        var bytes = File.ReadAllBytes(SignedProgram);
        bytes[bytes.Length / 3] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);
        var broken = WinCodeSigning.SignatureOf(tampered);
        Assert.Equal(SignatureState.Invalid, broken.State);
        Assert.Equal("it changed after it was signed", broken.Problem);

        // A revoked certificate (a publisher's stolen key) is said as such, whichever provider reports it.
        Assert.Equal("its certificate was revoked", WinCodeSigning.Describe(Cis.Interop.Windows.WinTrust.CERT_E_REVOKED));
        Assert.Equal("its certificate was revoked", WinCodeSigning.Describe(Cis.Interop.Windows.WinTrust.CRYPT_E_REVOKED));
    }

    /// <summary>Whether this run can rename <paramref name="folder"/> (it is renamed back).</summary>
    private static bool MovesAnyway(string folder)
    {
        try
        {
            Directory.Move(folder, folder + " moved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        Directory.Move(folder + " moved", folder);
        return true;
    }

    /// <summary>A junction (which needs no privilege, unlike a symbolic link) at <paramref name="path"/> to <paramref name="target"/>.</summary>
    internal static void Junction(string path, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            ArgumentList = { "/d", "/c", "mklink", "/J", path, target },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    /// <summary>A command prompt whose current folder is <paramref name="folder"/>, until disposed.</summary>
    private static HeldShell HoldCurrentFolder(string folder)
    {
        var shell = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q /k")
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        Thread.Sleep(300);
        return new HeldShell(shell);
    }

    private sealed class HeldShell(Process shell) : IDisposable
    {
        public void Dispose()
        {
            shell.Kill();
            shell.WaitForExit();
            shell.Dispose();
        }
    }
}

/// <summary>Tests that set the process's current folder, which every thread shares, run alone.</summary>
[CollectionDefinition(nameof(CurrentFolder), DisableParallelization = true)]
public sealed class CurrentFolder;
