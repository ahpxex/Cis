namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void The_screens_are_the_main_screen_until_set_and_a_view_is_on_the_one_with_most_of_it()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { MainScreen = new Rect(0, 0, 1000, 700), Scale = 2 });
        var app = new RecordingApplication { ViewCount = 0 };
        platform.Launch(app);
        var main = Assert.Single(platform.Screens);
        // The refresh rate is the options' frame interval's, 60 times a second as near as ticks get.
        Assert.Equal(60, main.RefreshRate, 2);
        Assert.Equal(new Screen("main", "Headless Display", new Rect(0, 0, 1000, 700), new Rect(0, 25, 1000, 675), 2, main.RefreshRate, true), main);

        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(400, 300) }, new RecordingHandler());
        Assert.Same(main, view.Screen);

        // A second screen to the right: the view moved mostly onto it is on it; the screens changing is told.
        var right = new Screen("2", "Studio Display", new Rect(1000, 0, 1600, 900), new Rect(1000, 0, 1600, 900), 2, 60, false);
        platform.SetScreens(main, right);
        Assert.Equal(["launched", "system ScreensChanged"], app.Calls);
        Assert.Equal([main, right], platform.Screens);
        view.Move(new Point(900, 100));
        Assert.Same(right, view.Screen);
        view.Move(new Point(5000, 100));
        Assert.Null(view.Screen);

        // Off screen while hidden, minimized or with the app hidden; full screen, on the main one.
        view.Move(new Point(900, 100));
        Assert.True(view.TrySetHidden(true));
        Assert.Null(view.Screen);
        Assert.True(view.TrySetHidden(false));
        Assert.True(view.TrySetMinimized(true));
        Assert.Null(view.Screen);
        Assert.True(view.TrySetMinimized(false));
        Assert.True(platform.TryHide(true));
        Assert.Null(view.Screen);
        Assert.True(platform.TryHide(false));
        Assert.True(view.TrySetMaximized(true));
        Assert.Same(main, view.Screen);

        Assert.Throws<ArgumentException>(() => platform.SetScreens());
        Assert.Throws<ArgumentException>(() => platform.SetScreens(right, main));
        Assert.Throws<ArgumentException>(() => platform.SetScreens(main, main));
    }

    [Fact]
    public void Hiding_the_app_hides_its_views_and_makes_it_inactive_and_activating_brings_them_back()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication();
        platform.Launch(app);
        var handler = app.Handlers[0];
        handler.Calls.Clear();
        Assert.True(platform.IsActive);

        Assert.True(platform.TryHide(true));
        Assert.True(platform.IsHidden);
        Assert.False(platform.IsActive);
        Assert.False(platform.Views[0].IsVisible);
        Assert.Equal(["launched", "system Hidden", "system Deactivated"], app.Calls);
        Assert.Equal(["visible False"], handler.Calls);
        // Hiding again tells nothing.
        Assert.True(platform.TryHide(true));
        Assert.Equal(3, app.Calls.Count);

        Assert.True(platform.TryActivate());
        Assert.Equal(1, platform.ActivationRequests);
        Assert.False(platform.IsHidden);
        Assert.True(platform.IsActive);
        Assert.True(platform.Views[0].IsVisible);
        Assert.Equal(["launched", "system Hidden", "system Deactivated", "system Unhidden", "system Activated"], app.Calls);
        Assert.Equal(["visible False", "visible True"], handler.Calls);

        // The user going to another app and back.
        platform.SetActive(false);
        platform.SetActive(true);
        Assert.Equal(["system Deactivated", "system Activated"], app.Calls[^2..]);

        // Shown again by the app itself, it isn't made active; asked for again by the user, it is told.
        Assert.True(platform.TryHide(true));
        Assert.True(platform.TryHide(false));
        Assert.False(platform.IsActive);
        platform.Reopen();
        Assert.Equal(["system Hidden", "system Deactivated", "system Unhidden", "system Reopened"], app.Calls[^4..]);
        Assert.True(platform.QuitsWithLastView);
        platform.QuitsWithLastView = false;
        Assert.False(platform.QuitsWithLastView);

        // A phone's app can't be hidden or change how it shows.
        var phone = new HeadlessPlatform(new HeadlessOptions { SupportsMultipleViews = false });
        Assert.False(phone.TryHide(true));
        Assert.False(phone.TryActivate());
        Assert.False(phone.TrySetActivationPolicy(ActivationPolicy.Accessory));
        Assert.Equal(ActivationPolicy.Regular, phone.ActivationPolicy);
        Assert.True(platform.TrySetActivationPolicy(ActivationPolicy.Accessory));
        Assert.Equal(ActivationPolicy.Accessory, platform.ActivationPolicy);
    }

    [Fact]
    public void Sleep_the_screens_and_the_session_lock_are_told_and_hide_the_views_while_they_last()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication();
        // Before launch the state changes, but nothing is told.
        platform.SetSessionLocked(true);
        platform.SetSessionLocked(false);
        platform.Launch(app);
        var view = platform.Views[0];

        platform.Sleep();
        Assert.True(platform.IsAsleep);
        Assert.True(platform.ScreensAsleep);
        Assert.False(view.IsVisible);
        platform.Wake();
        Assert.True(view.IsVisible);
        platform.SetSessionLocked(true);
        Assert.True(platform.IsSessionLocked);
        Assert.False(view.IsVisible);
        // The screens sleeping while locked: still unseen once they wake, until unlocked.
        platform.SetScreensAsleep(true);
        platform.SetScreensAsleep(false);
        Assert.False(view.IsVisible);
        platform.SetSessionLocked(false);
        Assert.True(view.IsVisible);

        Assert.Equal(
            ["launched", "system WillSleep", "system ScreensSlept", "system Woke", "system ScreensWoke", "system SessionLocked",
                "system ScreensSlept", "system ScreensWoke", "system SessionUnlocked"],
            app.Calls);
        Assert.Equal(
            [SystemEvent.WillSleep, SystemEvent.ScreensSlept, SystemEvent.Woke, SystemEvent.ScreensWoke, SystemEvent.SessionLocked,
                SystemEvent.ScreensSlept, SystemEvent.ScreensWoke, SystemEvent.SessionUnlocked],
            platform.SystemEvents);
    }

    [Fact]
    public void Power_is_told_when_it_changes_and_keeping_awake_lasts_until_released_or_the_app_exits()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication { ViewCount = 0 };
        platform.Launch(app);
        Assert.Equal(new PowerState(PowerSource.External, null, false), platform.Power);

        platform.SetPower(new PowerState(PowerSource.Battery, 0.8, false));
        platform.SetPower(new PowerState(PowerSource.Battery, 0.8, false));
        Assert.Equal(new PowerState(PowerSource.Battery, 0.8, false), platform.Power);
        Assert.Equal(["launched", "system PowerChanged"], app.Calls);
        Assert.Throws<ArgumentOutOfRangeException>(() => platform.SetPower(new PowerState(PowerSource.Battery, 1.5, false)));

        var download = platform.PreventSleep(SleepPrevention.System, "Downloading 3 books");
        var video = platform.PreventSleep(SleepPrevention.Display, "Playing a video");
        Assert.NotNull(download);
        Assert.Equal(["Downloading 3 books", "Playing a video"], platform.SleepPreventions.Select(p => p.Reason));
        Assert.Equal(SleepPrevention.Display, platform.SleepPreventions[1].What);
        download.Dispose();
        download.Dispose();
        var left = Assert.Single(platform.SleepPreventions);
        Assert.Throws<ArgumentException>(() => platform.PreventSleep(SleepPrevention.System, " "));

        Assert.True(platform.Exit());
        Assert.Empty(platform.SleepPreventions);
        Assert.True(left.IsReleased);
        Assert.Same(left, Assert.IsType<HeadlessSleepPrevention>(video));
        // Exited, the app is told nothing more.
        platform.SetPower(new PowerState(PowerSource.External, 0.8, true));
        Assert.Equal(["launched", "system PowerChanged", "exiting"], app.Calls);
    }

    [Fact]
    public void System_colors_differ_by_appearance_and_their_change_is_told()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication { ViewCount = 0 };
        platform.Launch(app);
        Assert.Equal(Color.FromRgb(0x00, 0x7A, 0xFF), platform.GetSystemColors(ColorScheme.Light)!.Value.Accent);
        Assert.Equal(Color.FromRgb(0x0A, 0x84, 0xFF), platform.GetSystemColors(ColorScheme.Dark)!.Value.Accent);

        var purple = new SystemColors(Color.FromRgb(0x95, 0x3D, 0x96), Color.FromRgb(0xDF, 0xC5, 0xDF));
        platform.SetSystemColors(purple, null);
        Assert.Equal(purple, platform.GetSystemColors(ColorScheme.Light));
        Assert.Null(platform.GetSystemColors(ColorScheme.Dark));
        Assert.Equal(["launched", "system ColorsChanged"], app.Calls);

        // The pointer is where the test put it; the alert sound is counted.
        Assert.Null(platform.PointerPosition);
        platform.MovePointer(new Point(10, 20));
        Assert.Equal(new Point(10, 20), platform.PointerPosition);
        platform.Beep();
        Assert.Equal(1, platform.Beeps);
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { LightSystemColors = null }).GetSystemColors(ColorScheme.Light));
    }

    [Fact]
    public void Input_settings_are_the_options_and_a_change_is_told_once_it_is_one()
    {
        Assert.Same(InputSettings.Default, new HeadlessPlatform().InputSettings);
        var slow = InputSettings.Default with { ToolTipDelay = TimeSpan.FromSeconds(2) };
        var platform = new HeadlessPlatform(new HeadlessOptions { InputSettings = slow });
        Assert.Same(slow, platform.InputSettings);
        var app = new RecordingApplication { ViewCount = 0 };
        platform.Launch(app);

        var steady = slow with { CaretBlink = null, UnderlinesAccessKeys = true };
        platform.SetInputSettings(steady);
        Assert.Same(steady, platform.InputSettings);
        // The same settings again change nothing, and aren't told.
        platform.SetInputSettings(steady with { });
        Assert.Equal(["launched", "system InputSettingsChanged"], app.Calls);
        Assert.Equal([SystemEvent.InputSettingsChanged], platform.SystemEvents);
    }
}
