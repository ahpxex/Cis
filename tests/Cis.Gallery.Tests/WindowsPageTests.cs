using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Gallery.Tests;

/// <summary>
/// The Windows page, as a user works it: the gallery's window as a document's, the windows of other shapes it opens
/// (and closes as the page goes), the alert sound and the Dock.
/// </summary>
public class WindowsPageTests
{
    private static AppSession Launch() =>
        AppSession.Launch(new GalleryApp(null), new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2 }) });

    private static void ShowPage(AppSession ui)
    {
        ui.GetByRole(AccessibilityRole.ListItem, "Windows").Click();
        Expect(ui.GetByRole(AccessibilityRole.Switch, "Unsaved changes")).ToBeVisible();
    }

    [Fact]
    public void The_window_shows_its_file_and_unsaved_changes_and_lets_the_user_do_what_is_ticked_until_the_page_goes()
    {
        using var ui = Launch();
        var view = ui.View;
        ShowPage(ui);

        ui.GetByRole(AccessibilityRole.Switch, "Unsaved changes").Click();
        Assert.True(view.IsDocumentEdited);

        var file = Path.Combine(Path.GetTempPath(), $"cis-gallery-windows-{Environment.ProcessId}.txt");
        File.WriteAllText(file, "a window's file");
        try
        {
            ui.GetByRole(AccessibilityRole.Button, "Show a File…").Click();
            Assert.NotNull(view.OpenFileRequest);
            view.AnswerOpenFiles(file);
            ui.Frames();
            Assert.Equal(file, view.RepresentedFile);
            Expect(ui.GetByText(Path.GetFileName(file), LabelMatch.Contains)).ToBeVisible();
        }
        finally
        {
            File.Delete(file);
        }

        ui.GetByRole(AccessibilityRole.CheckBox, "Close").Click();
        ui.GetByRole(AccessibilityRole.CheckBox, "Resize").Click();
        Assert.Equal(WindowAbilities.Minimize | WindowAbilities.Maximize, view.Abilities);

        // Another page: the window is the gallery's again.
        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.False(view.IsDocumentEdited);
        Assert.Null(view.RepresentedFile);
        Assert.Equal(WindowAbilities.All, view.Abilities);
    }

    [Fact]
    public void How_the_window_shows_is_asked_of_the_system_and_put_back_as_the_page_goes()
    {
        using var ui = Launch();
        var view = ui.View;
        ShowPage(ui);
        void Switch(string label) => ui.GetByRole(AccessibilityRole.Switch, label).Click();
        ui.GetByRole(AccessibilityRole.Slider, "Window opacity").Focus();
        ui.Press(Key.Home);
        Assert.Equal(0.3f, view.Opacity);
        Switch("Keep its proportions");
        Switch("Keep it out of captures");
        Switch("On every desktop");
        Switch("In the taskbar and Alt+Tab");
        Switch("Its title bar buttons");
        Assert.True(ui.Window.AspectRatio is not null && view.IsContentProtected && view.IsOnAllDesktops && !view.IsListed && !view.ShowsWindowButtons);
        ui.GetByRole(AccessibilityRole.Button, "Kiosk Mode").Click();
        Assert.True(view.IsKiosk);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Leave Kiosk Mode")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.True(ui.Window.AspectRatio is null && !view.IsContentProtected && !view.IsOnAllDesktops && view.IsListed && view.ShowsWindowButtons && !view.IsKiosk);
        Assert.Equal(1, view.Opacity);
    }

    [Fact]
    public void What_the_system_doesnt_give_an_app_stays_as_it_was_and_the_page_says_so()
    {
        using var ui = AppSession.Launch(new GalleryApp(null),
            new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2, WindowTraits = HeadlessWindowTraits.None }) });
        ShowPage(ui);
        var protect = ui.GetByRole(AccessibilityRole.Switch, "Keep it out of captures");
        protect.Click();
        Expect(protect).Not.ToBeChecked();
        var said = ui.GetByText("doesn't give an app that here: Keep it out of captures", LabelMatch.Contains);
        said.ScrollIntoView();
        Expect(said).ToBeVisible();
    }

    [Fact]
    public void Where_the_system_shows_no_file_or_unsaved_changes_with_a_window_the_page_says_so_instead_of_offering_them()
    {
        using var ui = AppSession.Launch(new GalleryApp(null),
            new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2, ShowsWindowDocuments = false }) });
        ui.GetByRole(AccessibilityRole.ListItem, "Windows").Click();
        Expect(ui.GetByText("Windows shows neither the file a window shows nor its unsaved changes", LabelMatch.Prefix)).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Switch, "Unsaved changes")).Not.ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Show a File…")).Not.ToBeVisible();
        // Keys as a PC has them, and documents in windows of their own, with no tabs.
        // Further down the page: there, if not scrolled to.
        Expect(ui.GetByText("Alt+F4")).ToHaveCount(1);
        Expect(ui.GetByText("F11")).ToHaveCount(1);
        Expect(ui.GetByText("Command-W")).ToHaveCount(0);
        Expect(ui.GetByText("Pressed again, the documents' button opens another: Windows has no tabs of its own.", LabelMatch.Contains)).ToHaveCount(1);
    }

    [Fact]
    public void Windows_of_other_shapes_open_once_each_and_close_as_the_page_goes()
    {
        using var ui = Launch();
        var gallery = ui.Window;
        ShowPage(ui);

        ui.GetByRole(AccessibilityRole.Button, "Utility Panel").Click();
        var inspector = Assert.Single(ui.Windows, w => w.Title == WindowsPage.InspectorTitle);
        Assert.Equal(WindowKind.Utility, inspector.Kind);
        Assert.Same(gallery, inspector.Owner);
        // Pressed again, the open one comes forward: no second one.
        ui.GetByRole(AccessibilityRole.Button, "Utility Panel").Click();
        Assert.Single(ui.Windows, w => w.Title == WindowsPage.InspectorTitle);

        ui.GetByRole(AccessibilityRole.Button, "Panel over Other Apps").Click();
        var overlay = Assert.Single(ui.Windows, w => w.Title == WindowsPage.OverlayTitle);
        Assert.Equal(WindowKind.NonActivating, overlay.Kind);
        Assert.True(overlay.Borderless);
        Assert.Equal(WindowBackdrop.Hud, overlay.View!.Backdrop);
        Assert.True(overlay.IsSeeThrough);

        ui.GetByRole(AccessibilityRole.Button, "Borderless Window").Click();
        var note = Assert.Single(ui.Windows, w => w.Title == WindowsPage.BadgeTitle);
        Assert.True(note.Borderless);
        Assert.True(note.IsSeeThrough);
        Assert.Equal(WindowKind.Standard, note.Kind);

        // Escape in the note closes it.
        ui.SwitchTo(note);
        ui.Press(Key.Escape);
        Assert.False(note.IsOpen);
        ui.SwitchTo(gallery);

        // Documents: pressed again, a second, which would be a tab of the first where windows have tabs.
        ui.GetByRole(AccessibilityRole.Button, "Document Windows").Click();
        ui.GetByRole(AccessibilityRole.Button, "Document Windows").Click();
        var documents = ui.Windows.Where(w => w.TabGroup == WindowsPage.DocumentGroup).ToList();
        Assert.Equal(2, documents.Count);
        Assert.Equal([$"{WindowsPage.DocumentTitle} 1", $"{WindowsPage.DocumentTitle} 2"], documents.Select(w => w.Title));
        // The headless platform has no tabs: what each asked for is recorded.
        Assert.All(documents, w => Assert.True(((HeadlessView)w.View!).OpensAsTab));
        Assert.All(documents, w => Assert.Equal(WindowsPage.DocumentGroup, ((HeadlessView)w.View!).TabGroup));

        // Another page: the page's windows go with it, the documents' tabs among them.
        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.False(inspector.IsOpen);
        Assert.False(overlay.IsOpen);
        Assert.Equal([gallery], ui.Windows.Where(w => w.IsOpen));
    }

    [Fact]
    public void The_app_plays_the_alert_sound_leaves_the_Dock_and_says_what_the_system_told_it()
    {
        using var ui = Launch();
        ShowPage(ui);

        ui.GetByRole(AccessibilityRole.Button, "Play the Alert Sound").Click();
        Assert.Equal(1, ui.Platform.Beeps);

        ui.GetByRole(AccessibilityRole.RadioButton, "Notification area only").Click();
        Assert.Equal(ActivationPolicy.Accessory, ui.Platform.ActivationPolicy);

        ui.Platform.SetActive(false);
        ui.Frames();
        ui.GetByText("Deactivated", LabelMatch.Contains).ScrollIntoView();
        Expect(ui.GetByText("Deactivated", LabelMatch.Contains)).ToBeVisible();

        // Another page: back in the Dock.
        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.Equal(ActivationPolicy.Regular, ui.Platform.ActivationPolicy);
    }

    [Fact]
    public void The_app_shows_a_task_on_its_icon_and_an_item_with_a_panel_until_the_page_goes()
    {
        using var ui = Launch();
        ShowPage(ui);
        var tile = ui.Platform.AppTile!;

        ui.GetByRole(AccessibilityRole.RadioButton, "Failed").Click();
        Assert.Equal(TileProgressState.Error, tile.ProgressState);
        Assert.Equal(2 / 3.0, tile.Progress);
        ui.GetByRole(AccessibilityRole.RadioButton, "No end known").Click();
        Assert.Equal(TileProgressState.Indeterminate, tile.ProgressState);
        Assert.Null(tile.Progress);

        ui.GetByRole(AccessibilityRole.Switch, "Show an item there").Click();
        var item = Assert.Single(ui.Platform.StatusItems);
        var gallery = ui.Window;
        item.Press();
        ui.Frames();
        var panel = Assert.Single(ui.Windows, w => w != gallery);
        ui.SwitchTo(panel);
        ui.GetByRole(AccessibilityRole.Button, "Show the Gallery").Click();
        Assert.False(panel.IsOpen);
        ui.SwitchTo(gallery);

        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.Empty(ui.Platform.StatusItems);
        Assert.Equal(TileProgressState.Normal, tile.ProgressState);
        Assert.Null(tile.Progress);
    }

    [Fact]
    public void A_notification_is_sent_as_the_user_asks_and_answered_in_place_and_goes_with_the_page()
    {
        using var ui = Launch();
        ShowPage(ui);
        var system = ui.Platform.Notifications!;

        ui.GetByRole(AccessibilityRole.RadioButton, "Urgent").Click();
        Assert.Empty(system.Posted);
        ui.GetByRole(AccessibilityRole.Button, "Send a Notification").Click();
        Expect(ui.GetByText("Sent.")).ToHaveCount(1);
        var sent = Assert.Single(system.Posted);
        Assert.Equal(NotificationUrgency.High, sent.Urgency);
        // The picture is in a folder of the run's own, which only the user can open.
        Assert.True(File.Exists(sent.ImagePath));
        var folder = Path.GetDirectoryName(sent.ImagePath)!;
        Assert.NotEqual(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), folder);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));

        system.Reply(WindowsPage.NotificationId, "Splendid");
        Expect(ui.GetByText("You answered “Splendid”.")).ToHaveCount(1);

        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.Empty(system.Posted);
        // The system may be reading it still; it goes as the app exits.
        Assert.True(File.Exists(sent.ImagePath));
        Assert.True(ui.Platform.Exit());
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void The_window_telling_of_the_gallery_opens_from_the_page()
    {
        using var ui = Launch();
        ShowPage(ui);
        ui.GetByRole(AccessibilityRole.Button, "About the Gallery").Click();
        Assert.Equal("Cis Gallery", ui.Platform.AboutPanel!.Shown?.Name);
    }

    [Fact]
    public void A_file_chosen_is_shown_by_its_icon_its_app_and_the_systems_preview()
    {
        using var ui = Launch();
        ShowPage(ui);
        ui.Platform.DefaultApps.Set(DefaultAppTarget.Extension("txt"), new InstalledApp("Text Editor", "/Applications/Text Editor.app", "com.example.text", IsThisApp: false));
        var file = Path.Combine(Path.GetTempPath(), $"cis-gallery-shown-{Environment.ProcessId}.txt");
        File.WriteAllText(file, "a file");
        try
        {
            Expect(ui.GetByRole(AccessibilityRole.Button, "Preview")).ToBeDisabled();
            ui.GetByRole(AccessibilityRole.Button, "Choose a File…").Click();
            ui.View.AnswerOpenFiles(file);
            Expect(ui.GetByText($"{Path.GetFileName(file)} opens with Text Editor.")).ToHaveCount(1);
            Expect(ui.GetByRole(AccessibilityRole.Image, "Icon")).ToHaveCount(1);
            Expect(ui.GetByRole(AccessibilityRole.Image, "Thumbnail")).ToHaveCount(0);
            ui.GetByRole(AccessibilityRole.Button, "Preview").Click();
            Assert.Equal([file], ui.Platform.FileImages.Previewed);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_computers_condition_shows_as_it_changes_and_the_gallery_opens_itself_again()
    {
        using var ui = Launch();
        ShowPage(ui);
        ui.Platform.SetIdleTime(TimeSpan.FromMinutes(10));
        ui.AdvanceTime(TimeSpan.FromSeconds(1));
        // 600 s, and the seconds that pass while the test looks.
        Expect(ui.GetByText("60", LabelMatch.Prefix)).ToHaveCount(1);
        ui.Platform.SetThermalState(ThermalState.Serious);
        Expect(ui.GetByText("Hot")).ToHaveCount(1);
        ui.GetByRole(AccessibilityRole.Button, "Open the Gallery Again").Click();
        Assert.NotNull(ui.Platform.RelaunchArguments);
    }

    [Fact]
    public void Where_the_computer_is_shows_once_the_user_asked_and_allowed_it_and_stops_with_the_page()
    {
        using var ui = AppSession.Launch(new GalleryApp(null),
            new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions { Scale = 2, UsageDescriptions = [PermissionKind.Location] }) });
        ui.Platform.Printers!.Install(new Printer("lp1", "Office", IsDefault: true, CanPrintBothSides: true));
        ShowPage(ui);
        Expect(ui.GetByText("Office (the default)")).ToHaveCount(1);

        var location = ui.Platform.Location!;
        Assert.Empty(ui.Platform.Permissions!.Asking);
        Expect(ui.GetByText("Not looked for.")).ToHaveCount(1);
        ui.GetByRole(AccessibilityRole.Button, "Find This PC").Click();
        Assert.Equal([PermissionKind.Location], ui.Platform.Permissions.Asking);
        ui.Step("the user allows the location", () => ui.Platform.Permissions.Answer(PermissionKind.Location, allow: true));
        Expect(ui.GetByText("Looking…")).ToHaveCount(1);
        Assert.Equal([LocationAccuracy.Street], location.Asking);
        location.MoveTo(new Location(48.8606, 2.3376, 25, null, DateTimeOffset.UnixEpoch));
        Expect(ui.GetByText("to 25 meters", LabelMatch.Contains)).ToHaveCount(1);

        ui.GetByRole(AccessibilityRole.Button, "Stop Following").Click();
        Assert.Empty(location.Asking);
        ui.GetByRole(AccessibilityRole.Button, "Find This PC").Click();
        Assert.Single(location.Asking);
        ui.GetByRole(AccessibilityRole.ListItem, "Label").Click();
        Assert.Empty(location.Asking);
    }
}
