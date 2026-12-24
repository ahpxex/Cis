using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// What the system tells the app (<see cref="Application.SystemEventOccurred"/>) and the state the app tracks of it:
/// screens, colors, activation and hiding, the session's lock, power, keeping awake; played by the headless platform.
/// </summary>
public class SystemStateTests
{
    private static (Application App, HeadlessPlatform Platform) Launch(HeadlessOptions? options = null, ActivationPolicy? policy = null)
    {
        var app = new Application(() => Window("System", size: new Size(300, 200), content: () => Label("Hello")));
        if (policy is { } p) app.ActivationPolicy = p;
        var platform = new HeadlessPlatform(TestSystemFonts.With(options ?? new HeadlessOptions()));
        platform.Launch(app);
        platform.RenderFrames();
        return (app, platform);
    }

    [Fact]
    public void Before_launch_the_state_is_empty_and_what_needs_the_platform_says_so()
    {
        var app = new Application();
        Assert.Empty(app.Screens);
        Assert.Null(app.MainScreen);
        Assert.Null(app.PointerPosition);
        Assert.Null(app.GetSystemColors(ColorScheme.Light));
        Assert.False(app.Activate());
        Assert.False(app.IsHidden);
        app.IsHidden = false;
        Assert.Throws<InvalidOperationException>(() => app.IsHidden = true);
        Assert.Throws<InvalidOperationException>(() => app.PreventSleep("Working"));
        app.Beep();
    }

    [Fact]
    public void A_window_knows_what_its_platform_calls_the_system_once_it_opens()
    {
        var window = Window("Names", size: new Size(300, 200), content: () => Label("Hello"));
        Assert.Throws<InvalidOperationException>(() => window.SystemNames);
        var (app, _) = Launch(new HeadlessOptions { SystemNames = SystemNames.MacOS });
        window.Open(app);
        Assert.Same(SystemNames.MacOS, window.SystemNames);
        Assert.Same(SystemNames.MacOS, app.Platform.SystemNames);
        Assert.Equal("Show in Finder", window.SystemNames.RevealFile);
        // The headless platform's own, whatever system the tests run on: Windows', as its keys are a PC's.
        Assert.Same(SystemNames.Windows, Launch().Platform.SystemNames);
    }

    [Fact]
    public void Heat_and_low_power_mode_are_tracked_and_idle_time_languages_and_folders_read_through()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cis-app-{Guid.NewGuid():N}");
        var (app, platform) = Launch(new HeadlessOptions { FoldersRoot = root, PreferredLanguages = ["de-AT", "en"] });
        var heat = ThermalState.Unknown;
        var saves = false;
        using var watch = new Reactive.Effect(() => (heat, saves) = (app.ThermalState, app.IsLowPowerMode));
        Assert.Equal(ThermalState.Nominal, heat);
        platform.SetThermalState(ThermalState.Critical);
        platform.SetLowPowerMode(true);
        Assert.Equal((ThermalState.Critical, true), (heat, saves));
        platform.SetIdleTime(TimeSpan.FromMinutes(3));
        Assert.Equal(TimeSpan.FromMinutes(3), app.IdleTime);
        Assert.Equal(["de-AT", "en"], app.PreferredLanguages);
        Assert.Equal(platform.Folders, app.Folders);

        var fresh = new Application();
        Assert.Null(fresh.IdleTime);
        Assert.Empty(fresh.PreferredLanguages);
        Assert.Throws<InvalidOperationException>(() => fresh.Folders);
        Assert.Throws<InvalidOperationException>(() => fresh.Settings);
        Assert.Throws<InvalidOperationException>(() => fresh.Restart());
    }

    [Fact]
    public void Restarting_quits_and_has_the_app_opened_again_unless_a_window_stays()
    {
        var (app, platform) = Launch();
        var stays = true;
        app.Windows[0].Closing += request => request.Cancel = stays;
        Assert.False(app.Restart("--again"));
        Assert.Null(platform.RelaunchArguments);
        Assert.False(platform.HasExited);
        stays = false;
        Assert.True(app.Restart("--again"));
        Assert.Equal(["--again"], platform.RelaunchArguments);
        Assert.True(platform.HasExited);

        var (phone, single) = Launch(new HeadlessOptions { CanRelaunch = false });
        Assert.False(phone.Restart());
        Assert.False(single.HasExited);
    }

    [Fact]
    public void The_apps_settings_are_kept_in_its_data_folder_and_written_as_it_ends()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cis-app-{Guid.NewGuid():N}");
        try
        {
            var (app, platform) = Launch(new HeadlessOptions { FoldersRoot = root });
            var size = app.Settings.Get("fontSize", 13.0);
            Assert.Same(app.Settings, app.Settings);
            size.Value = 15;
            Assert.True(app.Quit());
            Assert.True(platform.HasExited);

            var (next, _) = Launch(new HeadlessOptions { FoldersRoot = root });
            Assert.Equal(15, next.Settings.Get("fontSize", 13.0).Value);
            Assert.Equal(Path.Combine(root, "Data", "settings.json"), next.Settings.Path);
            next.Quit();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_tracked_state_follows_what_the_system_tells_and_the_event_comes_after_it()
    {
        var (app, platform) = Launch();
        var events = new List<string>();
        app.SystemEventOccurred += e => events.Add($"{e} active={app.IsActive} hidden={app.IsHidden} locked={app.IsSessionLocked} power={app.Power.Source}");
        var screenCount = 0;
        var active = true;
        var power = PowerSource.Unknown;
        using var watchScreens = new Reactive.Effect(() => screenCount = app.Screens.Count);
        using var watchActive = new Reactive.Effect(() => active = app.IsActive);
        using var watchPower = new Reactive.Effect(() => power = app.Power.Source);
        Assert.Equal(1, screenCount);
        Assert.Equal(PowerSource.External, power);
        Assert.Equal(platform.Screens[0], app.MainScreen);

        platform.SetScreens(platform.Screens[0], new Screen("2", "Second", new Rect(1440, 0, 800, 600), new Rect(1440, 0, 800, 600), 1, 60, false));
        Assert.Equal(2, screenCount);
        platform.SetActive(false);
        Assert.False(active);
        platform.SetPower(new PowerState(PowerSource.Battery, 0.5, false));
        Assert.Equal(PowerSource.Battery, power);
        platform.SetSessionLocked(true);
        Assert.True(app.IsSessionLocked);

        app.IsHidden = true;
        Assert.True(app.IsHidden);
        Assert.True(platform.IsHidden);
        Assert.True(app.Activate());
        Assert.False(app.IsHidden);
        Assert.True(app.IsActive);

        Assert.Equal(
            [
                "ScreensChanged active=True hidden=False locked=False power=External",
                "Deactivated active=False hidden=False locked=False power=External",
                "PowerChanged active=False hidden=False locked=False power=Battery",
                "SessionLocked active=False hidden=False locked=True power=Battery",
                "Hidden active=False hidden=True locked=True power=Battery",
                "Unhidden active=False hidden=False locked=True power=Battery",
                "Activated active=True hidden=False locked=True power=Battery",
            ],
            events);
    }

    [Fact]
    public void A_theme_computed_from_the_system_colors_follows_the_users_choice()
    {
        var (app, platform) = Launch();
        var accent = default(Color);
        using var watch = new Reactive.Effect(() => accent = app.GetSystemColors(ColorScheme.Light)!.Value.Accent);
        Assert.Equal(Color.FromRgb(0x00, 0x7A, 0xFF), accent);

        var purple = Color.FromRgb(0x95, 0x3D, 0x96);
        platform.SetSystemColors(new SystemColors(purple, purple), null);
        Assert.Equal(purple, accent);
    }

    [Fact]
    public void The_input_settings_follow_what_the_user_set_tracked_and_are_cis_own_before_launch()
    {
        Assert.Same(InputSettings.Default, new Application().InputSettings);
        Assert.Same(InputSettings.Default, new Window().InputSettings);
        var underlined = InputSettings.Default with { UnderlinesAccessKeys = true };
        var (app, platform) = Launch(new HeadlessOptions { InputSettings = underlined });
        var window = app.MainWindow!;
        Assert.Same(underlined, app.InputSettings);
        var events = new List<SystemEvent>();
        app.SystemEventOccurred += events.Add;
        var seen = new List<bool>();
        using var watch = new Reactive.Effect(() => seen.Add(window.InputSettings.UnderlinesAccessKeys));

        platform.SetInputSettings(InputSettings.Default);
        Assert.Equal([true, false], seen);
        Assert.Same(InputSettings.Default, window.InputSettings);
        Assert.Equal([SystemEvent.InputSettingsChanged], events);
    }

    [Fact]
    public void A_window_is_on_the_screen_with_most_of_it_and_tracking_follows_it_across_screens()
    {
        var (app, platform) = Launch();
        var window = app.MainWindow!;
        var right = new Screen("2", "Second", new Rect(1440, 0, 800, 600), new Rect(1440, 0, 800, 600), 2, 120, false);
        platform.SetScreens(platform.Screens[0], right);
        string? on = null;
        using var watch = new Reactive.Effect(() => on = window.Screen?.Name);
        Assert.Equal("Headless Display", on);

        platform.Views[0].Move(new Point(1500, 50));
        Assert.Equal("Second", on);
        window.Minimize();
        Assert.Null(on);
        window.Restore();
        Assert.Equal("Second", on);
        app.IsHidden = true;
        Assert.Null(on);
    }

    [Fact]
    public void Keeping_awake_lasts_until_disposed_or_the_app_exits_and_the_policy_set_before_launch_applies()
    {
        var (app, platform) = Launch(policy: ActivationPolicy.Accessory);
        Assert.Equal(ActivationPolicy.Accessory, platform.ActivationPolicy);
        Assert.Equal(ActivationPolicy.Accessory, app.ActivationPolicy);
        app.ActivationPolicy = ActivationPolicy.Regular;
        Assert.Equal(ActivationPolicy.Regular, platform.ActivationPolicy);

        var export = app.PreventSleep("Exporting");
        var video = app.PreventSleep("Playing", SleepPrevention.Display);
        Assert.Equal(["Exporting", "Playing"], platform.SleepPreventions.Select(p => p.Reason));
        export.Dispose();
        export.Dispose();
        Assert.Equal(SleepPrevention.Display, Assert.Single(platform.SleepPreventions).What);
        Assert.True(platform.Exit());
        Assert.Empty(platform.SleepPreventions);
        video.Dispose();

        app.Beep();
        Assert.Equal(1, platform.Beeps);
    }

    [Fact]
    public void A_global_shortcut_takes_the_platforms_shortcut_modifier_says_why_it_was_refused_and_is_given_up_on_exit()
    {
        Assert.Throws<InvalidOperationException>(() => new Application().TryRegisterGlobalShortcut(new KeyGesture(Key.F13), () => { }, out _));
        var spotlight = new MenuShortcut(Key.Space, KeyModifiers.Meta);
        var (app, platform) = Launch(new HeadlessOptions { SystemShortcuts = [spotlight] });
        Assert.True(app.SupportsGlobalShortcuts);
        var heard = 0;
        var gesture = KeyGesture.Shortcut(Key.K, KeyModifiers.Shift);
        var held = app.TryRegisterGlobalShortcut(gesture, () => heard++, out var status, "Count one more");
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        Assert.NotNull(held);
        Assert.Equal(gesture, held.Gesture);
        Assert.Same(held, Assert.Single(app.GlobalShortcuts));
        var shortcut = new MenuShortcut(Key.K, gesture.ModifiersFor(platform.KeyBindings));
        Assert.Equal("Count one more", platform.GlobalShortcuts!.DescriptionOf(shortcut));
        Assert.True(platform.GlobalShortcuts.Press(shortcut));
        Assert.Equal(1, heard);

        Assert.Null(app.TryRegisterGlobalShortcut(gesture, () => { }, out status));
        Assert.Equal(GlobalShortcutStatus.TakenByThisApp, status);
        Assert.Null(app.TryRegisterGlobalShortcut(new KeyGesture(Key.Space, KeyModifiers.Meta), () => { }, out status));
        Assert.Equal(GlobalShortcutStatus.TakenBySystem, status);
        Assert.Throws<ArgumentException>(() => app.TryRegisterGlobalShortcut(new KeyGesture(Key.A), () => { }, out _));
        Assert.Single(app.GlobalShortcuts);

        held.Dispose();
        Assert.False(held.IsHeld);
        Assert.Empty(app.GlobalShortcuts);
        Assert.False(platform.GlobalShortcuts.Press(shortcut));
        held = app.TryRegisterGlobalShortcut(gesture, () => heard++, out _);
        Assert.True(platform.Exit());
        Assert.False(held!.IsHeld);
        Assert.Empty(app.GlobalShortcuts);
        Assert.Empty(platform.GlobalShortcuts.Registered);

        // A platform without them says so.
        var (bare, _) = Launch(new HeadlessOptions { HasGlobalShortcuts = false });
        Assert.False(bare.SupportsGlobalShortcuts);
        Assert.Null(bare.TryRegisterGlobalShortcut(gesture, () => { }, out status));
        Assert.Equal(GlobalShortcutStatus.NotSupported, status);
    }

    [Fact]
    public void A_global_shortcut_the_desktop_refuses_later_ends_and_can_be_registered_again()
    {
        var (app, platform) = Launch(new HeadlessOptions());
        var gesture = KeyGesture.Shortcut(Key.K, KeyModifiers.Shift);
        var shortcut = new MenuShortcut(Key.K, gesture.ModifiersFor(platform.KeyBindings));
        var held = app.TryRegisterGlobalShortcut(gesture, () => { }, out _)!;
        var ended = 0;
        held.Ended += () =>
        {
            ended++;
            Assert.False(held.IsHeld);
            Assert.Empty(app.GlobalShortcuts);
        };
        Assert.True(platform.GlobalShortcuts!.Refuse(shortcut));
        Assert.Equal(1, ended);
        Assert.False(platform.GlobalShortcuts.Refuse(shortcut));
        Assert.False(platform.GlobalShortcuts.Press(shortcut));
        held.Dispose();

        // One the app gives up itself says nothing.
        held = app.TryRegisterGlobalShortcut(gesture, () => { }, out var status)!;
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        held.Ended += () => ended++;
        held.Dispose();
        Assert.Equal(1, ended);
    }

    [Fact]
    public void Opening_at_login_is_read_as_the_app_launches_and_comes_back_and_set_through_the_platform()
    {
        var before = new Application();
        Assert.Null(before.LaunchAtLogin);
        Assert.Throws<InvalidOperationException>(() => before.SetLaunchAtLogin(true));

        var (app, platform) = Launch(new HeadlessOptions { LaunchAtLoginNeedsApproval = true });
        var login = Assert.IsType<HeadlessLaunchAtLogin>(platform.LaunchAtLogin);
        var seen = new List<LaunchAtLoginStatus?>();
        using var effect = new Effect(() => seen.Add(app.LaunchAtLogin));
        Assert.Equal([LaunchAtLoginStatus.Off], seen);

        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, app.SetLaunchAtLogin(true));
        Assert.Equal([LaunchAtLoginStatus.Off, LaunchAtLoginStatus.NeedsApproval], seen);
        app.OpenLoginItemsSettings();
        Assert.Equal(1, login.SettingsOpened);

        // Allowed in the system's settings meanwhile: read as the app comes back.
        login.Approve();
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, app.LaunchAtLogin);
        platform.SetActive(false);
        platform.SetActive(true);
        Assert.Equal(LaunchAtLoginStatus.On, app.LaunchAtLogin);

        Assert.Equal(LaunchAtLoginStatus.Off, app.SetLaunchAtLogin(false));
        Assert.Equal(LaunchAtLoginStatus.Off, app.LaunchAtLogin);

        var (bare, _) = Launch(new HeadlessOptions { HasLaunchAtLogin = false });
        Assert.Null(bare.LaunchAtLogin);
        Assert.Throws<InvalidOperationException>(() => bare.SetLaunchAtLogin(true));
        bare.OpenLoginItemsSettings();
    }

    [Fact]
    public void A_later_run_of_the_app_is_heard_with_its_arguments_and_folder()
    {
        var (app, platform) = Launch();
        var heard = new List<SecondInstance>();
        app.SecondInstanceStarted += heard.Add;
        platform.StartSecondInstance(["notes.txt", TestPaths.Rooted("/tmp/other.txt")], TestPaths.Rooted("/Users/someone/Documents"));
        var instance = Assert.Single(heard);
        Assert.Equal(["notes.txt", TestPaths.Rooted("/tmp/other.txt")], instance.Arguments);
        Assert.Equal(TestPaths.Rooted("/Users/someone/Documents/notes.txt"), instance.ResolvePath(instance.Arguments[0]));
        Assert.Equal(TestPaths.Rooted("/tmp/other.txt"), instance.ResolvePath(instance.Arguments[1]));
        Assert.Throws<ArgumentException>(() => instance.ResolvePath(""));
    }

    [Fact]
    public async Task A_bookmarked_file_is_reached_again_where_it_was_moved_and_its_stale_bookmark_made_again()
    {
        var folder = Directory.CreateTempSubdirectory("cis-ui-bookmarks-");
        try
        {
            var (app, platform) = Launch();
            Assert.True(app.KeepsBookmarks);
            var file = System.IO.Path.Combine(folder.FullName, "Reminders.json");
            File.WriteAllText(file, "first");
            var made = app.CreateBookmarkAsync(file);
            platform.RunUntil(() => made.IsCompleted);
            var bookmark = await made;

            var moved = System.IO.Path.Combine(folder.FullName, "Kept.json");
            platform.FileBookmarks!.Move(file, moved);
            var used = app.UseBookmarkAsync(bookmark, path =>
            {
                Assert.Equal(1, platform.FileBookmarks.OpenAccesses);
                File.WriteAllText(path, "again");
                return path.Length;
            });
            platform.RunUntil(() => used.IsCompleted);
            var result = (await used)!;
            Assert.Equal(moved, result.Path);
            Assert.Equal(moved.Length, result.Result);
            Assert.True(result.Renewed);
            Assert.NotEqual(bookmark, result.Bookmark);
            Assert.Equal("again", File.ReadAllText(moved));
            Assert.Equal(0, platform.FileBookmarks.OpenAccesses);

            // Made again after each use, as the work may have replaced the file; one of a file that's gone is null.
            var renewed = app.UseBookmarkAsync(result.Bookmark, File.ReadAllText);
            platform.RunUntil(() => renewed.IsCompleted);
            var renewedResult = (await renewed)!;
            Assert.Equal("again", renewedResult.Result);
            Assert.True(renewedResult.Renewed);
            Assert.NotEqual(result.Bookmark, renewedResult.Bookmark);
            // The work removed the item: the bookmark given is kept.
            var removed = app.UseBookmarkAsync(renewedResult.Bookmark, path =>
            {
                File.Delete(path);
                return true;
            });
            platform.RunUntil(() => removed.IsCompleted);
            Assert.False((await removed)!.Renewed);
            Assert.Same(renewedResult.Bookmark, (await removed)!.Bookmark);
            File.WriteAllText(moved, "again");
            File.Delete(moved);
            var gone = app.UseBookmarkAsync(result.Bookmark, File.ReadAllText);
            platform.RunUntil(() => gone.IsCompleted);
            Assert.Null(await gone);

            // What the app's work throws fails the task, and the access still ends.
            File.WriteAllText(file, "back");
            var again = app.CreateBookmarkAsync(file);
            platform.RunUntil(() => again.IsCompleted);
            var failing = app.UseBookmarkAsync<int>(await again, _ => throw new IOException("disk full"));
            platform.RunUntil(() => failing.IsCompleted);
            Assert.Equal("disk full", (await Assert.ThrowsAsync<IOException>(() => failing)).Message);
            Assert.Equal(0, platform.FileBookmarks.OpenAccesses);

            var missing = app.CreateBookmarkAsync(System.IO.Path.Combine(folder.FullName, "none.json"));
            platform.RunUntil(() => missing.IsCompleted);
            await Assert.ThrowsAsync<IOException>(() => missing);
            Assert.Throws<ArgumentException>(() => { _ = app.CreateBookmarkAsync("Reminders.json"); });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Without_bookmarks_on_the_platform_the_app_is_told_so()
    {
        var app = new Application(() => Window("System", size: new Size(300, 200), content: () => Label("Hello")));
        Assert.False(app.KeepsBookmarks);
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { HasFileBookmarks = false }));
        platform.Launch(app);
        Assert.False(app.KeepsBookmarks);
        Assert.Throws<InvalidOperationException>(() => { _ = app.CreateBookmarkAsync("/tmp/a.json"); });
        Assert.Throws<InvalidOperationException>(() => { _ = app.UseBookmarkAsync([1], File.ReadAllText); });
    }

    [Fact]
    public async Task A_permissions_status_is_read_again_as_the_app_comes_back_and_after_a_request()
    {
        var before = new Application();
        Assert.False(before.Permissions.AsksPermissions);
        Assert.Equal(PermissionStatus.NotDetermined, before.Permissions.Status(PermissionKind.Camera));
        Assert.Throws<InvalidOperationException>(() => { _ = before.Permissions.RequestAsync(PermissionKind.Camera); });
        before.Permissions.OpenSettings(PermissionKind.Camera);

        var (app, platform) = Launch(new HeadlessOptions { UsageDescriptions = [PermissionKind.Camera] });
        var permissions = Assert.IsType<HeadlessPermissions>(platform.Permissions);
        Assert.True(app.Permissions.AsksPermissions);
        var seen = new List<PermissionStatus>();
        using var effect = new Effect(() => seen.Add(app.Permissions.Status(PermissionKind.Camera)));
        Assert.Equal([PermissionStatus.NotDetermined], seen);

        var asked = app.Permissions.RequestAsync(PermissionKind.Camera);
        Assert.Equal([PermissionKind.Camera], permissions.Asking);
        permissions.Answer(PermissionKind.Camera, allow: false);
        platform.RunUntil(() => asked.IsCompleted);
        Assert.Equal(PermissionStatus.Denied, await asked);
        Assert.Equal([PermissionStatus.NotDetermined, PermissionStatus.Denied], seen);

        // Allowed in the system's settings meanwhile: read as the app comes back.
        app.Permissions.OpenSettings(PermissionKind.Camera);
        Assert.Equal([PermissionKind.Camera], permissions.SettingsOpened);
        platform.SetActive(false);
        permissions.SetStatus(PermissionKind.Camera, PermissionStatus.Granted);
        Assert.Equal(PermissionStatus.Denied, seen[^1]);
        platform.SetActive(true);
        Assert.Equal(PermissionStatus.Granted, seen[^1]);

        // Not declared: refused before the system is asked.
        Assert.Throws<InvalidOperationException>(() => { _ = app.Permissions.RequestAsync(PermissionKind.Microphone); });

        // Where the platform asks no permissions, the app has them all.
        var (bare, _) = Launch(new HeadlessOptions { HasPermissions = false });
        Assert.False(bare.Permissions.AsksPermissions);
        Assert.Equal(PermissionStatus.Granted, bare.Permissions.Status(PermissionKind.ScreenRecording));
        Assert.Equal(PermissionStatus.Granted, await bare.Permissions.RequestAsync(PermissionKind.Microphone));
        bare.Permissions.OpenSettings(PermissionKind.Microphone);
    }

    [Fact]
    public async Task The_user_authenticates_in_the_systems_prompt_and_where_they_cant_be_asked_the_app_hears_so()
    {
        var before = new Application();
        Assert.Equal(Biometry.None, before.Biometry);
        Assert.False(before.CanAuthenticateUser);
        Assert.Equal(AuthenticationResult.Unavailable, await before.AuthenticateUserAsync("reset all settings"));

        var (app, platform) = Launch(new HeadlessOptions { Biometry = Biometry.TouchId });
        Assert.Equal(Biometry.TouchId, app.Biometry);
        Assert.True(app.CanAuthenticateUser);
        var authentication = Assert.IsType<HeadlessUserAuthentication>(platform.UserAuthentication);
        var asked = app.AuthenticateUserAsync("reset all settings");
        Assert.Equal(("reset all settings", false), authentication.Asking);
        authentication.Answer(AuthenticationResult.Succeeded);
        platform.RunUntil(() => asked.IsCompleted);
        Assert.Equal(AuthenticationResult.Succeeded, await asked);
        Assert.Throws<ArgumentException>(() => { _ = app.AuthenticateUserAsync(""); });

        var (none, _) = Launch(new HeadlessOptions { HasUserAuthentication = false });
        Assert.False(none.CanAuthenticateUser);
        Assert.Equal(AuthenticationResult.Unavailable, await none.AuthenticateUserAsync("reset all settings"));
    }

    [Fact]
    public void What_the_user_can_authenticate_with_is_tracked_and_markup_reads_it_again_as_it_changes()
    {
        var (app, platform) = Launch(new HeadlessOptions { HasDevicePassword = false });
        var computed = 0;
        var said = new Computed<string>(() =>
        {
            computed++;
            return app.CanAuthenticateUser ? $"Ask with {app.Biometry}" : "Nothing to ask with";
        });
        Assert.Equal("Nothing to ask with", said.Value);
        var events = new List<SystemEvent>();
        app.SystemEventOccurred += events.Add;

        platform.UserAuthentication!.SetDevice(hasDevicePassword: true, Biometry.TouchId);
        Assert.Equal("Ask with TouchId", said.Value);
        Assert.Equal([SystemEvent.UserAuthenticationChanged], events);
        platform.UserAuthentication.SetDevice(hasDevicePassword: true, Biometry.None);
        Assert.Equal("Ask with None", said.Value);
        Assert.Equal(3, computed);

    }

    [Fact]
    public void Markup_bound_to_what_the_user_can_authenticate_with_follows_it()
    {
        Label? label = null;
        Application? app = null;
        app = new Application(() => Window("System", size: new Size(300, 200), content: () =>
            label = Label(Bind(() => app!.CanAuthenticateUser ? $"Ask with {app.Biometry}" : "Nothing to ask with"))));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { HasDevicePassword = false }));
        platform.Launch(app);
        platform.RenderFrames();
        Assert.Equal("Nothing to ask with", label!.Text);

        platform.UserAuthentication!.SetDevice(hasDevicePassword: true, Biometry.TouchId);
        platform.RenderFrames();
        Assert.Equal("Ask with TouchId", label.Text);
        platform.UserAuthentication.SetDevice(hasDevicePassword: false, Biometry.None);
        platform.RenderFrames();
        Assert.Equal("Nothing to ask with", label.Text);
    }

    [Fact]
    public void Quitting_asks_the_windows_and_running_on_without_any_is_kept_from_before_launch()
    {
        var app = new Application(() => Window("System", size: new Size(300, 200), content: () => Label("Hello")));
        Assert.Throws<InvalidOperationException>(() => app.Quit());
        Assert.True(app.QuitsWhenLastWindowCloses);
        app.QuitsWhenLastWindowCloses = false;
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        Assert.False(platform.QuitsWithLastView);
        Assert.False(app.QuitsWhenLastWindowCloses);

        // A window refusing to close keeps the app, and every window, open.
        var refuse = true;
        app.MainWindow!.Closing += request => request.Cancel = refuse;
        Assert.False(app.Quit());
        Assert.False(platform.HasExited);
        Assert.Single(platform.Views);
        refuse = false;
        Assert.True(app.Quit());
        Assert.True(platform.HasExited);
        Assert.Empty(platform.Views);
    }
}
