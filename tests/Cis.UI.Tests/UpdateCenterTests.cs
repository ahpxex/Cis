using System.Security.Cryptography;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.Updates;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Automatic updates (<see cref="UpdateCenter"/>) on the headless platform, whose installer records what it is given:
/// a feed signed by the test's own key, served with the archive from a loopback server (never the network), checked,
/// downloaded, staged with the feed's hash, and installed as the app quits, relaunched only when the user chose to
/// restart.
/// </summary>
public sealed class UpdateCenterTests
{
    private const string App = "org.example.notes";

    private static readonly UpdateSigningKey s_publisher = UpdateSigningKey.Create();

    /// <summary>An app with updates, launched, and the server of its feed and archive; removed when disposed.</summary>
    private sealed class Run : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("cis-update-center-").FullName;
        private readonly TaskCompletionSource _release = new();
        // Signed once the server's address, which it names, is known.
        private readonly byte[] _feed;
        private readonly bool _holdArchive;

        public Run(string latest = "2.0.0", string current = "1.0.0", bool installer = true, bool holdArchive = false, UpdateSigningKey? signer = null,
            Action<string>? beforeLaunch = null, string? bundleVersion = "2.0")
        {
            Archive = RandomNumberGenerator.GetBytes(256 * 1024);
            DownloadRoot = Directory.CreateDirectory(System.IO.Path.Combine(_folder, "downloads")).FullName;
            beforeLaunch?.Invoke(DownloadRoot);
            _holdArchive = holdArchive;
            Server = new LoopbackServer(Answer);
            var release = new UpdateRelease(UpdateVersion.Parse(latest),
                [new UpdateAsset("test", new Uri(Server.Address, "Notes.zip"), Archive.Length, SHA256.HashData(Archive), null)], $"What's new in {latest}.");
            var feedAddress = new Uri(Server.Address, "feed.json");
            _feed = SignedFeed.Create(new UpdateFeed(App, [release]).ToJson(feedAddress), [signer ?? s_publisher]);
            Center = new UpdateCenter(new UpdateOptions
            {
                Feed = feedAddress,
                App = App,
                CurrentVersion = UpdateVersion.Parse(current),
                TrustedKeys = [s_publisher.PublicKey],
                Platforms = ["test"],
                SystemVersion = new Version(14, 0),
            })
            { AllowAdHocSigned = true, DownloadRoot = DownloadRoot };
            Application = new Application(() => Window("Notes", size: new Size(300, 200), content: () => Label("Notes")));
            Application.Updates = Center;
            Platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { HasUpdateInstaller = installer, UpdateAppPath = "/Applications/Notes.app" }));
            Platform.Launch(Application);
            Platform.RenderFrames();
            if (installer)
            {
                Installer = Platform.Updates!;
                Installer.BundleVersion = bundleVersion;
                Platform.RunUntil(() => Installer.CleanUps == 1);
            }
        }

        private LoopbackResponse Answer(LoopbackRequest request)
        {
            switch (request.Path)
            {
                case "/feed.json":
                    return new LoopbackResponse { Body = _feed };
                case "/Notes.zip":
                    var whole = LoopbackServer.Serve(request, Archive);
                    if (!_holdArchive || _release.Task.IsCompleted) return whole;
                    // The first part, then the rest once released.
                    return new LoopbackResponse { Status = whole.Status, Body = whole.Body, Headers = whole.Headers, HoldAfter = 64 * 1024, Release = _release.Task };
                default:
                    return new LoopbackResponse { Status = 404 };
            }
        }

        public byte[] Archive { get; }

        public string DownloadRoot { get; }

        public LoopbackServer Server { get; }

        public UpdateCenter Center { get; }

        public Application Application { get; }

        public HeadlessPlatform Platform { get; }

        public HeadlessUpdateInstaller Installer { get; } = null!;

        /// <summary>Lets the held archive's rest go.</summary>
        public void Release() => _release.TrySetResult();

        /// <summary>Runs the platform until <paramref name="task"/> has completed, on the UI thread, and gives its result.</summary>
        public T Wait<T>(Task<T> task)
        {
            Platform.RunUntil(task);
            Assert.True(task.IsCompleted);
            return task.GetAwaiter().GetResult();
        }

        public UpdateStatus Check() => Wait(Center.CheckAsync());

        public UpdateStatus Download() => Wait(Center.DownloadAsync());

        public string[] DownloadFolders() => Directory.GetDirectories(DownloadRoot, UpdateCenter.FolderPrefix + "*");

        public async ValueTask DisposeAsync()
        {
            Release();
            if (!Platform.HasExited) _ = Platform.Exit();
            await Server.DisposeAsync();
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Updates_are_set_before_launch_and_used_after()
    {
        await using var run = new Run();
        Assert.Throws<InvalidOperationException>(() => run.Application.Updates = null);
        var unlaunched = new UpdateCenter(new UpdateOptions { Feed = run.Server.Address, App = App, CurrentVersion = UpdateVersion.Parse("1.0.0"), TrustedKeys = [s_publisher.PublicKey] });
        Assert.Throws<InvalidOperationException>(() => { _ = unlaunched.CheckAsync(); });
        Assert.Equal("The app hasn't launched yet.", unlaunched.Refusal);
        Assert.Equal(UpdateStatus.Idle, run.Center.Status);
        Assert.Null(run.Center.Refusal);
        Assert.True(run.Center.CanInstall);
        // Nothing to download before a check found it.
        Assert.Throws<InvalidOperationException>(() => { _ = run.Center.DownloadAsync(); });
        Assert.Throws<InvalidOperationException>(() => run.Center.RestartToInstall());
    }

    [Fact]
    public async Task A_check_finds_the_newer_version_and_the_state_follows()
    {
        await using var run = new Run();
        var seen = new List<UpdateStatus>();
        using var effect = new Effect(() => seen.Add(run.Center.Status));

        var checking = run.Center.CheckAsync();
        Assert.Same(checking, run.Center.CheckAsync());
        Assert.Equal(UpdateStatus.Available, run.Wait(checking));

        Assert.Equal([UpdateStatus.Idle, UpdateStatus.Checking, UpdateStatus.Available], seen);
        Assert.Equal("2.0.0", run.Center.Update!.Version.Text);
        Assert.Equal("What's new in 2.0.0.", run.Center.Update.Release.Notes);
        Assert.Null(run.Center.Error);
        Assert.Empty(run.Installer.StageRequests);
    }

    [Fact]
    public async Task The_newest_version_running_is_up_to_date()
    {
        await using var run = new Run(latest: "2.0.0", current: "2.0.0");
        Assert.Equal(UpdateStatus.UpToDate, run.Check());
        Assert.Null(run.Center.Update);
        Assert.Null(run.Center.SystemNeeded);
    }

    [Fact]
    public async Task A_feed_signed_by_another_key_fails_saying_why_and_a_check_again_may_succeed()
    {
        await using var run = new Run(signer: UpdateSigningKey.Create());
        Assert.Equal(UpdateStatus.Failed, run.Check());
        Assert.NotNull(run.Center.Error);
        Assert.Null(run.Center.Update);
        // Failed, then checked again (the publisher fixed nothing): still failed, the message there.
        Assert.Equal(UpdateStatus.Failed, run.Check());
        Assert.NotNull(run.Center.Error);
    }

    [Fact]
    public async Task The_archive_downloads_with_progress_and_is_staged_as_the_feed_names_it()
    {
        await using var run = new Run(holdArchive: true);
        run.Check();
        var progress = new List<UpdateProgress?>();
        using var effect = new Effect(() => progress.Add(run.Center.Progress));

        var downloading = run.Center.DownloadAsync();
        Assert.Same(downloading, run.Center.DownloadAsync());
        Assert.Equal(UpdateStatus.Downloading, run.Center.Status);
        // Halfway: the first part has come, the rest is held.
        run.Platform.RunUntil(() => run.Center.Progress is { Received: >= 64 * 1024 });
        Assert.Equal(run.Archive.Length, run.Center.Progress!.Value.Total);
        var folder = Assert.Single(run.DownloadFolders());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        }
        run.Release();

        Assert.Equal(UpdateStatus.ReadyToInstall, run.Wait(downloading));
        Assert.Null(run.Center.Progress);
        Assert.Contains(progress, p => p is { Received: 0 });
        Assert.Contains(progress, p => p is { Received: >= 64 * 1024 });
        var request = Assert.Single(run.Installer.StageRequests);
        Assert.True(request.AllowAdHocSigned);
        Assert.Equal(SHA256.HashData(run.Archive), request.ArchiveSha256);
        Assert.StartsWith(folder, request.ArchivePath, StringComparison.Ordinal);
        // Staged, the archive is gone; the folder stays the run's until it ends.
        Assert.False(File.Exists(request.ArchivePath));
        Assert.Single(run.DownloadFolders());
        Assert.False(run.Installer.Staged[0].IsDisposed);
        // Ready: a check reads nothing.
        Assert.Equal(UpdateStatus.ReadyToInstall, run.Check());
        Assert.Equal(1, run.Server.Requests.Count(r => r.Path == "/feed.json"));
    }

    [Fact]
    public async Task A_bundle_that_says_another_version_fails_and_is_let_go_of()
    {
        await using var run = new Run(bundleVersion: "3.0");
        run.Check();
        Assert.Equal(UpdateStatus.Failed, run.Download());
        Assert.Contains("says it is version 3.0, not 2.0.0", run.Center.Error, StringComparison.Ordinal);
        Assert.True(Assert.Single(run.Installer.Staged).IsDisposed);
        Assert.True(run.Platform.Exit());
        Assert.Null(run.Installer.Installed);
        Assert.Empty(run.Installer.Relaunches);
    }

    [Fact]
    public async Task A_refusal_to_stage_fails_saying_why()
    {
        await using var run = new Run();
        run.Check();
        run.Installer.RefuseNextStage(UpdateInstallProblem.SignatureMismatch, "The update isn't signed.");
        Assert.Equal(UpdateStatus.Failed, run.Download());
        Assert.Equal("The update isn't signed.", run.Center.Error);
        Assert.Empty(run.Installer.Staged);
    }

    [Fact]
    public async Task An_app_that_cant_be_replaced_checks_but_doesnt_download()
    {
        // Each run is exited before the next is made: the platform is exited on the thread its app was made on, the UI
        // thread, which the first awaited disposal may not continue on.
        await using (var run = new Run())
        {
            run.Installer.Refusal = "The app is on a disk image.";
            Assert.False(run.Center.CanInstall);
            Assert.Equal(UpdateStatus.Available, run.Check());
            Assert.Equal(UpdateStatus.Failed, run.Download());
            Assert.Equal("The app is on a disk image.", run.Center.Error);
            Assert.DoesNotContain(run.Server.Requests, r => r.Path == "/Notes.zip");
        }

        await using var bare = new Run(installer: false);
        Assert.Equal("This copy of the app can't update itself: it doesn't run from an app bundle.", bare.Center.Refusal);
        Assert.Equal(UpdateStatus.Available, bare.Check());
        Assert.Equal(UpdateStatus.Failed, bare.Download());
    }

    [Fact]
    public async Task A_download_stopped_goes_back_to_available_and_carries_on_from_where_it_stopped()
    {
        await using var run = new Run(holdArchive: true);
        run.Check();
        var first = run.Center.DownloadAsync();
        run.Platform.RunUntil(() => run.Center.Progress is { Received: >= 64 * 1024 });

        run.Center.CancelDownload();
        Assert.Equal(UpdateStatus.Available, run.Center.Status);
        Assert.Null(run.Center.Progress);
        run.Wait(first);
        Assert.Equal(UpdateStatus.Available, run.Center.Status);

        run.Release();
        Assert.Equal(UpdateStatus.ReadyToInstall, run.Download());
        Assert.Contains(run.Server.Requests, r => r.Path == "/Notes.zip" && r.RangeFrom >= 64 * 1024);
        Assert.Single(run.Installer.Staged);
    }

    [Fact]
    public async Task Quitting_with_nothing_ready_installs_nothing_and_removes_the_download_folder()
    {
        await using var run = new Run(holdArchive: true);
        run.Check();
        _ = run.Center.DownloadAsync();
        run.Platform.RunUntil(() => run.Center.Progress is { Received: >= 64 * 1024 });
        Assert.Single(run.DownloadFolders());

        Assert.True(run.Platform.Exit());

        Assert.Null(run.Installer.Installed);
        Assert.Empty(run.Installer.Relaunches);
        Assert.Empty(run.DownloadFolders());
        Assert.Throws<InvalidOperationException>(() => { _ = run.Center.CheckAsync(); });
    }

    [Fact]
    public async Task Quitting_with_an_update_ready_installs_it_and_opens_nothing()
    {
        await using var run = new Run();
        run.Check();
        run.Download();
        Assert.True(run.Platform.Exit());

        var staged = run.Installer.Staged[0];
        Assert.Same(staged, run.Installer.Installed);
        // Kept to the end of the process: its folder holds the bundle the process runs from.
        Assert.False(staged.IsDisposed);
        Assert.Empty(run.Installer.Relaunches);
        Assert.Empty(run.DownloadFolders());
    }

    [Fact]
    public async Task Restarting_to_install_quits_installs_and_then_arranges_the_relaunch()
    {
        await using var run = new Run();
        run.Check();
        run.Download();

        Assert.True(run.Center.RestartToInstall());

        Assert.True(run.Platform.HasExited);
        Assert.NotNull(run.Installer.Installed);
        var relaunch = Assert.Single(run.Installer.Relaunches);
        Assert.False(relaunch.IsCancelled);
        Assert.Equal("/Applications/Notes.app", relaunch.AppPath);
    }

    [Fact]
    public async Task A_window_that_refuses_to_close_leaves_the_update_ready_and_no_restart_asked()
    {
        await using var run = new Run();
        run.Check();
        run.Download();
        var refuse = true;
        run.Application.MainWindow!.Closing += request => request.Cancel = refuse;

        Assert.False(run.Center.RestartToInstall());
        Assert.False(run.Platform.HasExited);
        Assert.Equal(UpdateStatus.ReadyToInstall, run.Center.Status);
        Assert.Null(run.Installer.Installed);

        // Quit later, as the user does: installed, but the restart was given up.
        refuse = false;
        Assert.True(run.Platform.Exit());
        Assert.NotNull(run.Installer.Installed);
        Assert.Empty(run.Installer.Relaunches);
    }

    [Fact]
    public async Task An_update_that_fails_to_install_opens_nothing_and_the_app_still_ends()
    {
        await using var run = new Run();
        run.Check();
        run.Download();
        run.Installer.FailInstall(UpdateInstallProblem.CannotReplace, "The disk is read-only now.");

        Assert.True(run.Center.RestartToInstall());

        Assert.True(run.Platform.HasExited);
        Assert.Null(run.Installer.Installed);
        Assert.Empty(run.Installer.Relaunches);
        Assert.True(run.Installer.Staged[0].IsDisposed);
    }

    [Fact]
    public async Task An_update_let_go_of_isnt_installed()
    {
        await using var run = new Run();
        run.Check();
        run.Download();
        run.Center.Discard();
        Assert.Equal(UpdateStatus.Available, run.Center.Status);
        Assert.True(run.Installer.Staged[0].IsDisposed);
        Assert.True(run.Platform.Exit());
        Assert.Null(run.Installer.Installed);
    }

    [Fact]
    public async Task Launching_removes_the_download_folders_earlier_runs_left_but_none_in_use_and_no_link()
    {
        var holders = new List<FileStream>();
        string[] kept = [];
        string? left = null;
        await using var run = new Run(beforeLaunch: root =>
        {
            string Folder(string hex, bool locked = true)
            {
                var path = Directory.CreateDirectory(System.IO.Path.Combine(root, $"{UpdateCenter.FolderPrefix}{App}-{hex}")).FullName;
                if (locked) File.WriteAllText(System.IO.Path.Combine(path, ".lock"), "");
                File.WriteAllText(System.IO.Path.Combine(path, "a.part"), "part");
                return path;
            }

            left = Folder("0123456789abcdef");
            var inUse = Folder("1123456789abcdef");
            holders.Add(new FileStream(System.IO.Path.Combine(inUse, ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None));
            var starting = Folder("2123456789abcdef", locked: false);
            var other = Folder("not-hex-at-all-x");
            var outside = Directory.CreateDirectory(System.IO.Path.Combine(root, "precious")).FullName;
            File.WriteAllText(System.IO.Path.Combine(outside, ".lock"), "");
            var link = System.IO.Path.Combine(root, $"{UpdateCenter.FolderPrefix}{App}-3123456789abcdef");
            Directory.CreateSymbolicLink(link, outside);
            kept = [inUse, starting, other, outside, link];
        });
        try
        {
            run.Platform.RunUntil(() => !Directory.Exists(left));
            foreach (var path in kept) Assert.True(Directory.Exists(path), path);
            Assert.True(File.Exists(System.IO.Path.Combine(kept[3], ".lock")));
        }
        finally
        {
            foreach (var holder in holders) holder.Dispose();
        }
    }

    [Theory]
    [InlineData("2", true)]
    [InlineData("2.0", true)]
    [InlineData("2.0.0", true)]
    [InlineData("2.0.1", false)]
    [InlineData("2.0.0.0", false)]
    [InlineData("3", false)]
    [InlineData("2.x", false)]
    [InlineData(" 2", false)]
    [InlineData("-2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_bundles_version_agrees_with_the_feeds_in_its_numbers(string? bundle, bool agrees)
    {
        Assert.Equal(agrees, UpdateCenter.VersionsAgree(bundle, UpdateVersion.Parse("2.0.0")));
        Assert.Equal(agrees && bundle is not null, UpdateCenter.VersionsAgree(bundle, UpdateVersion.Parse("2.0.0-beta.1")));
    }
}
