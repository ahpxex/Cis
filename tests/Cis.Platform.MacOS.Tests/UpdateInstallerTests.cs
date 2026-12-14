namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The updater on bundles of its own in a temporary folder: an "installed" app signed ad hoc, and newer versions of it,
/// good, tampered with or of another app. The running process is the test host, so the app's identity is read from the
/// installed bundle (as <see cref="MacCodeIdentity.OfRunningApp"/> reads the app's own in an app).
/// </summary>
public sealed class UpdateInstallerTests : IDisposable
{

    private readonly string _root = Directory.CreateTempSubdirectory("cis-updater-").FullName;
    private readonly string _installed;
    private readonly string _builds;

    public UpdateInstallerTests()
    {
        _installed = System.IO.Path.Combine(_root, "Applications");
        _builds = System.IO.Path.Combine(_root, "builds");
        Directory.CreateDirectory(_installed);
        Directory.CreateDirectory(_builds);
    }

    public void Dispose()
    {
        MacUpdateInstaller.DeleteQuietly(_root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MacUpdateInstaller Install(string version = "1.0")
    {
        var app = TestBundles.Make(_installed, version);
        return new MacUpdateInstaller(app, MacCodeIdentity.OfBundle(app), "/usr/bin/true", _ => []);
    }

    /// <summary>A build of another version, zipped; <paramref name="change"/> may tamper with the bundle after it is signed.</summary>
    private string Archive(string version, string identifier = TestBundles.Identifier, bool sign = true, Action<string>? change = null, bool sequester = false)
    {
        var folder = Directory.CreateTempSubdirectory("build-").FullName;
        try
        {
            var bundle = TestBundles.Make(folder, version, identifier: identifier, sign: sign, resource: $"hello from {version}");
            change?.Invoke(bundle);
            return TestBundles.Zip(bundle, System.IO.Path.Combine(_builds, $"Notes-{version}-{Guid.NewGuid():N}.zip"), sequester);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Stages <paramref name="archive"/> for an app signed ad hoc, as an app does with what its feed says of it.</summary>
    private static Task<IStagedUpdate> Stage(MacUpdateInstaller installer, string archive, CancellationToken cancellation) =>
        installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = Sha256(archive) }, cancellation);

    private static byte[] Sha256(string path) => System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));

    private string[] Leftovers(MacUpdateInstaller installer) =>
        Directory.GetDirectories(_installed, $".{System.IO.Path.GetFileName(installer.AppPath)}.cis-update-*");

    [Fact]
    public void An_ad_hoc_bundle_reads_as_signed_ad_hoc_with_its_identifier()
    {
        var app = TestBundles.Make(_installed, "1.0");
        var identity = MacCodeIdentity.OfBundle(app);
        Assert.True(identity.IsSigned);
        Assert.True(identity.IsAdHoc);
        Assert.Null(identity.Team);
        Assert.Equal(TestBundles.Identifier, identity.Identifier);
        Assert.StartsWith("cdhash", identity.DesignatedRequirement, StringComparison.Ordinal);

        var unsigned = MacCodeIdentity.OfBundle(TestBundles.Make(_builds, "1.0", name: "Unsigned", sign: false));
        Assert.False(unsigned.IsSigned);
    }

    [Fact]
    public void The_running_process_reads_as_its_code_on_disk_says_and_isnt_an_app_to_update()
    {
        // The test host: an executable (signed ad hoc, as the SDK signs an app host on Apple silicon), not an app bundle.
        var running = MacCodeIdentity.OfRunningApp();
        Assert.NotNull(running);
        var (identity, path) = running.Value;
        Assert.True(File.Exists(path) || Directory.Exists(path), path);
        var onDisk = MacCodeIdentity.OfBundle(path);
        Assert.Equal(onDisk.Identifier, identity.Identifier);
        Assert.Equal(onDisk.IsAdHoc, identity.IsAdHoc);
        Assert.Equal(onDisk.Team, identity.Team);
        Assert.Equal(onDisk.DesignatedRequirement, identity.DesignatedRequirement);

        Assert.Null(MacUpdateInstaller.Create());
    }

    [Fact]
    public void An_app_signed_by_an_identity_takes_what_satisfies_its_designated_requirement_and_nothing_else()
    {
        // No identity to sign with here: the code hash an ad hoc bundle's requirement names stands for an identity's
        // requirement, as the same path through the Security framework checks it.
        var update = TestBundles.Make(_builds, "2.0");
        var signed = MacCodeIdentity.OfBundle(update);
        var app = new MacCodeIdentity(signed.Identifier, null, isAdHoc: false, signed.DesignatedRequirement);

        app.CheckUpdate(update, allowAdHoc: false);

        var rebuilt = TestBundles.Make(Directory.CreateTempSubdirectory("rebuilt-").FullName, "2.0", resource: "other");
        try
        {
            Assert.Equal(UpdateInstallProblem.SignatureMismatch, Assert.Throws<UpdateInstallException>(() => app.CheckUpdate(rebuilt, allowAdHoc: true)).Problem);
            // A team the update doesn't have.
            var teamed = new MacCodeIdentity(signed.Identifier, "ABCDE12345", isAdHoc: false, signed.DesignatedRequirement);
            Assert.Contains("team", Assert.Throws<UpdateInstallException>(() => teamed.CheckUpdate(update, allowAdHoc: false)).Message, StringComparison.Ordinal);
        }
        finally
        {
            MacUpdateInstaller.DeleteQuietly(System.IO.Path.GetDirectoryName(rebuilt)!);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_newer_version_is_staged_checked_and_swapped_into_the_apps_place(bool sequester)
    {
        var installer = Install("1.0");
        var archive = Archive("2.0", sequester: sequester);
        Assert.Null(installer.Refusal);

        using (var staged = await Stage(installer, archive, Token))
        {
            Assert.Equal("2.0", staged.Version);
            Assert.False(staged.IsInstalled);
            // Unpacked whole: the link is a link, the signature in the attributes is back, and codesign agrees.
            Assert.Equal("greeting.txt", new FileInfo(System.IO.Path.Combine(staged.BundlePath, "Contents", "Resources", "link.txt")).LinkTarget);
            Assert.True(TestBundles.CodesignVerifies(staged.BundlePath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(System.IO.Path.Combine(staged.BundlePath, "Contents", "MacOS", "Notes")));
            // Nothing of the app changed yet.
            Assert.Equal("1.0", TestBundles.VersionOf(installer.AppPath));

            staged.Install();

            Assert.True(staged.IsInstalled);
            Assert.Equal("2.0", TestBundles.VersionOf(installer.AppPath));
            Assert.True(TestBundles.CodesignVerifies(installer.AppPath));
            // The old bundle is kept where the new one was, until the next run cleans up.
            Assert.Equal("1.0", TestBundles.VersionOf(staged.BundlePath));
            // In use: not cleaned up from under the run.
            installer.CleanUp();
            Assert.Single(Leftovers(installer));
        }
        // The run that staged it ended (its lock let go of): the next one removes the old bundle.
        Assert.Single(Leftovers(installer));
        installer.CleanUp();
        Assert.Empty(Leftovers(installer));
        Assert.Equal("2.0", TestBundles.VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task A_bundle_changed_after_it_was_signed_is_refused_and_the_app_is_left_as_it_was()
    {
        var installer = Install("1.0");
        var archive = Archive("2.0", change: bundle => File.AppendAllText(System.IO.Path.Combine(bundle, "Contents", "Resources", "greeting.txt"), " and more"));

        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token));

        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Equal("1.0", TestBundles.VersionOf(installer.AppPath));
        Assert.True(TestBundles.CodesignVerifies(installer.AppPath));
        Assert.Empty(Leftovers(installer));
    }

    [Fact]
    public async Task A_file_added_after_signing_is_refused()
    {
        var installer = Install();
        var archive = Archive("2.0", change: bundle => File.WriteAllText(System.IO.Path.Combine(bundle, "Contents", "Resources", "extra.txt"), "unsealed"));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, (await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token))).Problem);
    }

    [Fact]
    public async Task A_bundle_whose_attribute_signature_was_lost_is_refused()
    {
        var installer = Install();
        // Its assembly's signature stripped, as a zip made without ditto would lose it.
        var archive = Archive("2.0", change: bundle => TestBundles.Run("/usr/bin/xattr", "-c", System.IO.Path.Combine(bundle, "Contents", "MacOS", "Library.dll")));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, (await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token))).Problem);
    }

    [Fact]
    public async Task A_bundle_of_another_app_is_refused()
    {
        var installer = Install();
        var archive = Archive("2.0", identifier: "org.example.impostor");
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("org.example.impostor", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("1.0", TestBundles.VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_unsigned_bundle_is_refused()
    {
        var installer = Install();
        var archive = Archive("2.0", sign: false);
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, (await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, archive, Token))).Problem);
    }

    [Fact]
    public async Task An_app_signed_ad_hoc_is_updated_only_if_it_allows_it_and_before_anything_is_unpacked()
    {
        var installer = Install();
        var archive = Archive("2.0");
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(archive, null, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("ad hoc", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Leftovers(installer));
    }

    [Fact]
    public async Task The_archive_staged_is_the_one_the_feed_names()
    {
        var installer = Install();
        var archive = Archive("2.0");
        var other = Archive("3.0");

        // Another archive than the feed's, even a good one of this app: refused before anything is unpacked.
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = Sha256(other) }, Token));
        Assert.Equal(UpdateInstallProblem.InvalidArchive, refusal.Problem);
        Assert.Contains("SHA-256", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Leftovers(installer));

        // An app signed ad hoc has no other tie to its publisher: no hash, no update.
        refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true }, Token));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);
        Assert.Contains("ArchiveSha256", refusal.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentException>(() => installer.StageAsync(archive, new UpdateInstallOptions { AllowAdHocSigned = true, ArchiveSha256 = new byte[31] }, Token));
        Assert.Equal("1.0", TestBundles.VersionOf(installer.AppPath));
    }

    [Fact]
    public async Task An_unsigned_app_is_never_updated()
    {
        var app = TestBundles.Make(_installed, "1.0", sign: false);
        var installer = new MacUpdateInstaller(app, MacCodeIdentity.OfBundle(app), "/usr/bin/true", _ => []);
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token));
        Assert.Contains("isn't signed", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_signed_by_an_identity_requires_its_own_designated_requirement_which_no_ad_hoc_bundle_meets()
    {
        // What a Developer ID app's designated requirement is like (there is no identity to sign one with here).
        const string Requirement = "identifier \"" + TestBundles.Identifier + "\" and anchor apple generic and certificate leaf[subject.OU] = \"ABCDE12345\"";
        var identity = new MacCodeIdentity(TestBundles.Identifier, "ABCDE12345", isAdHoc: false, Requirement);
        Assert.Equal(Requirement, identity.RequirementForUpdate(allowAdHoc: false));
        Assert.Equal(Requirement, identity.RequirementForUpdate(allowAdHoc: true));

        var update = TestBundles.Make(_builds, "2.0");
        var refusal = Assert.Throws<UpdateInstallException>(() => identity.CheckUpdate(update, allowAdHoc: true));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, refusal.Problem);

        // Ad hoc: the identifier, and only with the app's leave.
        var adHoc = new MacCodeIdentity(TestBundles.Identifier, null, isAdHoc: true, "cdhash H\"00\"");
        Assert.Equal($"identifier \"{TestBundles.Identifier}\"", adHoc.RequirementForUpdate(allowAdHoc: true));
        Assert.Throws<UpdateInstallException>(() => adHoc.RequirementForUpdate(allowAdHoc: false));
        Assert.Throws<UpdateInstallException>(() => new MacCodeIdentity(null, null, false, null).RequirementForUpdate(allowAdHoc: true));
        // An identifier no requirement can be written with isn't quoted into one.
        Assert.Throws<UpdateInstallException>(() => new MacCodeIdentity("a\" or anchor apple \"", null, true, null).RequirementForUpdate(allowAdHoc: true));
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
        Assert.Equal("1.0", TestBundles.VersionOf(installer.AppPath));
    }

    [Fact]
    public void Clean_up_removes_only_its_own_folders_and_never_follows_a_link()
    {
        var installer = Install();
        var outside = Directory.CreateDirectory(System.IO.Path.Combine(_root, "precious")).FullName;
        File.WriteAllText(System.IO.Path.Combine(outside, "keep.txt"), "keep");
        // A link named as a staging folder, one with another name, a staging folder with a link inside.
        Directory.CreateSymbolicLink(System.IO.Path.Combine(_installed, ".Notes.app.cis-update-aaaaaaaaaaaa"), outside);
        var lookalike = Directory.CreateDirectory(System.IO.Path.Combine(_installed, ".Notes.app.cis-update-mine")).FullName;
        var leftover = Directory.CreateDirectory(System.IO.Path.Combine(_installed, ".Notes.app.cis-update-0123456789ab")).FullName;
        Directory.CreateSymbolicLink(System.IO.Path.Combine(leftover, "link"), outside);

        installer.CleanUp();

        Assert.True(File.Exists(System.IO.Path.Combine(outside, "keep.txt")));
        Assert.True(Directory.Exists(lookalike));
        Assert.False(Directory.Exists(leftover));
        Assert.NotNull(new DirectoryInfo(System.IO.Path.Combine(_installed, ".Notes.app.cis-update-aaaaaaaaaaaa")).LinkTarget);
        Assert.True(Directory.Exists(installer.AppPath));
    }

    [Fact]
    public async Task An_app_that_cant_be_changed_where_it_is_is_refused_saying_why()
    {
        Assert.Contains("temporary copy", MacUpdateInstaller.RefusalFor("/private/var/folders/xy/T/AppTranslocation/0A1B/d/Notes.app"), StringComparison.Ordinal);
        if (Directory.Exists("/System/Applications/Calculator.app"))
        {
            Assert.Contains("can't be changed", MacUpdateInstaller.RefusalFor("/System/Applications/Calculator.app"), StringComparison.Ordinal);
        }

        var installer = Install();
        var folder = System.IO.Path.GetDirectoryName(installer.AppPath)!;
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Contains("You can't change", installer.Refusal, StringComparison.Ordinal);
            var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => Stage(installer, Archive("2.0"), Token));
            Assert.Equal(UpdateInstallProblem.CannotReplace, refusal.Problem);
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }
        Assert.Null(installer.Refusal);

        var link = System.IO.Path.Combine(_root, "Linked.app");
        Directory.CreateSymbolicLink(link, installer.AppPath);
        Assert.Contains("through a link", MacUpdateInstaller.RefusalFor(link), StringComparison.Ordinal);
        Assert.Contains("isn't where", MacUpdateInstaller.RefusalFor(System.IO.Path.Combine(_root, "Gone.app")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_relaunch_opens_the_installed_app_after_the_process_ends()
    {
        var installer = Install();
        using (var staged = await Stage(installer, Archive("2.0"), Token)) staged.Install();
        var marker = System.IO.Path.Combine(_root, "opened.txt");
        var opener = RelaunchTests.Recorder(_root, marker);
        var relauncher = new MacUpdateInstaller(installer.AppPath, MacCodeIdentity.OfBundle(installer.AppPath), opener, app => ["-n", app]);

        var relaunch = (MacRelaunch)relauncher.RelaunchAfterExit();
        Thread.Sleep(300);
        Assert.False(File.Exists(marker));
        relaunch.CloseAsIfExited();
        Assert.Equal(0, relaunch.Wait());

        Assert.Equal($"-n|{installer.AppPath}|", File.ReadAllLines(marker)[0]);
    }
}
