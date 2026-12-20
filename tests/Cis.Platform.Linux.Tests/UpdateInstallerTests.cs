using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Cis.Interop.Linux;
using Cis.Testing;
using Cis.Updates;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Updating an app's folder (<see cref="LinuxUpdateInstaller"/>), on folders of the tests' own in a temporary folder: an
/// app "Notes" whose program is a copy of a program of this machine (the test's own host), updated from archives made
/// here with <c>tar</c>, as a publisher makes them, or written entry by entry where an archive must hold what no tool
/// would put there. Nothing of the user's is touched, and nothing is opened: the relaunch runs a script of the test's own.
/// </summary>
public sealed class UpdateInstallerTests : IDisposable
{
    private const string Identifier = "org.example.notes";

    private const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode ReadOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string _root = Directory.CreateTempSubdirectory("cis-update-").FullName;
    private readonly string _apps;
    private readonly string _builds;

    public UpdateInstallerTests()
    {
        _apps = Directory.CreateDirectory(Path.Combine(_root, "Apps")).FullName;
        _builds = Directory.CreateDirectory(Path.Combine(_root, "builds")).FullName;
    }

    public void Dispose()
    {
        File.SetUnixFileMode(_apps, File.GetUnixFileMode(_apps) | UnixFileMode.UserWrite);
        LinuxUpdateInstaller.DeleteQuietly(_root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A program of this machine's (the test's host): what the app's executable is a copy of.</summary>
    private static string Program => Environment.ProcessPath!;

    /// <summary>Whether permissions hold this run back: root may write anywhere.</summary>
    private static bool IsRoot => Libc.getuid() == 0;

    private static string Description(string version, string identifier = Identifier, string executable = "notes") =>
        $$"""{"identifier":"{{identifier}}","name":"Notes","version":"{{version}}","executable":"{{executable}}"}""";

    /// <summary>
    /// The app's folder at <paramref name="version"/>, made in <paramref name="parent"/>: its program, description, a
    /// file and a folder of assets, a link among them, and a folder the user may only read.
    /// </summary>
    private static string Build(string parent, string version, string name = "Notes", string identifier = Identifier)
    {
        var folder = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.Copy(Program, Path.Combine(folder, "notes"));
        File.SetUnixFileMode(Path.Combine(folder, "notes"), Executable);
        File.WriteAllText(Path.Combine(folder, LinuxAppFolder.MarkerName), Description(version, identifier) + "\n");
        File.WriteAllText(Path.Combine(folder, "greeting.txt"), $"Hello from {version}");
        Directory.CreateDirectory(Path.Combine(folder, "assets"));
        File.WriteAllText(Path.Combine(folder, "assets", "note.txt"), "a note");
        File.CreateSymbolicLink(Path.Combine(folder, "current-note.txt"), "assets/note.txt");
        var docs = Directory.CreateDirectory(Path.Combine(folder, "docs")).FullName;
        File.WriteAllText(Path.Combine(docs, "read-me.txt"), "read me");
        File.SetUnixFileMode(docs, ReadOnlyFolder);
        return folder;
    }

    private string Installed(string version = "1.0", string name = "Notes") => Build(_apps, version, name);

    private LinuxUpdateInstaller Install(string version = "1.0", string name = "Notes", Func<string, IUpdateRelaunch>? relaunch = null,
        Func<string, string, int>? exchange = null) =>
        new(LinuxAppFolder.Read(Installed(version, name)), relaunch, exchange);

    /// <summary>
    /// The app's folder at <paramref name="version"/>, changed by <paramref name="change"/>, archived with its folder by
    /// <c>tar -czf</c>, as a publisher hands it out.
    /// </summary>
    private string Archive(string version, string identifier = Identifier, Action<string>? change = null)
    {
        var source = Directory.CreateDirectory(Path.Combine(_builds, $"src-{Guid.NewGuid():N}")).FullName;
        var folder = Build(source, version, identifier: identifier);
        change?.Invoke(folder);
        var archive = Path.Combine(_builds, $"Notes-{version}-{Guid.NewGuid():N}.tar.gz");
        Run("tar", "-czf", archive, "-C", source, "Notes");
        return archive;
    }

    private static void Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{program} failed: {error}");
    }

    private static byte[] Sha256(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static Task<IStagedUpdate> Stage(LinuxUpdateInstaller installer, string archive, CancellationToken cancellation, bool allow = true) =>
        installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = allow, ArchiveSha256 = Sha256(archive) }, cancellation);

    private string[] Leftovers(LinuxUpdateInstaller installer) =>
        Directory.GetDirectories(_apps, $".{Path.GetFileName(installer.AppPath)}.cis-update-*", new EnumerationOptions { AttributesToSkip = 0 });

    private static string VersionOf(string folder) => LinuxAppFolder.Read(folder).Version;

    private static string Greeting(string folder) => File.ReadAllText(Path.Combine(folder, "greeting.txt"));

    [Fact]
    public async Task A_newer_version_is_staged_checked_and_swapped_into_the_apps_place()
    {
        var installer = Install();
        Assert.Null(installer.Refusal);

        using (var staged = await Stage(installer, Archive("2.0"), Token))
        {
            Assert.Equal("2.0", staged.Version);
            Assert.False(staged.IsInstalled);
            // The staging folder is hidden (its name starts with a dot), beside the app, and only the user may open it.
            var staging = Assert.Single(Leftovers(installer));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(staging));
            Assert.StartsWith(staging + "/", staged.BundlePath, StringComparison.Ordinal);
            // Nothing of the app changed yet.
            Assert.Equal("1.0", VersionOf(installer.AppPath));

            staged.Install();
            staged.Install();

            Assert.True(staged.IsInstalled);
            Assert.Equal("2.0", VersionOf(installer.AppPath));
            Assert.Equal("Hello from 2.0", Greeting(installer.AppPath));
            // As the archive had it: the program runnable, the link a link; a folder it gives as read-only is still the
            // owner's to change, so the next update can move it.
            Assert.Equal(Executable, File.GetUnixFileMode(Path.Combine(installer.AppPath, "notes")));
            Assert.Equal("assets/note.txt", new FileInfo(Path.Combine(installer.AppPath, "current-note.txt")).LinkTarget);
            Assert.Equal("a note", File.ReadAllText(Path.Combine(installer.AppPath, "current-note.txt")));
            Assert.Equal(Executable, File.GetUnixFileMode(Path.Combine(installer.AppPath, "docs")));
            Assert.Equal("read me", File.ReadAllText(Path.Combine(installer.AppPath, "docs", "read-me.txt")));
            // The old folder is kept in the staging folder, until the next run cleans up.
            Assert.Equal("1.0", VersionOf(Path.Combine(staging, "old")));
            // In use: not cleaned up from under the run.
            installer.CleanUp();
            Assert.Single(Leftovers(installer));
        }
        // The run that staged it ended (its lock let go of): the next one removes the old folder, read-only parts and all.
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

        // An archive cut short (a download interrupted) isn't the one the feed names.
        var cut = Path.Combine(_builds, "cut.tar.gz");
        var bytes = File.ReadAllBytes(archive);
        File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() =>
            installer.StageAsync(cut, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = Sha256(archive) }, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        // And one the feed names but that is cut short itself is refused as it is read, leaving nothing.
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, cut, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Empty(Leftovers(installer));

        // Linux has no code signatures: no hash, no update.
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true }, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("ArchiveSha256", refusal.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentException>(() => installer.StageAsync(archive, new UpdateInstallOptions { ArchiveSha256 = new byte[31] }, Token));
        await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(Path.Combine(_builds, "missing.tar.gz"),
            new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = new byte[32] }, Token));
        Assert.Empty(Leftovers(installer));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_app_is_updated_only_if_it_allows_its_feeds_signature_to_be_the_only_proof()
    {
        var installer = Install();
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token, allow: false));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("AllowAdHocSigned", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Leftovers(installer));
    }

    [Fact]
    public async Task An_update_of_another_app_or_without_the_apps_program_is_refused()
    {
        var installer = Install();

        async Task<UpdateInstallException> Refused(string archive)
        {
            var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token));
            Assert.Empty(Leftovers(installer));
            return refusal;
        }

        var another = await Refused(Archive("2.0", identifier: "org.example.other"));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, another.Problem);
        Assert.Contains("org.example.other", another.Message, StringComparison.Ordinal);

        // Another executable named.
        var renamed = await Refused(Archive("2.0", change: folder => File.WriteAllText(Path.Combine(folder, LinuxAppFolder.MarkerName), Description("2.0", executable: "renamed"))));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, renamed.Problem);
        Assert.Contains("no program notes", renamed.Message, StringComparison.Ordinal);

        // A folder that doesn't describe an app.
        var bare = await Refused(Archive("2.0", change: folder => File.Delete(Path.Combine(folder, LinuxAppFolder.MarkerName))));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, bare.Problem);
        Assert.Contains(LinuxAppFolder.MarkerName, bare.Message, StringComparison.Ordinal);

        // A program that isn't one, one the user may not run, one that is a link (to the system's program, say).
        var text = await Refused(Archive("2.0", change: folder => File.WriteAllText(Path.Combine(folder, "notes"), "not a program")));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, text.Problem);
        var notRunnable = await Refused(Archive("2.0", change: folder => File.SetUnixFileMode(Path.Combine(folder, "notes"), UnixFileMode.UserRead | UnixFileMode.UserWrite)));
        Assert.Contains("no program notes", notRunnable.Message, StringComparison.Ordinal);
        var link = await Refused(Archive("2.0", change: folder =>
        {
            File.Delete(Path.Combine(folder, "notes"));
            File.CreateSymbolicLink(Path.Combine(folder, "notes"), "greeting.txt");
        }));
        Assert.Contains("no program notes", link.Message, StringComparison.Ordinal);

        // A program for another processor: its ELF header names another machine.
        var other = await Refused(Archive("2.0", change: folder =>
        {
            var program = Path.Combine(folder, "notes");
            var bytes = File.ReadAllBytes(program);
            var machine = BitConverter.ToUInt16(bytes, 18);
            BitConverter.TryWriteBytes(bytes.AsSpan(18), (ushort)(machine == 183 ? 62 : 183));
            File.WriteAllBytes(program, bytes);
        }));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, other.Problem);
        Assert.Contains("another processor", other.Message, StringComparison.Ordinal);

        Assert.Equal("1.0", VersionOf(installer.AppPath));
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
    public void Clean_up_removes_only_its_own_folders_and_never_follows_a_link()
    {
        var installer = Install();
        var outside = Directory.CreateDirectory(Path.Combine(_root, "precious")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        // A link named as a staging folder, one with another name, a staging folder with a link in it and a folder the
        // user may only read.
        Directory.CreateSymbolicLink(Path.Combine(_apps, ".Notes.cis-update-aaaaaaaaaaaa"), outside);
        var lookalike = Directory.CreateDirectory(Path.Combine(_apps, ".Notes.cis-update-mine")).FullName;
        var leftover = Directory.CreateDirectory(Path.Combine(_apps, ".Notes.cis-update-0123456789ab")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(leftover, "link"), outside);
        var readOnly = Directory.CreateDirectory(Path.Combine(leftover, "old", "docs")).FullName;
        File.WriteAllText(Path.Combine(readOnly, "old.txt"), "old");
        File.SetUnixFileMode(readOnly, ReadOnlyFolder);

        installer.CleanUp();

        Assert.False(Directory.Exists(leftover));
        Assert.True(Directory.Exists(lookalike));
        Assert.NotNull(new DirectoryInfo(Path.Combine(_apps, ".Notes.cis-update-aaaaaaaaaaaa")).LinkTarget);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_app_that_cant_be_changed_where_it_is_is_refused_saying_why()
    {
        var installer = Install();
        // Installed by the system's package manager.
        Assert.Contains("package manager", LinuxUpdateInstaller.RefusalFor("/usr/lib"), StringComparison.Ordinal);
        Assert.Contains("package manager", LinuxUpdateInstaller.RefusalFor("/usr/share"), StringComparison.Ordinal);
        Assert.DoesNotContain("package manager", LinuxUpdateInstaller.RefusalFor("/usr/local") ?? "", StringComparison.Ordinal);
        // On a file system mounted read-only (any of this machine's: /sys or a firmware's mount, say).
        if (ReadOnlyMount() is { } readOnly)
        {
            Assert.Contains("disk that can't be changed", LinuxUpdateInstaller.RefusalFor(readOnly), StringComparison.Ordinal);
        }

        if (!IsRoot)
        {
            // The folder it is in, which the user may not change: no staging folder can be made there, nor the app moved.
            File.SetUnixFileMode(_apps, ReadOnlyFolder);
            try
            {
                Assert.Contains("can't change the app", installer.Refusal, StringComparison.Ordinal);
                var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token));
                Assert.Equal(UpdateInstallProblem.CannotReplace, refusal.Problem);
                Assert.Empty(Leftovers(installer));
            }
            finally
            {
                File.SetUnixFileMode(_apps, ReadOnlyFolder | UnixFileMode.UserWrite);
            }
            Assert.Null(installer.Refusal);

            // The app's folder, which moving it changes (its '..').
            File.SetUnixFileMode(installer.AppPath, ReadOnlyFolder);
            Assert.Contains("can't change the app", installer.Refusal, StringComparison.Ordinal);
            File.SetUnixFileMode(installer.AppPath, Executable);
            Assert.Null(installer.Refusal);
        }

        // Opened through a link, or moved away.
        var link = Path.Combine(_root, "Linked");
        Directory.CreateSymbolicLink(link, installer.AppPath);
        Assert.Contains("link", LinuxUpdateInstaller.RefusalFor(link), StringComparison.Ordinal);
        Directory.Move(installer.AppPath, installer.AppPath + " moved");
        Assert.Contains("isn't where it was", installer.Refusal, StringComparison.Ordinal);
    }

    /// <summary>A folder this machine mounts read-only, outside /usr, that its kernel says is (null if there is none).</summary>
    private static string? ReadOnlyMount()
    {
        foreach (var line in File.ReadLines("/proc/self/mounts"))
        {
            var fields = line.Split(' ');
            if (fields.Length < 4 || !fields[3].Split(',').Contains("ro")) continue;
            // Spaces and the like are escaped as \040: such a mount is skipped.
            var mount = fields[1];
            if (mount.Contains('\\', StringComparison.Ordinal) || mount == "/" || mount == "/usr" || mount.StartsWith("/usr/", StringComparison.Ordinal)) continue;
            if (Directory.Exists(mount) && Libc.FileSystemOf(mount, out _) is { } fileSystem && (fileSystem.Flag & Libc.ST_RDONLY) != 0) return mount;
        }
        return null;
    }

    [Fact]
    public async Task A_swap_that_fails_leaves_the_app_as_it_was_and_can_be_tried_again()
    {
        if (IsRoot) Assert.Skip("Root may write anywhere, so nothing holds the swap back.");
        var installer = Install();
        using var staged = await Stage(installer, Archive("2.0"), Token);
        // The staged folder's folder may not be changed: it can't be moved out of there.
        var parent = Path.GetDirectoryName(staged.BundlePath)!;
        File.SetUnixFileMode(parent, ReadOnlyFolder);
        try
        {
            var refusal = Assert.Throws<UpdateInstallException>(staged.Install);
            Assert.Equal(UpdateInstallProblem.Failed, refusal.Problem);
            Assert.False(staged.IsInstalled);
            Assert.Equal("1.0", VersionOf(installer.AppPath));
            Assert.Equal("2.0", VersionOf(staged.BundlePath));
        }
        finally
        {
            File.SetUnixFileMode(parent, Executable);
        }
        staged.Install();
        Assert.Equal("2.0", VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task Without_the_exchange_two_renames_put_it_in_place_and_the_first_is_undone_if_the_second_fails()
    {
        var calls = 0;
        // A file system that can't exchange two folders answers EINVAL.
        var installer = Install(exchange: (_, _) =>
        {
            calls++;
            return Libc.EINVAL;
        });
        using (var staged = await Stage(installer, Archive("2.0"), Token))
        {
            staged.Install();
            Assert.Equal(1, calls);
            Assert.Equal("2.0", VersionOf(installer.AppPath));
            Assert.Equal("1.0", VersionOf(Path.Combine(Assert.Single(Leftovers(installer)), "old")));
        }
        installer.CleanUp();

        if (IsRoot) return;
        using var failing = await Stage(installer, Archive("3.0"), Token);
        var parent = Path.GetDirectoryName(failing.BundlePath)!;
        File.SetUnixFileMode(parent, ReadOnlyFolder);
        try
        {
            // The app moved aside, the new one not moved in: the app moved back.
            var refusal = Assert.Throws<UpdateInstallException>(failing.Install);
            Assert.Equal(UpdateInstallProblem.Failed, refusal.Problem);
            Assert.False(failing.IsInstalled);
            Assert.Equal("2.0", VersionOf(installer.AppPath));
        }
        finally
        {
            File.SetUnixFileMode(parent, Executable);
        }
    }

    [Fact]
    public void The_relaunch_runs_the_installed_program_after_the_process_ends()
    {
        var folder = Installed();
        // The program the test can watch, as the app's program (the default relaunch runs it).
        var marker = Path.Combine(_root, "relaunched.txt");
        File.Delete(Path.Combine(folder, "notes"));
        File.Copy(RelaunchTests.Recorder(_root, marker), Path.Combine(folder, "notes"));
        File.SetUnixFileMode(Path.Combine(folder, "notes"), Executable);
        var installer = new LinuxUpdateInstaller(LinuxAppFolder.Read(folder));

        var relaunch = Assert.IsType<LinuxRelaunch>(installer.RelaunchAfterExit());
        try
        {
            Thread.Sleep(300);
            Assert.False(File.Exists(marker));
            relaunch.CloseAsIfExited();
            Assert.Equal(0, relaunch.Wait());
        }
        finally
        {
            // Not left to run when the test host ends (it does nothing once closed).
            relaunch.Cancel();
        }
        Assert.Equal(Environment.GetEnvironmentVariable("HOME"), RelaunchTests.WaitForMarker(marker)[0]);
    }

    /// <summary>
    /// The whole way, as an app goes it (<c>UpdateCenter</c>): its publisher's signed feed and the archive served from a
    /// loopback server, checked and downloaded by <see cref="UpdateClient"/>, a download that keeps breaking, then one
    /// that comes whole, staged with the feed's hash, installed, the app run again from its folder, and the next run's
    /// clean-up.
    /// </summary>
    [Fact]
    public async Task An_update_from_its_signed_feed_is_downloaded_installed_and_run()
    {
        var marker = Path.Combine(_root, "relaunched.txt");
        var archivePath = Archive("2.0", change: folder =>
        {
            // Run by the relaunch here in place of the program: it says which version's folder it is in.
            var record = Path.Combine(folder, "record.sh");
            File.WriteAllText(record, "#!/bin/sh\ncat \"$(dirname \"$0\")/greeting.txt\" > \"$1.part\" && mv \"$1.part\" \"$1\"\n");
            File.SetUnixFileMode(record, Executable);
        });
        var archive = File.ReadAllBytes(archivePath);
        LinuxRelaunch? relaunched = null;
        var installer = Install(relaunch: program =>
        {
            Assert.Equal(Path.Combine(_apps, "Notes", "notes"), program);
            return relaunched = LinuxRelaunch.Start(Path.Combine(Path.GetDirectoryName(program)!, "record.sh"), [marker]);
        });

        using var publisher = UpdateSigningKey.Create();
        using var stranger = UpdateSigningKey.Create();
        byte[] feed = [];
        var breaking = true;
        var requests = 0;
        await using var server = new LoopbackServer(request => request.Path switch
        {
            "/feed.json" => new LoopbackResponse { Body = feed },
            // While breaking: the first try brings a part, every later one nothing.
            "/Notes.tar.gz" => LoopbackServer.Serve(request, archive, breaking ? (Interlocked.Increment(ref requests) == 1 ? archive.Length / 3 : 0) : null),
            _ => new LoopbackResponse { Status = 404 },
        });
        var feedAddress = new Uri(server.Address, "feed.json");
        var release = new UpdateRelease(UpdateVersion.Parse("2.0.0"),
            [new UpdateAsset(UpdatePlatform.Current[0], new Uri(server.Address, "Notes.tar.gz"), archive.Length, SHA256.HashData(archive))]);
        var json = new UpdateFeed(Identifier, [release]).ToJson(feedAddress);
        using var http = new HttpClient();
        UpdateOptions Options(UpdatePublicKey trusted) => new()
        {
            Feed = feedAddress,
            App = Identifier,
            CurrentVersion = UpdateVersion.Parse("1.0.0"),
            TrustedKeys = [trusted],
        };

        // A feed signed by a key the app doesn't trust is refused before anything in it is read.
        feed = SignedFeed.Create(json, [stranger]);
        var untrusted = await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(Options(publisher.PublicKey), http).CheckAsync(Token));
        Assert.Equal(UpdateProblem.UntrustedFeed, untrusted.Problem);

        feed = SignedFeed.Create(json, [publisher]);
        var client = new UpdateClient(Options(publisher.PublicKey), http);
        var update = (await client.CheckAsync(Token)).Update;
        Assert.NotNull(update);
        Assert.Equal("2.0.0", update.Version.ToString());

        // The download keeps breaking: it stops, nothing is staged, and the app is as it was.
        var downloads = Path.Combine(_root, "downloads");
        var interrupted = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(update, downloads, cancellation: Token));
        Assert.Equal(UpdateProblem.Interrupted, interrupted.Problem);
        Assert.Empty(Leftovers(installer));
        Assert.Equal("1.0", VersionOf(installer.AppPath));
        // What came, given as the archive, isn't the one the feed names.
        var part = Assert.Single(Directory.GetFiles(downloads, "*.part"));
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() =>
            installer.StageAsync(part, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = update.Asset.Sha256 }, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Empty(Leftovers(installer));

        // The connection mends: the download carries on from what came, whole.
        breaking = false;
        var downloaded = await client.DownloadAsync(update, downloads, cancellation: Token);
        using (var staged = await installer.StageAsync(downloaded.Path, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = update.Asset.Sha256 }, Token))
        {
            try
            {
                // The version the feed names (UpdateCenter checks it so).
                Assert.Equal("2.0", staged.Version);
                staged.Install();
                _ = installer.RelaunchAfterExit();
                Assert.NotNull(relaunched);
                Thread.Sleep(200);
                Assert.False(File.Exists(marker));
                relaunched.CloseAsIfExited();
                Assert.Equal(0, relaunched.Wait());
                Assert.Equal("Hello from 2.0", RelaunchTests.WaitForMarker(marker)[0]);
            }
            finally
            {
                relaunched?.Cancel();
            }
        }
        Assert.Equal("2.0", VersionOf(installer.AppPath));

        // The next run cleans up what this one left.
        Assert.Single(Leftovers(installer));
        installer.CleanUp();
        Assert.Empty(Leftovers(installer));
    }

    [Fact]
    public void An_archive_must_be_one_app_folder_of_plain_names()
    {
        Assert.Equal("Notes/a.txt", LinuxAppArchive.Normalize("Notes/a.txt"));
        Assert.Equal("Notes/sub", LinuxAppArchive.Normalize("Notes/sub/"));
        Assert.Equal("Notes/a", LinuxAppArchive.Normalize("./Notes/a"));
        Assert.Null(LinuxAppArchive.Normalize("./"));
        foreach (var name in (string[])["../x", "Notes/../../x", "/x", "Notes//x", "Notes/./x", "Notes/a\0b", ""])
        {
            var refusal = Assert.Throws<UpdateInstallException>(() => LinuxAppArchive.Normalize(name));
            Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        }

        Assert.Contains("twice", Refused(Regular("Notes/a", "a"), Regular("Notes/a", "b")), StringComparison.Ordinal);
        Assert.Contains("holds 'Notes' and 'Other'", Refused(Regular("Notes/a", "a"), Regular("Other/b", "b")), StringComparison.Ordinal);
        Assert.Contains("isn't in an app's folder", Refused(Regular("loose.txt", "a")), StringComparison.Ordinal);
        // Nothing but tar's end (two empty blocks), as tar writes for no files.
        Assert.Contains("is empty", Refused(Gzip(new byte[1024])), StringComparison.Ordinal);
        Assert.Contains("where a file is", Refused(Regular("Notes/x", "a"), Regular("Notes/x/y", "b")), StringComparison.Ordinal);
        // What an app's folder doesn't hold.
        Assert.Contains("hard link", Refused(Regular("Notes/a", "a"), HardLink("Notes/b", "Notes/a")), StringComparison.Ordinal);
        Assert.Contains("special file", Refused(Entry(TarEntryType.CharacterDevice, "Notes/null")), StringComparison.Ordinal);
        Assert.Contains("special file", Refused(Entry(TarEntryType.Fifo, "Notes/fifo")), StringComparison.Ordinal);
        // Links: out of the folder by an absolute path or by name, through another link, or to nothing; nor written through.
        Assert.Contains("outside", Refused(Link("Notes/l", "/etc/passwd")), StringComparison.Ordinal);
        Assert.Contains("outside", Refused(Link("Notes/l", "../x")), StringComparison.Ordinal);
        Assert.Contains("outside", Refused(Dir("Notes/"), Link("Notes/self", "."), Link("Notes/up", "self/self/../..")), StringComparison.Ordinal);
        Assert.Contains("leads to nothing", Refused(Link("Notes/l", "missing")), StringComparison.Ordinal);
        Assert.Contains("symbolic link", Refused(Dir("Notes/sub/"), Link("Notes/in", "sub"), Regular("Notes/in/x", "a")), StringComparison.Ordinal);
        // Not a tar archive compressed with gzip.
        Assert.Contains("gzip", Refused(Encoding.UTF8.GetBytes("Notes/a")), StringComparison.Ordinal);
        Assert.Contains("can't be read as a tar archive", Refused(Gzip(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("not a tar archive ", 64))))), StringComparison.Ordinal);
    }

    [Fact]
    public void An_archive_gives_no_more_than_0755_and_sets_a_folders_mode_after_what_is_in_it()
    {
        var all = (UnixFileMode)0b111_111_111 | UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit;
        var folder = Unpacked(
            Dir("./Notes/", ReadOnlyFolder),
            Regular("./Notes/program", "#!/bin/sh\n", all),
            Dir("./Notes/locked/", UnixFileMode.UserRead | UnixFileMode.UserExecute),
            Regular("./Notes/locked/inside.txt", "inside"),
            Regular("./Notes/implied/deeper/file.txt", "deep"));
        Assert.Equal("Notes", Path.GetFileName(folder));
        Assert.Equal(Executable, File.GetUnixFileMode(Path.Combine(folder, "program")));
        // The owner may always write into and move a folder.
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(folder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(folder, "locked")));
        Assert.Equal("inside", File.ReadAllText(Path.Combine(folder, "locked", "inside.txt")));
        Assert.Equal(Executable, File.GetUnixFileMode(Path.Combine(folder, "implied", "deeper")));
        Assert.Equal("deep", File.ReadAllText(Path.Combine(folder, "implied", "deeper", "file.txt")));
    }

    private static PaxTarEntry Dir(string name, UnixFileMode mode = Executable) => new(TarEntryType.Directory, name) { Mode = mode };

    private static PaxTarEntry Regular(string name, string text, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead) =>
        new(TarEntryType.RegularFile, name) { Mode = mode, DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) };

    private static PaxTarEntry Link(string name, string target) => new(TarEntryType.SymbolicLink, name) { LinkName = target };

    private static PaxTarEntry HardLink(string name, string target) => new(TarEntryType.HardLink, name) { LinkName = target };

    private static PaxTarEntry Entry(TarEntryType type, string name) => new(type, name);

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(data);
        return output.ToArray();
    }

    private static byte[] Tar(TarEntry[] entries)
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var entry in entries) writer.WriteEntry(entry);
        }
        return Gzip(tar.ToArray());
    }

    private string Destination() => Directory.CreateDirectory(Path.Combine(_root, $"unpack-{Guid.NewGuid():N}")).FullName;

    private string Unpacked(params TarEntry[] entries)
    {
        using var stream = new MemoryStream(Tar(entries));
        return LinuxAppArchive.Extract(stream, Destination(), Token);
    }

    /// <summary>Unpacks an archive of these entries into a new folder; the refusal's message.</summary>
    private string Refused(params TarEntry[] entries) => Refused(Tar(entries));

    private string Refused(byte[] archive)
    {
        using var stream = new MemoryStream(archive);
        var refusal = Assert.Throws<UpdateInstallException>(() => LinuxAppArchive.Extract(stream, Destination(), Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        return refusal.Message;
    }

    [Fact]
    public void A_description_names_the_app_and_a_program_in_its_folder()
    {
        var app = LinuxAppFolder.Parse("/opt/Notes", "\uFEFF{\"identifier\":\"org.example.notes\",\"name\":\"Notes \\\"Pro\\\"\",\"version\":\"1.2.3\",\"executable\":\"Notes\",\"later\":{\"x\":[1]}}"u8);
        Assert.Equal(("org.example.notes", "Notes \"Pro\"", "1.2.3", "Notes"), (app.Identifier, app.Name, app.Version, app.Executable));
        Assert.Equal("/opt/Notes/Notes", app.ExecutablePath);
        foreach (var json in (string[])[
            "[]", "{}", "not json",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0"}""",
            """{"identifier":"has space","name":"Notes","version":"1.0","executable":"Notes"}""",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0","executable":"../Notes"}""",
            """{"identifier":"org.example.notes","name":"Notes","version":"1.0","executable":".."}""",
            """{"identifier":"org.example.notes","name":"","version":"1.0","executable":"Notes"}"""])
        {
            Assert.Throws<InvalidDataException>(() => LinuxAppFolder.Parse("/opt/Notes", Encoding.UTF8.GetBytes(json)));
        }
        // The test run isn't an app's folder; nor is a folder whose description names another app or executable.
        Assert.Null(LinuxAppFolder.OfRunningApp());
        Assert.Throws<FileNotFoundException>(() => LinuxAppFolder.Read(_root));
        var folder = Installed();
        Assert.NotNull(LinuxAppFolder.Of(Path.Combine(folder, "notes"), Identifier));
        Assert.Null(LinuxAppFolder.Of(Path.Combine(folder, "notes"), "org.example.other"));
        Assert.Null(LinuxAppFolder.Of(Path.Combine(folder, "copy"), Identifier));
        Assert.Null(LinuxAppFolder.Of(Path.Combine(_root, "notes"), Identifier));
    }

    [Fact]
    public async Task An_AppImage_a_Flatpak_or_a_Snap_is_updated_by_its_own_tools_and_says_so()
    {
        static Func<string, string?> Variables(params (string Name, string Value)[] set) =>
            name => set.FirstOrDefault(v => v.Name == name).Value;

        var image = LinuxExternalUpdates.Of("/tmp/.mount_NotesX1/usr/bin/notes",
            Variables(("APPIMAGE", "/home/user/Notes.AppImage"), ("APPDIR", "/tmp/.mount_NotesX1")), flatpak: false);
        Assert.NotNull(image);
        Assert.Equal("/home/user/Notes.AppImage", image.AppPath);
        Assert.Contains("AppImage", image.Refusal, StringComparison.Ordinal);
        // An AppImage's variables, inherited by an app it started, don't make that app an AppImage.
        Assert.Null(LinuxExternalUpdates.Of("/home/user/Apps/Notes/notes",
            Variables(("APPIMAGE", "/home/user/Other.AppImage"), ("APPDIR", "/tmp/.mount_OtherX1")), flatpak: false));

        var flatpak = LinuxExternalUpdates.Of("/app/bin/notes", Variables(), flatpak: true);
        Assert.NotNull(flatpak);
        Assert.Equal("/app/bin", flatpak.AppPath);
        Assert.Contains("Flatpak", flatpak.Refusal, StringComparison.Ordinal);

        var snap = LinuxExternalUpdates.Of("/snap/notes/12/notes", Variables(("SNAP", "/snap/notes/12")), flatpak: false);
        Assert.NotNull(snap);
        Assert.Contains("snap", snap.Refusal, StringComparison.Ordinal);
        Assert.Null(LinuxExternalUpdates.Of("/home/user/Apps/Notes/notes", Variables(("SNAP", "/snap/terminal/3")), flatpak: false));
        Assert.Null(LinuxExternalUpdates.Of("/home/user/Apps/Notes/notes", Variables(), flatpak: false));

        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => snap.StageAsync(Archive("2.0"), null, Token));
        Assert.Equal(UpdateInstallProblem.CannotReplace, refusal.Problem);
        Assert.Equal(snap.Refusal, refusal.Message);
        Assert.Throws<UpdateInstallException>(snap.RelaunchAfterExit);
        snap.CleanUp();
    }
}
