using System.Text;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    private const ushort KeyCodeN = 0x2D;
    private const ushort KeyCodeComma = 0x2B;
    private const ushort KeyCodeDelete = 0x33;

    /// <summary>
    /// What the app shows outside its windows, read back from AppKit: its menus among the platform's in the main menu,
    /// chosen by AppKit's own dispatch (an item's action, a key equivalent, a key sent to the window) and validated as
    /// the app has them; its commands in the application menu; the Dock's badge, progress and menu; a status item; and
    /// notifications, which an app run outside a bundle has none of.
    /// </summary>
    private void Shell(MacView view)
    {
        var platform = _platform!;
        var name = MacPlatform.ApplicationName();
        var bar = platform.MenuBar!;
        var main = Msg.Send(App, Sel.Get("mainMenu"));

        Step("menu bar: the platform's own");
        Check(Titles(main) == $"{name}|Edit|Window", $"the main menu has the application menu, Edit and Window: {Titles(main)}");
        var applicationMenu = Submenu(main, 0);
        Check(Titles(applicationMenu) == $"About {name}|-|Services|-|Hide {name}|Hide Others|Show All|-|Quit {name}",
            $"the application menu: {Titles(applicationMenu)}");
        Check(Msg.Send(App, Sel.Get("servicesMenu")) == Submenu(applicationMenu, 2), "its Services item has the system's services menu");
        // AppKit adds Close All (Close Window's alternate, with Option) and lists the windows after Bring All to Front.
        Check(Titles(Submenu(main, 2)).StartsWith("Minimize|Zoom|-|Close Window|", StringComparison.Ordinal) &&
            Titles(Submenu(main, 2)).Contains("|-|Bring All to Front", StringComparison.Ordinal), $"the Window menu: {Titles(Submenu(main, 2))}");
        Check(Msg.Send(App, Sel.Get("windowsMenu")) == Submenu(main, 2), "AppKit lists the windows in the Window menu");

        Step("menu bar: the app's menus");
        var chosen = new List<string>();
        var file = bar.Menus.Insert(0, NativeMenuItemKind.Submenu);
        file.Text = "File";
        var fileMenu = file.Submenu!;
        var newItem = fileMenu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("new"));
        newItem.Text = "New";
        newItem.Shortcut = new MenuShortcut(Key.N, KeyModifiers.Meta);
        fileMenu.Insert(1, NativeMenuItemKind.Separator);
        var close = fileMenu.Insert(2, NativeMenuItemKind.Command, () => chosen.Add("close"));
        close.Text = "Close";
        close.IsEnabled = false;
        var secret = fileMenu.Insert(3, NativeMenuItemKind.Command, () => chosen.Add("secret"));
        secret.Text = "Secret";
        secret.IsVisible = false;
        var completed = fileMenu.Insert(4, NativeMenuItemKind.Command, () => chosen.Add("completed"));
        completed.Text = "Show Completed";
        completed.IsChecked = true;
        var trash = fileMenu.Insert(5, NativeMenuItemKind.Command, () => chosen.Add("trash"));
        trash.Text = "Move to Trash";
        trash.Shortcut = new MenuShortcut(Key.Backspace, KeyModifiers.Meta | KeyModifiers.Shift);
        Check(Titles(main) == $"{name}|File|Edit|Window", $"Edit goes after the app's first menu, Window after its last: {Titles(main)}");
        var nsFile = Submenu(main, 1);
        Check(Titles(nsFile) == "New|-|Close|Secret|Show Completed|Move to Trash", $"the File menu: {Titles(nsFile)}");
        Check(NSString.ToManaged(Msg.Send(nsFile, Sel.Get("title"))) == "File", "the menu bar shows the menu by its submenu's title");
        var nsNew = Item(nsFile, 0);
        Check(NSString.ToManaged(Msg.Send(nsNew, Sel.Get("keyEquivalent"))) == "n" && Msg.Send(nsNew, Sel.Get("keyEquivalentModifierMask")) == NS.ModifierCommand,
            "New has Command+N");
        var nsTrash = Item(nsFile, 5);
        Check(NSString.ToManaged(Msg.Send(nsTrash, Sel.Get("keyEquivalent"))) == "\u007F" &&
            Msg.Send(nsTrash, Sel.Get("keyEquivalentModifierMask")) == (NS.ModifierCommand | NS.ModifierShift), "Move to Trash has Shift+Command+Delete, as the character the key types");
        Check(!Msg.SendBool(nsFile, Sel.Get("autoenablesItems")), "the app's menu doesn't enable its items itself");
        Check(!Msg.SendBool(Item(nsFile, 2), Sel.Get("isEnabled")), "Close is disabled");
        Check(Msg.SendBool(Item(nsFile, 3), Sel.Get("isHidden")), "Secret is hidden");
        Check(Msg.Send(Item(nsFile, 4), Sel.Get("state")) == 1, "Show Completed is checked");
        Check(!Msg.SendBool(AppDelegate, Sel.Get("validateMenuItem:"), Item(nsFile, 2)) && Msg.SendBool(AppDelegate, Sel.Get("validateMenuItem:"), nsNew),
            "the delegate validates the app's commands as the app has them");

        Step("menu bar: choosing");
        using (AutoreleasePool.Push())
        {
            Msg.SendVoid(nsFile, Sel.Get("performActionForItemAtIndex:"), (nint)0);
            Msg.SendVoid(nsFile, Sel.Get("performActionForItemAtIndex:"), (nint)2);
            Check(chosen is ["new"], $"choosing New runs it, and choosing the disabled Close does nothing: {string.Join(", ", chosen)}");
            chosen.Clear();
            var used = Msg.SendBool(main, Sel.Get("performKeyEquivalent:"), KeyEvent(KeyDown, KeyCodeN, NS.ModifierCommand | NS.DeviceLeftCommand, "n"));
            Check(used && chosen is ["new"], $"the main menu takes Command+N for New: used {used}, {string.Join(", ", chosen)}");
            chosen.Clear();
            used = Msg.SendBool(main, Sel.Get("performKeyEquivalent:"),
                SyntheticEvents.Key(KeyDown, KeyCodeDelete, NS.ModifierCommand | NS.ModifierShift, "\u007F", "\u007F", WindowNumber));
            Check(used && chosen is ["trash"], $"and Shift+Command+Delete for Move to Trash: used {used}, {string.Join(", ", chosen)}");
        }
        chosen.Clear();
        _keys.Clear();
        view.TakeFocus();
        Check(view.SendKey(KeyEventKind.Down, Key.N, KeyModifiers.Meta) && chosen.Count == 0 && _keys.Count(k => k.Kind == KeyEventKind.Down) == 1,
            $"a key the handler uses stays with it: chosen {string.Join(", ", chosen)}");
        _useKeys = false;
        Check(view.SendKey(KeyEventKind.Down, Key.N, KeyModifiers.Meta) && chosen is ["new"], $"one it leaves chooses New: {string.Join(", ", chosen)}");
        chosen.Clear();
        Check(view.SendKey(KeyEventKind.Down, Key.Backspace, KeyModifiers.Meta | KeyModifiers.Shift) && chosen is ["trash"],
            $"and Shift+Command+Delete, sent to the window, Move to Trash: {string.Join(", ", chosen)}");
        chosen.Clear();
        newItem.IsEnabled = false;
        Check(!view.SendKey(KeyEventKind.Down, Key.N, KeyModifiers.Meta) && chosen.Count == 0, "a disabled command's shortcut does nothing");
        newItem.IsEnabled = true;
        _useKeys = true;
        view.ReleaseFocus();
        // The steps after count the keys and focus changes they cause.
        _keys.Clear();
        _focusChanges.Clear();

        Step("menu bar: changes");
        newItem.Text = "New Reminder";
        completed.IsChecked = false;
        newItem.Shortcut = new MenuShortcut(Key.N, KeyModifiers.Meta | KeyModifiers.Shift);
        Check(Titles(nsFile).StartsWith("New Reminder|", StringComparison.Ordinal) && Msg.Send(Item(nsFile, 4), Sel.Get("state")) == 0,
            $"the item's title and check follow: {Titles(nsFile)}");
        Check(NSString.ToManaged(Msg.Send(nsNew, Sel.Get("keyEquivalent"))) == "N" &&
            Msg.Send(nsNew, Sel.Get("keyEquivalentModifierMask")) == (NS.ModifierCommand | NS.ModifierShift),
            $"and its shortcut, the capital it types with Shift: {NSString.ToManaged(Msg.Send(nsNew, Sel.Get("keyEquivalent")))}");
        using (AutoreleasePool.Push())
        {
            // A letter with Shift: the event's characters, ignoring every modifier but Shift, are the capital, and the
            // item's key is the capital too; a small letter with Shift in the mask would answer Command+N instead.
            chosen.Clear();
            var used = Msg.SendBool(main, Sel.Get("performKeyEquivalent:"),
                KeyEvent(KeyDown, KeyCodeN, NS.ModifierCommand | NS.ModifierShift | NS.DeviceLeftCommand | NS.DeviceLeftShift, "N"));
            Check(used && chosen is ["new"], $"the main menu takes Shift+Command+N for it: used {used}, {string.Join(", ", chosen)}");
            chosen.Clear();
            used = Msg.SendBool(main, Sel.Get("performKeyEquivalent:"), KeyEvent(KeyDown, KeyCodeN, NS.ModifierCommand | NS.DeviceLeftCommand, "n"));
            Check(!chosen.Contains("new"), $"and no longer Command+N: used {used}, {string.Join(", ", chosen)}");
            chosen.Clear();
        }
        file.Text = "Reminders";
        Check(Titles(main) == $"{name}|Reminders|Edit|Window", $"the menu's title follows: {Titles(main)}");

        var viewMenu = bar.Menus.Insert(1, NativeMenuItemKind.Submenu);
        viewMenu.Text = "View";
        Check(Titles(main) == $"{name}|Reminders|Edit|View|Window", $"a menu added after: {Titles(main)}");
        bar.Menus.Insert(1, NativeMenuItemKind.WindowMenu);
        Check(Titles(main) == $"{name}|Reminders|Edit|Window|View", $"the app places Window: {Titles(main)}");
        bar.Menus.Insert(0, NativeMenuItemKind.EditMenu);
        Check(Titles(main) == $"{name}|Edit|Reminders|Window|View", $"and Edit: {Titles(main)}");
        bar.Menus.RemoveAt(0);
        bar.Menus.RemoveAt(1);
        Check(Titles(main) == $"{name}|Reminders|Edit|View|Window", $"and leaves them to the platform again: {Titles(main)}");
        bar.Menus.Move(1, 0);
        Check(Titles(main) == $"{name}|View|Edit|Reminders|Window", $"a menu moved: {Titles(main)}");

        // A command whose action takes its own menu down: the item goes after AppKit is done with it.
        var gone = viewMenu.Submenu!.Insert(0, NativeMenuItemKind.Command, () => bar.Menus.RemoveAt(0));
        gone.Text = "Remove This Menu";
        using (AutoreleasePool.Push()) Msg.SendVoid(Submenu(main, 1), Sel.Get("performActionForItemAtIndex:"), (nint)0);
        Check(Titles(main) == $"{name}|Reminders|Edit|Window", $"a command took its own menu down: {Titles(main)}");

        Step("menu bar: the application menu");
        var settings = bar.ApplicationItems.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("settings"));
        settings.Text = "Settings…";
        settings.Shortcut = new MenuShortcut(Key.Comma, KeyModifiers.Meta);
        Check(Titles(applicationMenu) == $"About {name}|-|Settings…|-|Services|-|Hide {name}|Hide Others|Show All|-|Quit {name}",
            $"the app's commands go after About, with a separator of their own: {Titles(applicationMenu)}");
        using (AutoreleasePool.Push())
        {
            Check(Msg.SendBool(main, Sel.Get("performKeyEquivalent:"), KeyEvent(KeyDown, KeyCodeComma, NS.ModifierCommand | NS.DeviceLeftCommand, ",")) && chosen is ["settings"],
                $"Command+Comma chooses Settings: {string.Join(", ", chosen)}");
        }
        chosen.Clear();
        bar.ApplicationItems.RemoveAt(0);
        bar.Menus.RemoveAt(0);
        Check(Titles(applicationMenu) == $"About {name}|-|Services|-|Hide {name}|Hide Others|Show All|-|Quit {name}" && Titles(main) == $"{name}|Edit|Window",
            $"with the app's commands and menus gone, the platform's are as they were: {Titles(applicationMenu)}; {Titles(main)}");

        Step("dock");
        var tile = platform.AppTile!;
        var dockTile = Msg.Send(App, Sel.Get("dockTile"));
        tile.Badge = "7";
        Check(NSString.ToManaged(Msg.Send(dockTile, Sel.Get("badgeLabel"))) == "7", "the Dock shows the badge");
        tile.Badge = null;
        Check(Msg.Send(dockTile, Sel.Get("badgeLabel")) == 0, "and none");
        tile.Progress = 0.4;
        var progressView = Msg.Send(dockTile, Sel.Get("contentView"));
        Check(progressView != 0 && Msg.SendBool(progressView, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSImageView")) &&
            Msg.Send(progressView, Sel.Get("image")) != 0, "progress shows as a picture of the icon with its bar");
        tile.Progress = 0.9;
        Check(Msg.Send(dockTile, Sel.Get("contentView")) == progressView, "more progress draws it again in the same view");
        // Kept while it is compared, so a new picture can't come at its address.
        var drawn = ObjCRuntime.objc_retain(Msg.Send(progressView, Sel.Get("image")));
        tile.Progress = 0.900001;
        Check(Msg.Send(progressView, Sel.Get("image")) == drawn, "progress finer than a pixel of the bar draws nothing new");
        tile.Progress = 0.95;
        Check(Msg.Send(progressView, Sel.Get("image")) != drawn, "progress a pixel or more draws the bar again");
        ObjCRuntime.objc_release(drawn);
        foreach (var state in (TileProgressState[])[TileProgressState.Paused, TileProgressState.Error, TileProgressState.Indeterminate])
        {
            drawn = ObjCRuntime.objc_retain(Msg.Send(progressView, Sel.Get("image")));
            tile.ProgressState = state;
            Check(Msg.Send(progressView, Sel.Get("image")) != drawn, $"{state} draws the bar its own way");
            ObjCRuntime.objc_release(drawn);
        }
        tile.Progress = null;
        Check(Msg.Send(dockTile, Sel.Get("contentView")) == progressView, "a task without an end shows without an amount");
        tile.ProgressState = TileProgressState.Error;
        Check(Msg.Send(dockTile, Sel.Get("contentView")) == 0, "no progress puts the icon back");
        tile.ProgressState = TileProgressState.Normal;
        Check(Msg.Send(AppDelegate, Sel.Get("applicationDockMenu:"), App) == 0, "without commands, the Dock has no menu of the app's");
        var dockCommand = tile.Menu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("dock"));
        dockCommand.Text = "New Reminder";
        var dockMenu = Msg.Send(AppDelegate, Sel.Get("applicationDockMenu:"), App);
        Check(dockMenu != 0 && Titles(dockMenu) == "New Reminder", $"with one, the Dock's menu has it: {(dockMenu == 0 ? "none" : Titles(dockMenu))}");
        if (dockMenu != 0)
        {
            using (AutoreleasePool.Push()) Msg.SendVoid(dockMenu, Sel.Get("performActionForItemAtIndex:"), (nint)0);
            Check(chosen is ["dock"], $"and choosing it runs it: {string.Join(", ", chosen)}");
        }
        chosen.Clear();
        tile.Menu.RemoveAt(0);
        // Asking for attention while active asks nothing; either way it ends when disposed.
        tile.RequestAttention(AttentionRequest.Informational).Dispose();

        Step("status item");
        var pressed = 0;
        var presses = new List<StatusItemPress>();
        var status = platform.CreateStatusItem(press =>
        {
            pressed++;
            presses.Add(press);
        });
        var button = ((MacStatusItem)status).Button;
        status.Text = "Cis";
        status.ToolTip = "Cis window tests";
        status.IconScale = 2;
        status.Icon = Checkmark();
        Check(NSString.ToManaged(Msg.Send(button, Sel.Get("title"))) == "Cis", "the status item shows its text");
        Check(NSString.ToManaged(Msg.Send(button, Sel.Get("toolTip"))) == "Cis window tests", "and its tool tip");
        var image = Msg.Send(button, Sel.Get("image"));
        Check(image != 0 && Msg.SendBool(image, Sel.Get("isTemplate")) && Msg.SendSize(image, Sel.Get("size")) is { Width: 16, Height: 16 },
            "and its icon, a template image of 16 points");
        Check(Msg.Send(button, Sel.Get("imagePosition")) == 2, "beside the text");
        status.Text = "";
        Check(Msg.Send(button, Sel.Get("imagePosition")) == 1, "the icon alone without text");
        using (AutoreleasePool.Push()) Msg.SendVoid(button, Sel.Get("performClick:"), 0);
        Check(pressed == 1, $"a press without a menu tells the app: {pressed}");
        var over = ((MacStatusItem)status).View;
        var area = Msg.SendRect(over, Sel.Get("frame"));
        var middle = new CGPoint(area.X + area.Width / 2, area.Y + area.Height / 2);
        // The mouse as AppKit gives it to the view over the button: events at a point of the item's window.
        void Mouse(string selector, nint type, nint clicks = 1, nint flags = 0, double away = 0)
        {
            using var pool = AutoreleasePool.Push();
            var window = Msg.Send(button, Sel.Get("window"));
            var frame = Msg.SendRect(button, Sel.Get("convertRect:toView:"), Msg.SendRect(button, Sel.Get("bounds")), 0);
            var at = new CGPoint(frame.X + frame.Width / 2 + away, frame.Y + frame.Height / 2);
            Msg.SendVoid(over, Sel.Get(selector), SyntheticEvents.Mouse(type, at, flags, Msg.Send(window, Sel.Get("windowNumber")), clicks, 1));
        }
        bool TakesMouse() => Msg.Send(over, Sel.Get("hitTest:"), middle) == over;
        Check(TakesMouse(), "without a menu the item's own view takes the mouse");
        presses.Clear();
        Mouse("mouseDown:", NS.EventTypeLeftMouseDown);
        Check(presses.Count == 0, "going down isn't a press yet");
        Mouse("mouseUp:", NS.EventTypeLeftMouseUp);
        Mouse("mouseDown:", NS.EventTypeLeftMouseDown, clicks: 2);
        Mouse("mouseUp:", NS.EventTypeLeftMouseUp, clicks: 2);
        Mouse("rightMouseDown:", NS.EventTypeRightMouseDown);
        Mouse("rightMouseUp:", NS.EventTypeRightMouseUp);
        Mouse("mouseDown:", NS.EventTypeLeftMouseDown, flags: NS.ModifierControl);
        Mouse("mouseUp:", NS.EventTypeLeftMouseUp);
        // Let go beside it: no press.
        Mouse("mouseDown:", NS.EventTypeLeftMouseDown);
        Mouse("mouseUp:", NS.EventTypeLeftMouseUp, away: 500);
        StatusItemPress[] told = [new(PointerButtons.Primary), new(PointerButtons.Primary, 2), new(PointerButtons.Secondary), new(PointerButtons.Secondary)];
        Check(presses.SequenceEqual(told), $"each click tells the app its button, the second of a double click so: {string.Join(", ", presses)}");
        Check(status.TakesDrops, "and takes drops");
        pressed = 1;
        var statusCommand = status.Menu.Insert(0, NativeMenuItemKind.Command, () => chosen.Add("status"));
        statusCommand.Text = "Start Timer";
        var nsStatus = ((MacStatusItem)status).Handle;
        var statusMenu = Msg.Send(nsStatus, Sel.Get("menu"));
        Check(statusMenu != 0 && Titles(statusMenu) == "Start Timer", "with a command, the item opens its menu");
        Msg.SendVoid(AppDelegate, Sel.Get("cisStatusItemPressed:"), button);
        Check(pressed == 1, "and doesn't tell the app of a press");
        Check(!TakesMouse(), "whose button has the mouse then, to open it");
        status.MenuOpensOn = StatusItemMenuPress.Secondary;
        Check(TakesMouse() && Msg.Send(nsStatus, Sel.Get("menu")) == 0, "a menu only the secondary button opens leaves the item the mouse");
        Mouse("mouseDown:", NS.EventTypeLeftMouseDown);
        Mouse("mouseUp:", NS.EventTypeLeftMouseUp);
        Check(pressed == 2 && presses[^1] == new StatusItemPress(PointerButtons.Primary), "and the primary button tells the app");
        status.MenuOpensOn = StatusItemMenuPress.Any;
        pressed = 1;
        status.Menu.RemoveAt(0);
        Check(Msg.Send(nsStatus, Sel.Get("menu")) == 0, "without one, it has no menu again");
        status.Dispose();
        status.Dispose();
        Check(((MacStatusItem)status).Button == 0, "removed, it lets go of its button");

        Step("notifications");
        // The notification center raises an exception for a process outside an app bundle: such an app has none.
        Check(platform.Notifications is null, "outside an app bundle, the app has no notifications");
        Check(platform.LaunchAtLogin is null, "outside an app bundle, the app can't ask to be opened at login");
        // Read only, and asked twice: the answer is read once, and the code running here is no app bundle's.
        Check(platform.Updates is null && platform.Updates is null, "outside an app bundle, the app can't update itself");

        Permissions(platform);

        // Left for the end of the run to take down, which a later run checks (LaterRuns.CheckShellTakenDown).
        var left = bar.Menus.Insert(0, NativeMenuItemKind.Submenu);
        left.Text = "Left";
        left.Submenu!.Insert(0, NativeMenuItemKind.Command).Text = "Left Command";
        bar.ApplicationItems.Insert(0, NativeMenuItemKind.Command).Text = "Left Setting";
        tile.Badge = "9";
        tile.Progress = 0.5;
        tile.Menu.Insert(0, NativeMenuItemKind.Command).Text = "Left in the Dock";
        LeftStatusItem = (MacStatusItem)platform.CreateStatusItem(null);
        LeftStatusItem.Text = "Left";
    }

    /// <summary>The item left in the menu bar, once the system put it there: its bounds are in the strip along the top of its screen.</summary>
    private async Task StatusItemBounds()
    {
        Step("status item: bounds");
        var screens = _platform!.Screens;
        Rect? bounds = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            bounds = LeftStatusItem!.Bounds;
            if (bounds is { } at && screens.Any(screen => at.Y >= screen.Bounds.Y && at.Bottom <= screen.WorkArea.Y + 1 && at.X >= screen.Bounds.X && at.Right <= screen.Bounds.Right)) return;
            await Task.Delay(50);
        }
        if (bounds is null) NotChecked("where a status item is: the menu bar has no room for it, or an app that tidies the bar hides it");
        else Check(false, $"the status item says where it is in the menu bar: {bounds}, screens {string.Join(", ", screens.Select(s => (s.Bounds, s.WorkArea)))}");
    }

    private void Permissions(IPlatform platform)
    {
        Step("permissions");
        if (platform.Permissions is not { } permissions || platform.UserAuthentication is not { } authentication)
        {
            Check(false, "macOS has permissions and user authentication");
            return;
        }
        // Read only: a request would show the system's prompt and add this process to the user's privacy settings.
        foreach (var kind in Enum.GetValues<PermissionKind>())
            Check(Enum.IsDefined(permissions.Status(kind)), $"the {kind} permission reads as {permissions.Status(kind)}");
        var refused = false;
        try
        {
            _ = permissions.RequestAsync(PermissionKind.Camera);
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        Check(refused, "outside a bundle that says why, asking for the camera is refused before the system is asked (which would end the app)");
        Check(Enum.IsDefined(authentication.Biometry), $"the device's biometry reads as {authentication.Biometry}");
        var noReason = false;
        try
        {
            _ = authentication.AuthenticateAsync("");
        }
        catch (ArgumentException)
        {
            noReason = true;
        }
        Check(noReason, "asking the user to authenticate without a reason is refused (LAContext would raise an exception)");
    }

    /// <summary>The status item the script leaves for the end of its run to take down.</summary>
    internal static MacStatusItem? LeftStatusItem { get; private set; }

    /// <summary>A check mark drawn black on clear, 32 pixels square: a status item's icon at 2×.</summary>
    private static Bitmap Checkmark()
    {
        var pixels = new byte[32 * 32 * 4];
        for (var i = 0; i < 32; i++)
        {
            var y = i < 12 ? 16 + i : 28 - ((i - 12) * 26 / 20);
            for (var dy = -1; dy <= 1; dy++)
            {
                var offset = ((Math.Clamp(y + dy, 0, 31) * 32) + i) * 4;
                pixels[offset + 3] = 255;
            }
        }
        return new Bitmap(32, 32, pixels);
    }

    /// <summary>The titles of <paramref name="menu"/>'s items, separators as "-", joined by "|".</summary>
    internal static string Titles(nint menu)
    {
        var titles = new StringBuilder();
        var count = Msg.Send(menu, Sel.Get("numberOfItems"));
        for (nint i = 0; i < count; i++)
        {
            if (i > 0) titles.Append('|');
            var item = Item(menu, i);
            titles.Append(Msg.SendBool(item, Sel.Get("isSeparatorItem")) ? "-" : NSString.ToManaged(Msg.Send(item, Sel.Get("title"))));
        }
        return titles.ToString();
    }

    internal static nint Item(nint menu, nint index) => Msg.Send(menu, Sel.Get("itemAtIndex:"), index);

    internal static nint Submenu(nint menu, nint index) => Msg.Send(Item(menu, index), Sel.Get("submenu"));

    /// <summary>The application delegate, which the app's commands and status items target.</summary>
    private static nint AppDelegate => Msg.Send(App, Sel.Get("delegate"));
}
