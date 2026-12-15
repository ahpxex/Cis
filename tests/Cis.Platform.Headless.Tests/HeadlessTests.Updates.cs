using System.Security.Cryptography;
using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    /// <summary>A launched platform that can update the app, and an archive in a folder of the test's, removed when disposed.</summary>
    private sealed class Updater : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("cis-headless-update-").FullName;

        public Updater(bool signedAdHoc = true)
        {
            var platform = new HeadlessPlatform(new HeadlessOptions { HasUpdateInstaller = true, UpdatesSignedAdHoc = signedAdHoc, UpdateAppPath = TestPaths.Rooted("/Applications/Notes.app") });
            platform.Launch(new RecordingApplication { ViewCount = 0 });
            Updates = platform.Updates!;
            Archive = System.IO.Path.Combine(_folder, "Notes.zip");
            File.WriteAllText(Archive, "an archive");
            Hash = SHA256.HashData(File.ReadAllBytes(Archive));
        }

        public HeadlessUpdateInstaller Updates { get; }

        public string Archive { get; }

        public byte[] Hash { get; }

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    private static UpdateInstallOptions AdHoc(byte[] hash) => new() { AllowAdHocSigned = true, ArchiveSha256 = hash };

    [Fact]
    public void An_app_updates_itself_only_where_the_options_say_it_can()
    {
        Assert.Null(((IPlatform)new HeadlessPlatform()).Updates);
        var platform = new HeadlessPlatform(new HeadlessOptions { HasUpdateInstaller = true });
        Assert.Same(platform.Updates, ((IPlatform)platform).Updates);
        Assert.Equal(TestPaths.Rooted("/Applications/Headless App.app"), platform.Updates!.AppPath);
        Assert.True(platform.Updates.IsSignedAdHoc);
        Assert.Null(platform.Updates.Refusal);
    }

    [Fact]
    public async Task An_archive_is_staged_installed_and_the_app_relaunched_all_recorded_and_nothing_done()
    {
        using var updater = new Updater();
        var (updates, archive, hash) = (updater.Updates, updater.Archive, updater.Hash);
        updates.BundleVersion = "2.0";
        updates.CleanUp();
        Assert.Equal(1, updates.CleanUps);

        var staged = (HeadlessStagedUpdate)await updates.StageAsync(archive, AdHoc(hash), TestContext.Current.CancellationToken);

        Assert.Equal("2.0", staged.Version);
        Assert.Equal(hash, staged.ArchiveSha256);
        Assert.Equal(TestPaths.Rooted("/Applications/.Notes.app.cis-update-headless0/new/Notes.app"), staged.BundlePath);
        var request = Assert.Single(updates.StageRequests);
        Assert.Equal(archive, request.ArchivePath);
        Assert.True(request.AllowAdHocSigned);
        Assert.Equal(hash, request.ArchiveSha256);
        Assert.Null(updates.Installed);

        staged.Install();
        staged.Install();
        Assert.True(staged.IsInstalled);
        Assert.Same(staged, updates.Installed);
        var relaunch = Assert.IsType<HeadlessRelaunch>(updates.RelaunchAfterExit());
        Assert.Equal(TestPaths.Rooted("/Applications/Notes.app"), relaunch.AppPath);
        Assert.False(relaunch.IsCancelled);
        relaunch.Cancel();
        Assert.True(relaunch.IsCancelled);
        Assert.Same(relaunch, Assert.Single(updates.Relaunches));

        staged.Dispose();
        Assert.True(staged.IsDisposed);
        Assert.Throws<ObjectDisposedException>(staged.Install);
    }

    [Fact]
    public async Task Staging_checks_its_arguments_and_refuses_as_on_macOS()
    {
        using var updater = new Updater();
        var (updates, archive, hash) = (updater.Updates, updater.Archive, updater.Hash);
        var token = TestContext.Current.CancellationToken;

        Assert.Throws<ArgumentException>(() => { _ = updates.StageAsync("", AdHoc(hash), token); });
        Assert.Throws<ArgumentNullException>(() => { _ = updates.StageAsync(null!, AdHoc(hash), token); });
        Assert.Throws<ArgumentException>(() => { _ = updates.StageAsync(archive, AdHoc(new byte[31]), token); });
        Assert.Empty(updates.StageRequests);

        async Task<UpdateInstallProblem> Refused(string path, UpdateInstallOptions? options) =>
            (await Assert.ThrowsAsync<UpdateInstallException>(() => updates.StageAsync(path, options, token))).Problem;

        // An app signed ad hoc: only if it allows it, and only the archive named by its hash.
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, await Refused(archive, null));
        Assert.Equal(UpdateInstallProblem.SignatureMismatch, await Refused(archive, new UpdateInstallOptions { AllowAdHocSigned = true }));
        var other = SHA256.HashData("another archive"u8);
        Assert.Equal(UpdateInstallProblem.InvalidArchive, await Refused(archive, AdHoc(other)));
        Assert.Equal(UpdateInstallProblem.Failed, await Refused(archive + ".gone", AdHoc(hash)));

        // The test's own refusals: the app's place, and the next archive.
        updates.Refusal = "The app is on a disk image.";
        var refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => updates.StageAsync(archive, AdHoc(hash), token));
        Assert.Equal(UpdateInstallProblem.CannotReplace, refusal.Problem);
        Assert.Equal("The app is on a disk image.", refusal.Message);
        updates.Refusal = null;
        foreach (var problem in Enum.GetValues<UpdateInstallProblem>())
        {
            updates.RefuseNextStage(problem, $"Refused: {problem}.");
            refusal = await Assert.ThrowsAsync<UpdateInstallException>(() => updates.StageAsync(archive, AdHoc(hash), token));
            Assert.Equal(problem, refusal.Problem);
            Assert.Equal($"Refused: {problem}.", refusal.Message);
        }
        Assert.Empty(updates.Staged);
        Assert.Equal(5 + Enum.GetValues<UpdateInstallProblem>().Length, updates.StageRequests.Count);

        // Refused once, staged the next time.
        Assert.NotNull(await updates.StageAsync(archive, AdHoc(hash), token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updates.StageAsync(archive, AdHoc(hash), cancelled.Token));
    }

    [Fact]
    public async Task An_app_signed_by_an_identity_needs_no_leave_nor_hash_and_an_install_can_fail()
    {
        using var updater = new Updater(signedAdHoc: false);
        var (updates, archive) = (updater.Updates, updater.Archive);
        var staged = await updates.StageAsync(archive, null, TestContext.Current.CancellationToken);
        Assert.Null(staged.Version);

        updates.FailInstall(UpdateInstallProblem.Failed, "The disk is full.");
        Assert.Equal("The disk is full.", Assert.Throws<UpdateInstallException>(staged.Install).Message);
        Assert.False(staged.IsInstalled);
        Assert.Null(updates.Installed);
    }
}
