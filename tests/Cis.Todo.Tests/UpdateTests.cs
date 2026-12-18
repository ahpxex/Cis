using System.Globalization;
using System.Security.Cryptography;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using Cis.Updates;
using static Cis.UI.Testing.Expectations;

namespace Cis.Todo.Tests;

/// <summary>
/// Check for Updates… (<see cref="TodoUpdates"/>, <see cref="UpdateDialogs"/>): the app given a feed and its publisher's
/// key on the command line finds a newer version, shows what's new, downloads it with its progress, and restarts into
/// it or installs it on quitting; without them it has no such command. The feed is signed by the test's own key and
/// served with the archive from a loopback server (never the network); the headless platform's installer records what
/// it is given and touches nothing on disk.
/// </summary>
public sealed class UpdateTests : IAsyncDisposable
{
    private const string Command = "Check for Updates…";

    private static readonly UpdateSigningKey s_publisher = UpdateSigningKey.Create();

    private readonly string _folder = Directory.CreateTempSubdirectory("cis-todo-update-").FullName;
    private readonly byte[] _archive = RandomNumberGenerator.GetBytes(256 * 1024);
    private readonly TaskCompletionSource _release = new();
    private readonly LoopbackServer _server;
    // Signed by Serve, before the app asks for it.
    private byte[] _feed = [];
    private bool _holdArchive;

    public UpdateTests() => _server = new LoopbackServer(Answer);

    public async ValueTask DisposeAsync()
    {
        _release.TrySetResult();
        await _server.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private Uri FeedAddress => new(_server.Address, "feed.json");

    private LoopbackResponse Answer(LoopbackRequest request)
    {
        switch (request.Path)
        {
            case "/feed.json":
                return new LoopbackResponse { Body = _feed };
            case "/Todo.zip":
                var whole = LoopbackServer.Serve(request, _archive);
                if (!_holdArchive || _release.Task.IsCompleted) return whole;
                // The first part, then the rest once the test lets it go.
                return new LoopbackResponse { Status = whole.Status, Body = whole.Body, Headers = whole.Headers, HoldAfter = 64 * 1024, Release = _release.Task };
            default:
                return new LoopbackResponse { Status = 404 };
        }
    }

    /// <summary>
    /// Serves a feed whose newest release is <paramref name="latest"/>, and gives the app's updates as its command line
    /// would: the feed's address and the publisher's key.
    /// </summary>
    private UpdateCenter Serve(string latest, string notes = "Lists can be pinned.\nSearch finds notes too.", Version? minimumSystem = null)
    {
        var release = new UpdateRelease(UpdateVersion.Parse(latest),
            [new UpdateAsset(UpdatePlatform.Current[0], new Uri(_server.Address, "Todo.zip"), _archive.Length, SHA256.HashData(_archive), minimumSystem)], notes);
        _feed = SignedFeed.Create(new UpdateFeed(TodoUpdates.App, [release]).ToJson(FeedAddress), [s_publisher]);
        var options = TodoUpdates.Read(["--sample", "--update-feed", FeedAddress.ToString(), "--update-key", s_publisher.PublicKey.ToBase64()], out var error);
        Assert.Null(error);
        Assert.NotNull(options);
        return new UpdateCenter(options) { AllowAdHocSigned = true, DownloadRoot = _folder };
    }

    private static Locator Dialog(AppSession ui, string title) => ui.GetByRole(AccessibilityRole.Dialog, title);

    private static HeadlessMenuItem? CheckCommand(TodoHarness ui) => ui.Platform.MenuBar!.ApplicationItems.Find(Command);

    /// <summary>Chooses Check for Updates… in the application menu.</summary>
    private static void CheckForUpdates(TodoHarness ui)
    {
        var command = CheckCommand(ui);
        Assert.NotNull(command);
        Assert.True(command.IsEnabled);
        command.Choose();
        ui.Frames();
    }

    [Fact]
    public void Without_a_feed_the_app_has_no_updates_and_no_command()
    {
        Assert.Null(TodoUpdates.Read(["--sample"], out var error));
        Assert.Null(error);
        using var ui = new TodoHarness();
        Assert.Null(ui.App.Updates);
        Assert.Null(CheckCommand(ui));
    }

    [Fact]
    public void The_feed_and_key_go_together_and_are_checked()
    {
        var key = s_publisher.PublicKey.ToBase64();
        string? Error(params string[] args)
        {
            Assert.Null(TodoUpdates.Read(args, out var error));
            return error;
        }
        Assert.Contains("go together", Error("--update-feed", "https://updates.invalid/feed.json"));
        Assert.Contains("go together", Error("--update-key", key));
        Assert.Contains("needs a value", Error("--update-key", key, "--update-feed"));
        Assert.Contains("more than once", Error("--update-feed", "https://a.invalid/f", "--update-feed", "https://b.invalid/f", "--update-key", key));
        // The feed only over https, or http to this machine.
        Assert.Contains("https address", Error("--update-feed", "http://updates.invalid/feed.json", "--update-key", key));
        Assert.Contains("https address", Error("--update-feed", "feed.json", "--update-key", key));
        Assert.StartsWith("--update-key: ", Error("--update-feed", "https://updates.invalid/feed.json", "--update-key", "not a key"));

        var options = TodoUpdates.Read(["--update-key", s_publisher.PublicKey.ToPem(), "--update-feed", "https://updates.invalid/feed.json"], out var none);
        Assert.Null(none);
        Assert.NotNull(options);
        Assert.Equal(new Uri("https://updates.invalid/feed.json"), options.Feed);
        Assert.Equal(TodoUpdates.App, options.App);
        Assert.Equal(s_publisher.PublicKey, Assert.Single(options.TrustedKeys));
        // The version running is the project's, as the bundle's is made from it.
        Assert.Equal(TodoUpdates.CurrentVersion(), options.CurrentVersion);
        Assert.Null(options.CurrentVersion.Build);
        Assert.Equal(typeof(TodoApp).Assembly.GetName().Version!.Major, options.CurrentVersion.Major);
        Assert.Equal(typeof(TodoApp).Assembly.GetName().Version!.Minor, options.CurrentVersion.Minor);
    }

    [Fact]
    public void Check_for_Updates_finds_a_newer_version_downloads_it_and_restarts_into_it()
    {
        _holdArchive = true;
        using var ui = new TodoHarness(updates: Serve("9.1.0"));
        var installer = ui.Platform.Updates!;
        installer.BundleVersion = "9.1";

        CheckForUpdates(ui);
        var available = Dialog(ui.Ui, UpdateDialogs.AvailableTitle);
        Expect(available).ToBeVisible();
        Expect(ui.Ui.GetByText($"Reminders 9.1.0 is out; you have {TodoUpdates.CurrentVersion().Text}.", LabelMatch.Prefix)).ToBeVisible();
        Expect(ui.Ui.GetByLabel("What's New")).ToBeVisible();
        Expect(ui.Ui.GetByText("Lists can be pinned.\nSearch finds notes too.")).ToBeVisible();

        ui.Ui.GetByRole(AccessibilityRole.Button, "Download").Click();
        Expect(available).Not.ToBeVisible();
        Expect(Dialog(ui.Ui, UpdateDialogs.DownloadingTitle)).ToBeVisible();
        // The first part came, the rest is held: the bar shows how far it got.
        ui.Ui.WaitUntil(() => ui.App.Updates!.Progress is { Received: > 0 });
        Expect(ui.Ui.GetByRole(AccessibilityRole.ProgressIndicator, "Downloaded")).ToBeVisible();
        Expect(ui.Ui.GetByText(string.Format(CultureInfo.CurrentCulture, " of {0:0.0} MB", _archive.Length / 1e6), LabelMatch.Contains)).ToBeVisible();

        _release.TrySetResult();
        var ready = Dialog(ui.Ui, UpdateDialogs.ReadyTitle);
        Expect(ready).ToBeVisible();
        var staged = Assert.Single(installer.Staged);
        Assert.Equal(SHA256.HashData(_archive), staged.ArchiveSha256);
        Assert.True(Assert.Single(installer.StageRequests).AllowAdHocSigned);

        // Restarting quits the app, which installs the update as it exits and opens the new version after.
        ui.Ui.GetByRole(AccessibilityRole.Button, "Restart to Install").Click();
        Assert.True(ui.Platform.HasExited);
        Assert.Same(staged, installer.Installed);
        Assert.False(staged.IsDisposed);
        var relaunch = Assert.Single(installer.Relaunches);
        Assert.Equal("/Applications/Cis Todo.app", relaunch.AppPath);
        Assert.False(relaunch.IsCancelled);
        // The archive went once it was staged, and the download folder as the app quit.
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void An_update_left_for_later_is_installed_on_quitting_without_reopening_the_app()
    {
        using var ui = new TodoHarness(updates: Serve("9.1.0"));
        var installer = ui.Platform.Updates!;
        installer.BundleVersion = "9.1";

        CheckForUpdates(ui);
        ui.Ui.GetByRole(AccessibilityRole.Button, "Download").Click();
        Expect(Dialog(ui.Ui, UpdateDialogs.ReadyTitle)).ToBeVisible();
        ui.Ui.GetByRole(AccessibilityRole.Button, "Later").Click();
        Expect(Dialog(ui.Ui, UpdateDialogs.ReadyTitle)).Not.ToBeVisible();

        // Asked again, the window says it is ready, not checking anew.
        CheckForUpdates(ui);
        Expect(Dialog(ui.Ui, UpdateDialogs.ReadyTitle)).ToBeVisible();
        ui.Ui.GetByRole(AccessibilityRole.Button, "Later").Click();

        Assert.True(ui.Platform.Exit());
        Assert.Same(Assert.Single(installer.Staged), installer.Installed);
        Assert.Empty(installer.Relaunches);
    }

    [Fact]
    public void A_check_finding_nothing_newer_says_the_app_is_up_to_date()
    {
        using var ui = new TodoHarness(updates: Serve("0.0.1"));
        CheckForUpdates(ui);
        var upToDate = Dialog(ui.Ui, UpdateDialogs.UpToDateTitle);
        Expect(upToDate).ToBeVisible();
        Expect(ui.Ui.GetByText($"Reminders {TodoUpdates.CurrentVersion().Text} is the newest version.")).ToBeVisible();
        ui.Ui.GetByRole(AccessibilityRole.Button, "OK").Click();
        Expect(upToDate).Not.ToBeVisible();
        Assert.False(ui.App.ShowingUpdates.Peek());
        Assert.Empty(ui.Platform.Updates!.StageRequests);
    }

    [Fact]
    public void A_newer_version_for_a_newer_system_is_said_in_the_systems_own_names()
    {
        // A system no machine runs yet.
        var needed = new Version(999, 0);
        using (var ui = new TodoHarness(updates: Serve("9.1.0", minimumSystem: needed), names: SystemNames.MacOS))
        {
            CheckForUpdates(ui);
            Expect(ui.Ui.GetByText($"Reminders {TodoUpdates.CurrentVersion().Text} is the newest version for this Mac. A newer one needs macOS 999.0 or later.")).ToBeVisible();
        }
        using (var ui = new TodoHarness(updates: Serve("9.1.0", minimumSystem: needed)))
        {
            CheckForUpdates(ui);
            Expect(ui.Ui.GetByText($"Reminders {TodoUpdates.CurrentVersion().Text} is the newest version for this PC. A newer one needs Windows 999.0 or later.")).ToBeVisible();
        }
    }

    [Fact]
    public void A_copy_that_cant_replace_itself_says_why_and_offers_no_download()
    {
        using var ui = new TodoHarness(updates: Serve("9.1.0"));
        const string Why = "Reminders can't be replaced where it is: it runs from a disk image.";
        ui.Platform.Updates!.Refusal = Why;

        CheckForUpdates(ui);
        Expect(Dialog(ui.Ui, UpdateDialogs.AvailableTitle)).ToBeVisible();
        Expect(ui.Ui.GetByText(Why, LabelMatch.Contains)).ToBeVisible();
        Expect(ui.Ui.GetByRole(AccessibilityRole.Button, "Download")).ToBeDisabled();
        ui.Ui.GetByRole(AccessibilityRole.Button, "Not Now").Click();
        Expect(Dialog(ui.Ui, UpdateDialogs.AvailableTitle)).Not.ToBeVisible();
        Assert.Empty(ui.Platform.Updates.StageRequests);
    }

    [Fact]
    public void A_feed_signed_by_another_key_shows_what_went_wrong()
    {
        using var ui = new TodoHarness(updates: Serve("9.1.0"));
        using var stranger = UpdateSigningKey.Create();
        _feed = SignedFeed.Create(new UpdateFeed(TodoUpdates.App, []).ToJson(FeedAddress), [stranger]);

        CheckForUpdates(ui);
        var failed = Dialog(ui.Ui, UpdateDialogs.FailedTitle);
        Expect(failed).ToBeVisible();
        Assert.Equal(UpdateStatus.Failed, ui.App.Updates!.Status);
        Expect(ui.Ui.GetByText(ui.App.Updates.Error!)).ToBeVisible();
        ui.Ui.GetByRole(AccessibilityRole.Button, "OK").Click();
        Expect(failed).Not.ToBeVisible();
    }
}
