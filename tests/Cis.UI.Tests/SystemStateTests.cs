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
        var held = app.TryRegisterGlobalShortcut(gesture, () => heard++, out var status);
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        Assert.NotNull(held);
        Assert.Equal(gesture, held.Gesture);
        Assert.Same(held, Assert.Single(app.GlobalShortcuts));
        var shortcut = new MenuShortcut(Key.K, gesture.ModifiersFor(platform.KeyBindings));
        Assert.True(platform.GlobalShortcuts!.Press(shortcut));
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
        platform.StartSecondInstance(["notes.txt", "/tmp/other.txt"], "/Users/someone/Documents");
        var instance = Assert.Single(heard);
        Assert.Equal(["notes.txt", "/tmp/other.txt"], instance.Arguments);
        Assert.Equal("/Users/someone/Documents/notes.txt", instance.ResolvePath(instance.Arguments[0]));
        Assert.Equal("/tmp/other.txt", instance.ResolvePath(instance.Arguments[1]));
        Assert.Throws<ArgumentException>(() => instance.ResolvePath(""));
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
