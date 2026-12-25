using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// What the app shows outside its windows: the menu bar (<see cref="Application.MenuBar"/>), the icon where the system
/// shows the running app (<see cref="Application.Tile"/>), status items and notifications, on the headless platform's
/// in-memory versions of them.
/// </summary>
public class ShellTests
{
    private static HeadlessPlatform Platform(HeadlessOptions? options = null) =>
        new(TestSystemFonts.With(options ?? new HeadlessOptions()));

    /// <summary>Launches <paramref name="app"/>, gives its windows the keyboard, and returns the platform.</summary>
    private static HeadlessPlatform Launch(Application app, HeadlessOptions? options = null)
    {
        var platform = Platform(options);
        platform.Launch(app);
        foreach (var view in platform.Views) view.SetFocus(true);
        platform.RenderFrames();
        return platform;
    }

    private static Application App(Content? content = null) =>
        new(() => Window("Shell", size: new Size(300, 200), content: content ?? (() => Label("Hello"))));

    [Fact]
    public void The_menu_bar_has_the_apps_menus_among_the_platforms_and_its_commands_in_the_application_menu()
    {
        var app = App();
        app.MenuBar = () =>
        {
            ApplicationMenu(() => MenuItem("Settings…", shortcut: KeyGesture.Shortcut(Key.Comma)));
            MenuItem("File", submenu: () =>
            {
                MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N));
                MenuItem("New Window", shortcut: KeyGesture.Shortcut(Key.N, KeyModifiers.Shift));
                MenuSeparator();
                MenuItem("Export", submenu: () => MenuItem("PDF"));
            });
            EditMenu();
            MenuItem("View", submenu: () => MenuItem("Reload", shortcut: new KeyGesture(Key.F5)));
            WindowMenu();
        };
        var platform = Launch(app);
        var bar = platform.MenuBar!;

        Assert.Equal(
            """
            "File"
              "New" Control+N
              "New Window" Shift, Control+N
              ---
              "Export"
                "PDF"
            [Edit menu]
            "View"
              "Reload" None+F5
            [Window menu]

            """, bar.Menus.Describe());
        Assert.Equal("\"Settings…\" Control+Comma\n", bar.ApplicationItems.Describe());
    }

    [Fact]
    public void An_apple_platform_has_the_command_key_for_the_shortcut_modifier()
    {
        var app = App();
        app.MenuBar = () => MenuItem("File", submenu: () => MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N)));
        var platform = Launch(app, new HeadlessOptions { KeyBindings = KeyBindingStyle.Apple });

        Assert.Equal(new MenuShortcut(Key.N, KeyModifiers.Meta), platform.MenuBar!.Find("File", "New")!.Shortcut);
    }

    [Fact]
    public void Its_entries_follow_the_signals_they_read_and_the_blocks_that_show_them()
    {
        var showCompleted = new Signal<bool>(false);
        var canDelete = new Signal<bool>(true);
        var title = new Signal<string>("Untitled");
        var advanced = new Signal<bool>(false);
        var recent = new ReactiveList<string>(["a.txt", "b.txt"]);
        var app = App();
        app.MenuBar = () =>
        {
            MenuItem(title, submenu: () =>
            {
                MenuItem("Show Completed", isChecked: showCompleted);
                MenuItem("Delete", enabled: canDelete);
                MenuItem("Debug", visible: advanced);
                MenuSeparator(visible: advanced);
                For(recent, name => MenuItem(name));
                Show(() => advanced.Value, () => MenuItem("Advanced…"));
                MenuItem("Close");
            });
        };
        var platform = Launch(app);
        var menu = platform.MenuBar!.Menus[0];
        string Describe() => platform.MenuBar!.Menus.Describe();

        Assert.Equal(
            """
            "Untitled"
              "Show Completed"
              "Delete"
              "Debug" (hidden)
              --- (hidden)
              "a.txt"
              "b.txt"
              "Close"

            """, Describe());

        showCompleted.Value = true;
        canDelete.Value = false;
        title.Value = "Notes";
        advanced.Value = true;
        recent.Insert(0, "new.txt");
        recent.RemoveAt(2);
        Assert.Equal(
            """
            "Notes"
              ✓ "Show Completed"
              "Delete" (disabled)
              "Debug"
              ---
              "new.txt"
              "a.txt"
              "Advanced…"
              "Close"

            """, Describe());
        Assert.Same(menu, platform.MenuBar!.Menus[0]);

        recent.Move(1, 0);
        advanced.Value = false;
        Assert.Equal(
            """
            "Notes"
              ✓ "Show Completed"
              "Delete" (disabled)
              "Debug" (hidden)
              --- (hidden)
              "a.txt"
              "new.txt"
              "Close"

            """, Describe());
    }

    [Fact]
    public void An_entrys_icon_second_line_and_tooltip_are_in_the_systems_menu_and_follow_their_values()
    {
        var where = new Signal<string>("Not synced yet");
        var icon = new Signal<VectorIcon?>(Icons.Check);
        var tip = new Signal<string>("Fetches what changed");
        var app = App();
        app.MenuBar = () => MenuItem("File", submenu: () =>
        {
            MenuItem("Sync", icon: icon, subtitle: where, toolTip: tip);
            MenuItem("Close");
        });
        var platform = Launch(app);
        var bar = platform.MenuBar!;
        Assert.Equal(
            """
            "File"
              "Sync" / "Not synced yet" (icon) (tooltip "Fetches what changed")
              "Close"

            """, bar.Menus.Describe());
        // Sixteen points at a Retina screen's scale, by its coverage.
        var drawn = bar.Menus.Find("File", "Sync")!.Icon!;
        Assert.Equal((32, 32), (drawn.Width, drawn.Height));

        where.Value = "Synced at 9:41";
        icon.Value = null;
        tip.Value = "";
        platform.RunPending();
        Assert.Equal("\"Sync\" / \"Synced at 9:41\"", bar.Menus.Find("File", "Sync")!.ToString());
    }

    [Fact]
    public void Choosing_a_command_runs_what_it_does_and_one_that_cant_be_chosen_doesnt()
    {
        var log = new List<string>();
        var canSave = new Signal<bool>(false);
        var app = App();
        app.MenuBar = () => MenuItem("File", submenu: () =>
        {
            MenuItem("New", onClick: () => log.Add("new"));
            MenuItem("Save", enabled: canSave, onClick: () => log.Add("save"));
        });
        var platform = Launch(app);
        var save = platform.MenuBar!.Find("File", "Save")!;

        platform.MenuBar.Find("File", "New")!.Choose();
        Assert.Throws<InvalidOperationException>(save.Choose);
        canSave.Value = true;
        save.Choose();

        Assert.Equal(["new", "save"], log);
    }

    [Fact]
    public void A_shortcut_the_focused_element_leaves_chooses_its_command_and_one_it_takes_stays_with_it()
    {
        var log = new List<string>();
        var app = App(() => TextBox(new Signal<string>(""), autoFocus: true));
        app.MenuBar = () => MenuItem("File", submenu: () =>
        {
            MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N), onClick: () => log.Add("menu new"));
            MenuItem("Hidden", shortcut: KeyGesture.Shortcut(Key.H), visible: false, onClick: () => log.Add("menu hidden"));
        });
        var platform = Launch(app);
        var view = platform.Views[0];

        // The text box has focus, and leaves Control+N: the menu takes it.
        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.N, Key.N, KeyModifiers.Control, false, platform.Time)));
        // A hidden command's shortcut does nothing.
        Assert.False(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.H, Key.H, KeyModifiers.Control, false, platform.Time)));
        Assert.Equal(["menu new"], log);
    }

    [Fact]
    public void A_command_with_a_shortcut_the_window_handles_first_runs_once()
    {
        var log = new List<string>();
        var app = App(() => Button("Go", autoFocus: true, onKeyDown: e =>
        {
            if (e.IsShortcut(Key.N))
            {
                log.Add("window");
                e.Handled = true;
            }
        }));
        app.MenuBar = () => MenuItem("File", submenu: () => MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N), onClick: () => log.Add("menu")));
        var platform = Launch(app);

        Assert.True(platform.Views[0].SendKey(new KeyEvent(KeyEventKind.Down, Key.N, Key.N, KeyModifiers.Control, false, platform.Time)));
        Assert.Equal(["window"], log);
    }

    [Fact]
    public void A_bar_entry_that_isnt_a_menu_is_refused_with_what_to_do()
    {
        var app = App();
        var platform = Launch(app);

        var error = Assert.Throws<InvalidOperationException>(() => app.MenuBar = () => MenuItem("Quit"));
        Assert.Contains("give its MenuItem a submenu", error.Message);
        Assert.Equal(0, platform.MenuBar!.Menus.Count);

        error = Assert.Throws<InvalidOperationException>(() => app.MenuBar = () =>
        {
            ApplicationMenu(() => MenuItem("About"));
            ApplicationMenu(() => MenuItem("Settings"));
        });
        Assert.Contains("one ApplicationMenu", error.Message);
    }

    [Fact]
    public void Setting_another_menu_bar_replaces_the_menus_and_the_last_goes_when_the_app_ends()
    {
        var checkedNow = new Signal<bool>(false);
        var app = App();
        app.MenuBar = () => MenuItem("One", submenu: () => MenuItem("A", isChecked: checkedNow));
        var platform = Launch(app);
        var bar = platform.MenuBar!;
        var a = bar.Find("One", "A")!;

        app.MenuBar = () =>
        {
            ApplicationMenu(() => MenuItem("Settings"));
            MenuItem("Two", submenu: () => MenuItem("B", isChecked: checkedNow));
        };
        Assert.Equal("\"Two\"\n  \"B\"\n", bar.Menus.Describe());
        // The first bar's menu let go of its signal: it changes nothing there any more.
        checkedNow.Value = true;
        Assert.False(a.IsChecked);
        Assert.True(bar.Find("Two", "B")!.IsChecked);

        Assert.True(platform.Exit());
        Assert.Equal(0, bar.Menus.Count);
        Assert.Equal(0, bar.ApplicationItems.Count);
        Assert.Equal(0, checkedNow.ObserverCount);
    }

    [Fact]
    public void Hot_reload_builds_the_menus_again_from_their_blocks()
    {
        var name = "Old";
        var app = App();
        app.MenuBar = () => MenuItem("File", submenu: () => MenuItem(name));
        app.Tile.Menu = () => MenuItem(name + " tile");
        var platform = Launch(app);

        name = "New";
        app.Reload([]);

        Assert.NotNull(platform.MenuBar!.Find("File", "New"));
        Assert.Equal("\"New tile\"\n", platform.AppTile!.Menu.Describe());
    }

    [Fact]
    public void Where_the_platform_shows_no_menu_bar_its_commands_keys_still_work_in_the_apps_windows()
    {
        var log = new List<string>();
        var canDelete = new Signal<bool>(false);
        var app = App(() => Button("Go", autoFocus: true, onKeyDown: e =>
        {
            if (e.IsShortcut(Key.G))
            {
                log.Add("window");
                e.Handled = true;
            }
        }));
        app.MenuBar = () =>
        {
            ApplicationMenu(() => MenuItem("Settings", shortcut: KeyGesture.Shortcut(Key.Comma), onClick: () => log.Add("settings")));
            MenuItem("File", submenu: () =>
            {
                MenuItem("New", shortcut: KeyGesture.Shortcut(Key.N), onClick: () => log.Add("new"));
                MenuItem("Go", shortcut: KeyGesture.Shortcut(Key.G), onClick: () => log.Add("menu go"));
                MenuItem("Delete", shortcut: KeyGesture.Shortcut(Key.D), enabled: canDelete, onClick: () => log.Add("delete"));
                MenuItem("More", submenu: () => MenuItem("Deep", shortcut: new KeyGesture(Key.F6), onClick: () => log.Add("deep")));
            });
            EditMenu();
        };
        var platform = Launch(app, new HeadlessOptions { HasMenuBar = false });
        var view = platform.Views[0];
        bool Press(Key key, KeyModifiers modifiers = KeyModifiers.Control) =>
            view.SendKey(new KeyEvent(KeyEventKind.Down, key, key, modifiers, false, platform.Time));

        Assert.Null(platform.MenuBar);
        Assert.True(Press(Key.N));
        Assert.True(Press(Key.Comma));
        Assert.True(Press(Key.F6, KeyModifiers.None));
        // The focused element has its keys first; a disabled command's do nothing.
        Assert.True(Press(Key.G));
        Assert.False(Press(Key.D));
        canDelete.Value = true;
        Assert.True(Press(Key.D));
        Assert.Equal(["new", "settings", "deep", "window", "delete"], log);
    }

    [Fact]
    public void A_component_takes_its_progress_and_state_off_the_icon_one_after_the_other_as_it_goes()
    {
        var app = App();
        var tile = Launch(app).AppTile!;
        var component = new Owner();
        component.Run(() =>
        {
            app.Tile.Progress = new Computed<double?>(() => 0.5);
            app.Tile.ProgressState = new Computed<TileProgressState>(() => TileProgressState.Paused);
        });
        Assert.Equal(TileProgressState.Paused, tile.ProgressState);

        // What the component made is gone by the time it takes them off: taking one off doesn't read the other.
        component.Dispose();
        app.Tile.Progress = (double?)null;
        app.Tile.ProgressState = TileProgressState.Normal;
        Assert.Null(tile.Progress);
        Assert.Equal(TileProgressState.Normal, tile.ProgressState);
    }

    [Fact]
    public void The_icons_badge_progress_and_menu_follow_their_values_from_launch_and_on()
    {
        var count = new Signal<int>(2);
        var progress = new Signal<double?>(null);
        var failed = new Signal<bool>(false);
        var chosen = 0;
        var app = App();
        app.Tile.Badge = new Computed<string?>(() => count.Value > 0 ? count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
        app.Tile.Progress = progress;
        app.Tile.ProgressState = new Computed<TileProgressState>(() => failed.Value ? TileProgressState.Error : TileProgressState.Normal);
        app.Tile.Menu = () =>
        {
            MenuItem("New Reminder", onClick: () => chosen++);
            Show(() => count.Value > 0, () => MenuItem("Clear"));
        };
        Assert.False(app.Tile.IsAvailable);
        var platform = Launch(app);
        var tile = platform.AppTile!;

        Assert.True(app.Tile.IsAvailable);
        Assert.Equal("2", tile.Badge);
        Assert.Null(tile.Progress);
        Assert.Equal("\"New Reminder\"\n\"Clear\"\n", tile.Menu.Describe());

        count.Value = 0;
        progress.Value = 0.25;
        Assert.Null(tile.Badge);
        Assert.Equal(0.25, tile.Progress);
        Assert.Equal("\"New Reminder\"\n", tile.Menu.Describe());
        progress.Value = 1.5;
        Assert.Equal(1, tile.Progress);
        Assert.Equal(TileProgressState.Normal, tile.ProgressState);
        failed.Value = true;
        Assert.Equal(TileProgressState.Error, tile.ProgressState);
        tile.Menu.Find("New Reminder")!.Choose();
        Assert.Equal(1, chosen);

        // A plain value replaces the signal.
        app.Tile.Badge = "!";
        count.Value = 3;
        Assert.Equal("!", tile.Badge);

        Assert.True(platform.Exit());
        Assert.Equal(0, tile.Menu.Count);
        Assert.Equal(0, progress.ObserverCount);
    }

    [Fact]
    public void Asking_for_attention_lasts_until_what_it_returned_is_disposed()
    {
        var app = App();
        // Before launch, there is no icon to ask with.
        app.Tile.RequestAttention().Dispose();
        var platform = Launch(app);

        var critical = app.Tile.RequestAttention(AttentionRequest.Critical);
        var informational = app.Tile.RequestAttention();
        Assert.Equal([AttentionRequest.Critical, AttentionRequest.Informational], platform.AppTile!.AttentionRequests);
        critical.Dispose();
        critical.Dispose();
        Assert.Equal([AttentionRequest.Informational], platform.AppTile.AttentionRequests);
        informational.Dispose();
        Assert.Empty(platform.AppTile.AttentionRequests);
    }

    [Fact]
    public void A_windows_thumbnail_buttons_show_from_its_opening_and_as_they_change()
    {
        var log = new List<string>();
        var app = new Application(() =>
        {
            var window = Window("Player", content: () => Label("Song"));
            window.ThumbnailButtons = [new(Icons.ChevronLeft, "Previous", () => log.Add("previous")) { IsEnabled = false }, new(Icons.ChevronRight, "Next", () => log.Add("next"))];
            return window;
        });
        var platform = Launch(app);
        var view = (HeadlessView)app.MainWindow!.View!;
        Assert.Equal(["Previous", "Next"], view.ThumbnailButtons.Select(button => button.ToolTip));
        Assert.Equal((32, 32), (view.ThumbnailButtons[0].Icon.Width, view.ThumbnailButtons[0].Icon.Height));
        Assert.False(view.PressThumbnailButton("Previous"));
        Assert.True(view.PressThumbnailButton("Next"));
        Assert.Equal(["next"], log);
        app.MainWindow.ThumbnailButtons = [];
        Assert.Empty(view.ThumbnailButtons);
        var many = Enumerable.Repeat(new ThumbnailButton(Icons.Check, "A", () => { }), 8).ToArray();
        Assert.Throws<ArgumentException>(() => app.MainWindow.ThumbnailButtons = many);
        Assert.True(platform.Exit());
    }

    [Fact]
    public void A_status_item_shows_from_launch_and_follows_its_values()
    {
        var unread = new Signal<int>(0);
        var pressed = 0;
        var app = App();
        var item = app.ShowStatusItem(new StatusItem
        {
            Text = new Computed<string>(() => unread.Value > 0 ? $"{unread.Value}" : ""),
            Icon = Icons.Check,
            ToolTip = "Reminders",
            Pressed = () => pressed++,
        });
        Assert.False(item.IsShown);
        var platform = Launch(app);
        var shown = Assert.Single(platform.StatusItems);

        Assert.True(item.IsShown);
        Assert.Equal("", shown.Text);
        Assert.Equal("Reminders", shown.ToolTip);
        unread.Value = 4;
        Assert.Equal("4", shown.Text);
        Assert.True(shown.Press());
        Assert.Equal(1, pressed);

        item.Remove();
        Assert.True(shown.IsDisposed);
        Assert.Empty(platform.StatusItems);
        Assert.False(item.IsShown);
        Assert.Empty(app.StatusItems);
        Assert.Equal(0, unread.ObserverCount);
    }

    [Fact]
    public void A_status_item_draws_its_icon_as_a_template_of_the_menu_bars_size()
    {
        var app = App();
        app.ShowStatusItem(new StatusItem { Icon = Icons.Check });
        var platform = Launch(app);
        var shown = Assert.Single(platform.StatusItems);

        var icon = shown.Icon!;
        Assert.Equal(2, shown.IconScale);
        Assert.Equal((32, 32), (icon.Width, icon.Height));
        var pixels = icon.Pixels;
        var covered = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Black, its coverage in its alpha alone.
            Assert.Equal(0, pixels[i] | pixels[i + 1] | pixels[i + 2]);
            if (pixels[i + 3] > 128) covered++;
        }
        // The check's stroke covers some of it, not all.
        Assert.InRange(covered, 20, 400);
    }

    [Fact]
    public void A_status_item_with_a_menu_opens_it_rather_than_telling_the_app()
    {
        var pressed = 0;
        var log = new List<string>();
        var app = App();
        app.ShowStatusItem(new StatusItem
        {
            Text = "Timer",
            Menu = () =>
            {
                MenuItem("Start", onClick: () => log.Add("start"));
                MenuItem("Stop", onClick: () => log.Add("stop"));
            },
            Pressed = () => pressed++,
        });
        var platform = Launch(app);
        var shown = Assert.Single(platform.StatusItems);

        Assert.False(shown.Press());
        shown.Menu.Find("Stop")!.Choose();
        Assert.Equal(0, pressed);
        Assert.Equal(["stop"], log);
    }

    [Fact]
    public void Status_items_come_down_with_the_app_and_show_nowhere_without_a_bar()
    {
        var app = App();
        var item = app.ShowStatusItem(new StatusItem { Text = "A" });
        var platform = Launch(app);
        var shown = Assert.Single(platform.StatusItems);
        Assert.True(platform.Exit());
        Assert.True(shown.IsDisposed);

        var other = App();
        var hidden = other.ShowStatusItem(new StatusItem { Text = "B" });
        Launch(other, new HeadlessOptions { SupportsStatusItems = false });
        Assert.False(hidden.IsShown);
        Assert.Throws<InvalidOperationException>(() => other.ShowStatusItem(hidden));
        _ = item;
    }

    [Fact]
    public void Files_the_system_asks_to_open_are_raised_once_the_app_started()
    {
        var folder = Directory.CreateTempSubdirectory("cis-open-");
        try
        {
            var book = System.IO.Path.Combine(folder.FullName, "Emma.epub");
            File.WriteAllText(book, "");
            var opened = new List<string?>();
            var app = App();
            app.FilesOpened += files => opened.AddRange(files.Select(f => f.Path));
            var platform = Platform();
            platform.OpenFiles(book);
            platform.Launch(app);
            Assert.Equal([book], opened);

            platform.OpenFiles(folder.FullName, book);
            Assert.Equal([book, folder.FullName, book], opened);

            // An empty request is none.
            ((IApplication)app).OnOpenFiles([]);
            Assert.Equal(3, opened.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Notifications_are_posted_with_the_users_permission_and_their_responses_reach_the_app()
    {
        var responses = new List<NotificationResponse>();
        var app = App();
        app.NotificationResponded += responses.Add;
        var platform = Launch(app, new HeadlessOptions { NotificationAccess = NotificationAccess.NotDetermined });
        var center = platform.Notifications!;

        Assert.True(app.Notifications.IsAvailable);
        Assert.Equal(NotificationAccess.NotDetermined, await app.Notifications.GetAccessAsync());
        // Not allowed yet: nothing shows.
        await app.Notifications.PostAsync(new Notification("early", "Too soon"));
        Assert.Empty(center.Posted);

        Assert.Equal(NotificationAccess.Granted, await app.Notifications.RequestAccessAsync());
        Assert.Equal(NotificationAccess.Granted, await app.Notifications.RequestAccessAsync());
        Assert.Equal(1, center.AccessRequests);

        await app.Notifications.PostAsync(new Notification("r1", "Buy milk") { Body = "Due today", Actions = [new("done", "Done"), new("later", "Later")] });
        await app.Notifications.PostAsync(new Notification("r2", "Call Sam"));
        await app.Notifications.PostAsync(new Notification("r1", "Buy oat milk") { Actions = [new("done", "Done")] });
        Assert.Equal(["Buy oat milk", "Call Sam"], center.Posted.Select(n => n.Title));

        center.Respond("r1", "done");
        center.Respond("r2");
        Assert.Equal([new NotificationResponse("r1", "done"), new NotificationResponse("r2", null)], responses);
        Assert.Throws<InvalidOperationException>(() => center.Respond("r2"));

        await app.Notifications.PostAsync(new Notification("r3", "Later"));
        app.Notifications.Remove("r3");
        Assert.Empty(center.Posted);
    }

    [Fact]
    public async Task What_the_user_answers_in_a_notification_and_which_they_dismiss_reach_the_app()
    {
        var responses = new List<NotificationResponse>();
        var dismissed = new List<string>();
        var app = App();
        app.NotificationResponded += responses.Add;
        app.NotificationDismissed += dismissed.Add;
        var platform = Launch(app, new HeadlessOptions { NotificationAccess = NotificationAccess.Granted });

        await app.Notifications.PostAsync(new Notification("lunch", "Lunch?") { Reply = new("answer", "Reply"), Urgency = NotificationUrgency.High });
        await app.Notifications.PostAsync(new Notification("later", "Stand up") { Urgency = NotificationUrgency.Low });
        platform.Notifications!.Reply("lunch", "At one");
        platform.Notifications.Dismiss("later");
        Assert.Equal([new NotificationResponse("lunch", "answer", "At one")], responses);
        Assert.Equal(["later"], dismissed);
        await Assert.ThrowsAsync<ArgumentException>(() => app.Notifications.PostAsync(new Notification("x", "X") { ImagePath = "relative.png" }));
    }

    [Fact]
    public async Task Where_the_app_cant_post_notifications_they_read_as_denied_and_show_nothing()
    {
        var app = App();
        Assert.False(app.Notifications.IsAvailable);
        Launch(app, new HeadlessOptions { NotificationsAvailable = false });

        Assert.False(app.Notifications.IsAvailable);
        Assert.Equal(NotificationAccess.Denied, await app.Notifications.RequestAccessAsync());
        await app.Notifications.PostAsync(new Notification("x", "Nothing"));
        app.Notifications.Remove("x");
    }

    [Fact]
    public async Task A_user_who_says_no_leaves_the_app_denied()
    {
        var app = App();
        var platform = Launch(app, new HeadlessOptions { GrantsNotificationAccess = false });

        Assert.Equal(NotificationAccess.Denied, await app.Notifications.RequestAccessAsync());
        await app.Notifications.PostAsync(new Notification("x", "Nothing"));
        Assert.Empty(platform.Notifications!.Posted);
    }
}
