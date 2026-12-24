using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

/// <summary>
/// What the app shows outside its views, as the headless backend keeps it: the menu bar, the app's icon, status items
/// and notifications.
/// </summary>
public partial class HeadlessTests
{
    private static KeyEvent Down(Key key, KeyModifiers modifiers) => new(KeyEventKind.Down, key, key, modifiers, false, TimeSpan.Zero);

    [Fact]
    public void The_platforms_own_menus_go_once_and_only_among_the_bars_menus()
    {
        var platform = new HeadlessPlatform();
        var bar = platform.MenuBar!;

        bar.Menus.Insert(0, NativeMenuItemKind.EditMenu);
        Assert.Throws<ArgumentException>(() => bar.Menus.Insert(1, NativeMenuItemKind.EditMenu));
        var file = bar.Menus.Insert(0, NativeMenuItemKind.Submenu);
        Assert.Throws<ArgumentException>(() => file.Submenu!.Insert(0, NativeMenuItemKind.WindowMenu));
        Assert.Throws<ArgumentException>(() => bar.ApplicationItems.Insert(0, NativeMenuItemKind.EditMenu));
        bar.Menus.Insert(2, NativeMenuItemKind.WindowMenu);

        file.Text = "File";
        bar.Menus.Move(0, 2);
        Assert.Equal("[Edit menu]\n[Window menu]\n\"File\"\n", bar.Menus.Describe());
        bar.Menus.RemoveAt(0);
        Assert.Equal(2, bar.Menus.Count);
    }

    [Fact]
    public void Only_a_shown_enabled_command_can_be_chosen()
    {
        var platform = new HeadlessPlatform();
        var chosen = 0;
        var menu = platform.AppTile!.Menu;
        var command = menu.Insert(0, NativeMenuItemKind.Command, () => chosen++);
        var separator = menu.Insert(1, NativeMenuItemKind.Separator);
        var submenu = menu.Insert(2, NativeMenuItemKind.Submenu);

        menu[0].Choose();
        command.IsEnabled = false;
        Assert.Throws<InvalidOperationException>(menu[0].Choose);
        command.IsEnabled = true;
        command.IsVisible = false;
        Assert.Throws<InvalidOperationException>(menu[0].Choose);
        Assert.Throws<InvalidOperationException>(menu[1].Choose);
        Assert.Throws<InvalidOperationException>(menu[2].Choose);
        Assert.Equal(1, chosen);
        Assert.Null(separator.Submenu);
        Assert.NotNull(submenu.Submenu);
    }

    [Fact]
    public void A_key_the_view_leaves_chooses_the_menu_command_it_is_the_shortcut_of()
    {
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform();
        platform.Launch(app);
        var view = platform.Views[0];
        view.SetFocus(true);
        var chosen = new List<string>();
        var file = platform.MenuBar!.Menus.Insert(0, NativeMenuItemKind.Submenu);
        var open = file.Submenu!.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("open"));
        open.Shortcut = new MenuShortcut(Key.O, KeyModifiers.Control);
        var settings = platform.MenuBar.ApplicationItems.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("settings"));
        settings.Shortcut = new MenuShortcut(Key.Comma, KeyModifiers.Control);

        // The view uses it: the menu doesn't see it.
        Assert.True(view.SendKey(Down(Key.O, KeyModifiers.Control)));
        Assert.Empty(chosen);

        app.Handlers[0].UsesKeys = false;
        Assert.True(view.SendKey(Down(Key.O, KeyModifiers.Control)));
        Assert.True(view.SendKey(Down(Key.Comma, KeyModifiers.Control)));
        // Other modifiers, a release, or a disabled or hidden command: nothing.
        Assert.False(view.SendKey(Down(Key.O, KeyModifiers.Control | KeyModifiers.Shift)));
        Assert.False(view.SendKey(new KeyEvent(KeyEventKind.Up, Key.O, Key.O, KeyModifiers.Control, false, TimeSpan.Zero)));
        open.IsEnabled = false;
        Assert.False(view.SendKey(Down(Key.O, KeyModifiers.Control)));
        open.IsEnabled = true;
        file.IsVisible = false;
        Assert.False(view.SendKey(Down(Key.O, KeyModifiers.Control)));
        Assert.Equal(["open", "settings"], chosen);
    }

    [Fact]
    public void The_icon_keeps_its_badge_and_clamped_progress_and_the_attention_asked_for()
    {
        var tile = new HeadlessPlatform().AppTile!;
        tile.Badge = "3";
        tile.Progress = 2;
        Assert.Equal(("3", 1.0), (tile.Badge, tile.Progress));
        tile.Progress = -1;
        Assert.Equal(0, tile.Progress);
        Assert.Throws<ArgumentException>(() => tile.Progress = double.NaN);
        Assert.Equal(TileProgressState.Normal, tile.ProgressState);
        tile.ProgressState = TileProgressState.Error;
        Assert.Equal(TileProgressState.Error, tile.ProgressState);
        tile.Progress = null;
        Assert.Null(tile.Progress);

        var request = tile.RequestAttention(AttentionRequest.Critical);
        Assert.Equal([AttentionRequest.Critical], tile.AttentionRequests);
        request.Dispose();
        request.Dispose();
        Assert.Empty(tile.AttentionRequests);
    }

    [Fact]
    public void A_status_item_is_pressed_or_opens_its_menu_until_removed()
    {
        var platform = new HeadlessPlatform();
        var pressed = 0;
        var item = (HeadlessStatusItem)platform.CreateStatusItem(_ => pressed++);
        Assert.Same(item, Assert.Single(platform.StatusItems));

        Assert.True(item.Press());
        item.Menu.Insert(0, NativeMenuItemKind.Command);
        Assert.False(item.Press());
        Assert.Equal(1, pressed);

        item.Dispose();
        Assert.True(item.IsDisposed);
        Assert.Empty(platform.StatusItems);
        Assert.Throws<ObjectDisposedException>(() => item.Press());

        var none = new HeadlessPlatform(new HeadlessOptions { SupportsStatusItems = false });
        Assert.False(none.SupportsStatusItems);
        Assert.Throws<NotSupportedException>(() => none.CreateStatusItem(null));
    }

    [Fact]
    public async Task A_response_to_a_notification_reaches_the_app_once_and_takes_it_down()
    {
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform();
        platform.Launch(app);
        var notifications = platform.Notifications!;

        Assert.Equal(NotificationAccess.NotDetermined, await notifications.GetAccessAsync());
        Assert.Equal(NotificationAccess.Granted, await notifications.RequestAccessAsync());
        await notifications.PostAsync(new Notification("n", "Hello") { Actions = [new("reply", "Reply")] });
        Assert.Throws<InvalidOperationException>(() => notifications.Respond("n", "unknown"));
        Assert.Throws<InvalidOperationException>(() => notifications.Respond("other"));
        notifications.Respond("n", "reply");

        Assert.Contains("notification n reply", app.Calls);
        Assert.Empty(notifications.Posted);
        Assert.Throws<InvalidOperationException>(() => notifications.Respond("n"));
    }

    [Fact]
    public async Task A_notifications_reply_reaches_the_app_with_its_text_and_a_dismissal_with_its_id()
    {
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform(new HeadlessOptions { NotificationAccess = NotificationAccess.Granted });
        platform.Launch(app);
        var notifications = platform.Notifications!;
        var asking = new Notification("n", "Lunch?") { Reply = new("answer", "Reply", "Your answer") };

        await notifications.PostAsync(asking);
        notifications.Reply("n", "Yes, at one");
        // A system without a field: the button alone.
        await notifications.PostAsync(asking);
        notifications.Reply("n", null);
        await notifications.PostAsync(new Notification("m", "No field"));
        Assert.Throws<InvalidOperationException>(() => notifications.Reply("m", "What?"));
        notifications.Dismiss("m");
        Assert.Empty(notifications.Posted);
        Assert.Throws<InvalidOperationException>(() => notifications.Dismiss("m"));

        Assert.Equal(["notification n answer \"Yes, at one\"", "notification n answer", "dismissed m"], app.Calls.Where(c => c.StartsWith("notification", StringComparison.Ordinal) || c.StartsWith("dismissed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_notification_no_system_can_show_is_refused_before_it_is_posted()
    {
        var notifications = new HeadlessPlatform(new HeadlessOptions { NotificationAccess = NotificationAccess.Granted }).Notifications!;
        await Assert.ThrowsAsync<ArgumentException>(() => notifications.PostAsync(new Notification("n", "N") { ImagePath = "picture.png" }));
        await Assert.ThrowsAsync<ArgumentException>(() => notifications.PostAsync(new Notification("n", "N") { Actions = [new("a", "A")], Reply = new("a", "Reply") }));
        await Assert.ThrowsAsync<ArgumentException>(() => notifications.PostAsync(new Notification("n", "N") { Actions = [new("", "A")] }));
        Assert.Empty(notifications.Posted);
    }

    [Fact]
    public void Links_of_the_schemes_the_app_declares_reach_it_once_it_launched_in_order_with_files()
    {
        var folder = Directory.CreateTempSubdirectory("cis-open-");
        try
        {
            var emma = System.IO.Path.Combine(folder.FullName, "Emma.epub");
            File.WriteAllText(emma, "");
            var app = new RecordingApplication();
            var platform = new HeadlessPlatform(new HeadlessOptions { UrlSchemes = ["CisTodo", "cis-books"] });
            Assert.Equal(["cistodo", "cis-books"], platform.UrlSchemes);
            Assert.Empty(new HeadlessPlatform().UrlSchemes);

            // Before launch, in the order asked, files and links alike; links as .NET reads them (an empty path is "/").
            platform.OpenUrls(new Uri("cistodo://show/today"));
            platform.OpenFiles(emma);
            platform.OpenUrls(new Uri("cis-books://open?id=7"), new Uri("CISTODO://new?title=Milk"));
            Assert.Empty(app.Calls);
            platform.Launch(app);
            Assert.Equal(["launched", "open links cistodo://show/today", $"open {emma}", "open links cis-books://open/?id=7, cistodo://new/?title=Milk"], app.Calls);
            platform.OpenUrls(new Uri("cistodo://show/all"));
            Assert.Equal("open links cistodo://show/all", app.Calls[^1]);

            // The system sends absolute links of the app's schemes; files go to OpenFiles.
            Assert.Throws<ArgumentException>(() => platform.OpenUrls());
            Assert.Throws<ArgumentException>(() => platform.OpenUrls(new Uri("https://example.org/")));
            Assert.Throws<ArgumentException>(() => platform.OpenUrls(new Uri(emma)));
            Assert.Throws<ArgumentException>(() => platform.OpenUrls(new Uri("show/today", UriKind.Relative)));
            Assert.Equal(5, app.Calls.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_global_shortcut_is_heard_while_held_refused_when_held_elsewhere_and_given_up_as_the_app_exits()
    {
        var quickAdd = new MenuShortcut(Key.Space, KeyModifiers.Control | KeyModifiers.Alt);
        var spotlight = new MenuShortcut(Key.Space, KeyModifiers.Meta);
        var record = new MenuShortcut(Key.R, KeyModifiers.Meta | KeyModifiers.Shift);
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform(new HeadlessOptions { SystemShortcuts = [spotlight] });
        platform.Launch(app);
        var shortcuts = platform.GlobalShortcuts!;
        var heard = new List<string>();

        var held = shortcuts.TryRegister(quickAdd, () => heard.Add("quick add"), out var status);
        Assert.NotNull(held);
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        Assert.Equal(quickAdd, held.Shortcut);
        Assert.Equal([quickAdd], shortcuts.Registered);
        Assert.True(shortcuts.Press(quickAdd));
        Assert.False(shortcuts.Press(record));
        Assert.Equal(["quick add"], heard);

        // Held already: by the app, the system or another app.
        Assert.Null(shortcuts.TryRegister(quickAdd, () => heard.Add("again"), out status));
        Assert.Equal(GlobalShortcutStatus.TakenByThisApp, status);
        Assert.Null(shortcuts.TryRegister(spotlight, () => heard.Add("spotlight"), out status));
        Assert.Equal(GlobalShortcutStatus.TakenBySystem, status);
        shortcuts.HoldInAnotherApp(record);
        Assert.Null(shortcuts.TryRegister(record, () => heard.Add("record"), out status));
        Assert.Equal(GlobalShortcutStatus.TakenByAnotherApp, status);
        shortcuts.ReleaseInAnotherApp(record);
        var recording = shortcuts.TryRegister(record, () => heard.Add("record"), out status);
        Assert.Equal(GlobalShortcutStatus.Registered, status);

        // Given up: no longer heard, and free to register again.
        held.Dispose();
        held.Dispose();
        Assert.False(shortcuts.Press(quickAdd));
        Assert.Equal([record], shortcuts.Registered);
        held = shortcuts.TryRegister(quickAdd, () => heard.Add("quick add again"), out status);
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        Assert.True(shortcuts.Press(quickAdd));
        Assert.Equal(["quick add", "quick add again"], heard);

        // Keys every app uses, and modifiers alone, can't be global shortcuts.
        Assert.Throws<ArgumentException>(() => shortcuts.TryRegister(new MenuShortcut(Key.A, KeyModifiers.None), () => { }, out _));
        Assert.Throws<ArgumentException>(() => shortcuts.TryRegister(new MenuShortcut(Key.Enter, KeyModifiers.Shift), () => { }, out _));
        Assert.Throws<ArgumentException>(() => shortcuts.TryRegister(new MenuShortcut(Key.ShiftLeft, KeyModifiers.Meta), () => { }, out _));
        Assert.Throws<ArgumentException>(() => shortcuts.TryRegister(new MenuShortcut(Key.Fn, KeyModifiers.Control), () => { }, out _));
        Assert.Throws<ArgumentException>(() => shortcuts.TryRegister(new MenuShortcut(Key.Unidentified, KeyModifiers.Control), () => { }, out _));
        Assert.NotNull(shortcuts.TryRegister(new MenuShortcut(Key.F13, KeyModifiers.None), () => { }, out _));
        Assert.NotNull(shortcuts.TryRegister(new MenuShortcut(Key.F5, KeyModifiers.Shift), () => { }, out _));

        // As the app exits it gives every one up.
        Assert.True(platform.Exit());
        Assert.Empty(shortcuts.Registered);
        Assert.False(shortcuts.Press(record));
        recording!.Dispose();
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasGlobalShortcuts = false }).GlobalShortcuts);
    }

    [Fact]
    public void Opening_at_login_turns_on_waits_for_the_user_when_asked_to_and_can_be_refused()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions());
        platform.Launch(new RecordingApplication());
        var login = Assert.IsType<HeadlessLaunchAtLogin>(platform.LaunchAtLogin);
        Assert.Equal(LaunchAtLoginStatus.Off, login.Status);
        Assert.Equal(LaunchAtLoginStatus.On, login.Enable());
        Assert.Equal(LaunchAtLoginStatus.On, login.Enable());
        // The user turns it off in the system's settings, which then reads as waiting for them; allowed again, on.
        login.TurnOffInSettings();
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, login.Status);
        login.OpenSettings();
        Assert.Equal(1, login.SettingsOpened);
        login.Approve();
        Assert.Equal(LaunchAtLoginStatus.On, login.Status);
        Assert.Equal(LaunchAtLoginStatus.Off, login.Disable());
        Assert.Equal(LaunchAtLoginStatus.Off, login.Disable());

        var waiting = new HeadlessPlatform(new HeadlessOptions { LaunchAtLoginNeedsApproval = true });
        waiting.Launch(new RecordingApplication());
        Assert.Equal(LaunchAtLoginStatus.NeedsApproval, waiting.LaunchAtLogin!.Enable());
        Assert.IsType<HeadlessLaunchAtLogin>(waiting.LaunchAtLogin).Approve();
        Assert.Equal(LaunchAtLoginStatus.On, waiting.LaunchAtLogin.Status);

        var refusing = new HeadlessPlatform(new HeadlessOptions { RefusesLaunchAtLogin = true });
        refusing.Launch(new RecordingApplication());
        Assert.Throws<InvalidOperationException>(() => refusing.LaunchAtLogin!.Enable());
        Assert.Equal(LaunchAtLoginStatus.Off, refusing.LaunchAtLogin!.Status);

        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasLaunchAtLogin = false }).LaunchAtLogin);
    }

    [Fact]
    public void A_later_run_reaches_the_app_once_it_launched_in_order_with_what_the_system_opens()
    {
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform(new HeadlessOptions { UrlSchemes = ["cis-todo"] });
        var someone = TestPaths.Rooted("/Users/someone");
        platform.StartSecondInstance(["--open", "Walden.epub"], someone);
        platform.OpenUrls(new Uri("cis-todo://show/today"));
        Assert.Empty(app.Calls);
        platform.Launch(app);
        Assert.Equal(["launched", $"second instance --open Walden.epub in {someone}", "open links cis-todo://show/today"], app.Calls);
        platform.StartSecondInstance([]);
        Assert.Equal($"second instance  in {Environment.CurrentDirectory}", app.Calls[^1]);
        Assert.Throws<ArgumentException>(() => platform.StartSecondInstance([], "relative"));
    }

    [Fact]
    public void Files_the_system_asks_to_open_reach_the_app_once_it_launched_in_order()
    {
        var folder = Directory.CreateTempSubdirectory("cis-open-");
        try
        {
            var emma = System.IO.Path.Combine(folder.FullName, "Emma.epub");
            var persuasion = System.IO.Path.Combine(folder.FullName, "Persuasion.epub");
            File.WriteAllText(emma, "");
            File.WriteAllText(persuasion, "");
            var app = new RecordingApplication();
            var platform = new HeadlessPlatform();

            // Files that launch the app come once it heard it launched.
            platform.OpenFiles(emma, persuasion);
            platform.OpenFiles(folder.FullName);
            Assert.Empty(app.Calls);
            platform.Launch(app);
            Assert.Equal(["launched", $"open {emma}, {persuasion}", $"open {folder.FullName}"], app.Calls);

            platform.OpenFiles(persuasion);
            Assert.Equal($"open {persuasion}", app.Calls[^1]);

            // The system asks for something, and only what exists, by its full path.
            Assert.Throws<ArgumentException>(() => platform.OpenFiles());
            Assert.Throws<ArgumentException>(() => platform.OpenFiles(System.IO.Path.Combine(folder.FullName, "gone.epub")));
            Assert.Throws<ArgumentException>(() => platform.OpenFiles("Emma.epub"));
            Assert.Equal(4, app.Calls.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Secrets_are_kept_by_service_and_account_refused_as_the_user_says_and_held_while_the_user_is_asked()
    {
        var store = new HeadlessSecretStore();
        var platform = new HeadlessPlatform(new HeadlessOptions { Secrets = store });
        var secrets = ((IPlatform)platform).Secrets!;
        Assert.Same(store, secrets);

        Assert.Null(await secrets.GetAsync("Books", "/a"));
        await secrets.SetAsync("Books", "/a", "reader@example.org");
        await secrets.SetAsync("Books", "/b", "other@example.org");
        await secrets.SetAsync("Books", "/a", "member@example.org");
        Assert.Equal("member@example.org", await secrets.GetAsync("Books", "/a"));
        Assert.Equal(2, store.Items.Count);
        Assert.True(await secrets.RemoveAsync("Books", "/b"));
        Assert.False(await secrets.RemoveAsync("Books", "/b"));
        Assert.Throws<ArgumentException>(() => { _ = secrets.GetAsync("", "/a"); });

        // Refused: each call fails, and what is kept stays.
        store.Refuses = true;
        await Assert.ThrowsAsync<SecretStoreException>(() => secrets.GetAsync("Books", "/a"));
        await Assert.ThrowsAsync<SecretStoreException>(() => secrets.RemoveAsync("Books", "/a"));
        Assert.Equal("member@example.org", store.Items[("Books", "/a")]);
        store.Refuses = false;

        // Asking the user: calls wait, then are carried out in order.
        store.Waits = true;
        var set = secrets.SetAsync("Books", "/a", "later@example.org");
        var read = secrets.GetAsync("Books", "/a");
        Assert.Equal(2, store.Waiting);
        Assert.False(set.IsCompleted || read.IsCompleted);
        store.Answer();
        await set;
        Assert.Equal("later@example.org", await read);
        Assert.Equal(0, store.Waiting);

        // Shared by the platforms of several runs, as the keychain outlives the app; or none at all.
        Assert.Same(store, new HeadlessPlatform(new HeadlessOptions { Secrets = store }).Secrets);
        Assert.NotSame(store, new HeadlessPlatform().Secrets);
        Assert.Null(((IPlatform)new HeadlessPlatform(new HeadlessOptions { Secrets = null })).Secrets);
    }

    [Fact]
    public void A_platform_can_be_without_each_of_them()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { HasMenuBar = false, HasAppTile = false, NotificationsAvailable = false });
        Assert.Null(platform.MenuBar);
        Assert.Null(platform.AppTile);
        Assert.Null(platform.Notifications);
    }

    [Fact]
    public void The_menu_bar_is_in_the_windows_or_along_the_screen_not_both()
    {
        foreach (var style in new[] { WindowMenuStyle.Titles, WindowMenuStyle.Button })
        {
            IPlatform inWindows = new HeadlessPlatform(new HeadlessOptions { HasMenuBar = false, MenusInWindows = style });
            Assert.Equal(style, inWindows.MenusInWindows);
            Assert.Null(inWindows.MenuBar);
            Assert.Throws<ArgumentException>(() => new HeadlessPlatform(new HeadlessOptions { MenusInWindows = style }));
        }
        IPlatform onScreen = new HeadlessPlatform();
        Assert.Equal(WindowMenuStyle.None, onScreen.MenusInWindows);
        Assert.NotNull(onScreen.MenuBar);
    }
}
